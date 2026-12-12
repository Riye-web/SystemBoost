#include "GpuKit.h"
#include <d3dcompiler.h>
#include <cstdio>
#include <filesystem>
#include <fstream>
#include <iterator>

namespace sbfe2 {

uint64_t BytesPerPixel(DXGI_FORMAT f) {
    switch (f) {
        case DXGI_FORMAT_R32G32B32A32_FLOAT: return 16;
        case DXGI_FORMAT_R16G16B16A16_FLOAT: return 8;
        case DXGI_FORMAT_R32G32_FLOAT: return 8;
        case DXGI_FORMAT_R8G8B8A8_UNORM:
        case DXGI_FORMAT_B8G8R8A8_UNORM:
        case DXGI_FORMAT_R10G10B10A2_UNORM:
        case DXGI_FORMAT_R32_FLOAT:
        case DXGI_FORMAT_R16G16_FLOAT: return 4;
        case DXGI_FORMAT_R16_FLOAT: return 2;
        case DXGI_FORMAT_R8_UNORM: return 1;
        default: return 4;
    }
}

Gpu::Gpu(const std::wstring& shaderDir, int adapterIndex, bool debug) : dir_(shaderDir) {
    ComPtr<IDXGIFactory1> fac;
    Check(CreateDXGIFactory1(IID_PPV_ARGS(&fac)), "CreateDXGIFactory1");
    ComPtr<IDXGIAdapter1> ad;
    if (adapterIndex >= 0) {
        Check(fac->EnumAdapters1(UINT(adapterIndex), &ad), "EnumAdapters1");
    } else {
        // first hardware adapter
        for (UINT i = 0; fac->EnumAdapters1(i, &ad) != DXGI_ERROR_NOT_FOUND; ++i) {
            DXGI_ADAPTER_DESC1 d{};
            ad->GetDesc1(&d);
            if (!(d.Flags & DXGI_ADAPTER_FLAG_SOFTWARE)) break;
            ad.Reset();
        }
        if (!ad) Check(fac->EnumAdapters1(0, &ad), "EnumAdapters1(0)");
    }
    DXGI_ADAPTER_DESC1 desc{};
    ad->GetDesc1(&desc);
    char name[256] = {};
    WideCharToMultiByte(CP_UTF8, 0, desc.Description, -1, name, sizeof name - 1, nullptr, nullptr);
    adapter_.name = name;
    adapter_.vendorId = desc.VendorId;
    adapter_.deviceId = desc.DeviceId;
    adapter_.dedicatedBytes = desc.DedicatedVideoMemory;
    adapter_.sharedBytes = desc.SharedSystemMemory;
    adapter_.software = (desc.Flags & DXGI_ADAPTER_FLAG_SOFTWARE) != 0;
    LARGE_INTEGER umd{};
    if (SUCCEEDED(ad->CheckInterfaceSupport(__uuidof(IDXGIDevice), &umd))) {
        char v[64];
        std::snprintf(v, sizeof v, "%u.%u.%u.%u", unsigned(HIWORD(umd.HighPart)), unsigned(LOWORD(umd.HighPart)),
                      unsigned(HIWORD(umd.LowPart)), unsigned(LOWORD(umd.LowPart)));
        adapter_.driverVersion = v;
    }
    ad.As(&dxgi3_);

    const D3D_FEATURE_LEVEL fl[] = {D3D_FEATURE_LEVEL_11_1, D3D_FEATURE_LEVEL_11_0};
    UINT flags = D3D11_CREATE_DEVICE_BGRA_SUPPORT | (debug ? D3D11_CREATE_DEVICE_DEBUG : 0);
    HRESULT hr = D3D11CreateDevice(ad.Get(), D3D_DRIVER_TYPE_UNKNOWN, nullptr, flags, fl, 2, D3D11_SDK_VERSION,
                                   &dev_, nullptr, &ctx_);
    if (FAILED(hr) && debug)  // debug layer not installed
        hr = D3D11CreateDevice(ad.Get(), D3D_DRIVER_TYPE_UNKNOWN, nullptr, D3D11_CREATE_DEVICE_BGRA_SUPPORT, fl, 2, D3D11_SDK_VERSION, &dev_,
                               nullptr, &ctx_);
    Check(hr, "D3D11CreateDevice");

    D3D11_BUFFER_DESC bd{};
    bd.ByteWidth = sizeof(Params);
    bd.Usage = D3D11_USAGE_DYNAMIC;
    bd.BindFlags = D3D11_BIND_CONSTANT_BUFFER;
    bd.CPUAccessFlags = D3D11_CPU_ACCESS_WRITE;
    Check(dev_->CreateBuffer(&bd, nullptr, &cb_), "constant buffer");
    D3D11_SAMPLER_DESC sd{};
    sd.Filter = D3D11_FILTER_MIN_MAG_MIP_LINEAR;
    sd.AddressU = sd.AddressV = sd.AddressW = D3D11_TEXTURE_ADDRESS_CLAMP;
    sd.MaxLOD = D3D11_FLOAT32_MAX;
    Check(dev_->CreateSamplerState(&sd, &linear_), "sampler");
    D3D11_QUERY_DESC q{D3D11_QUERY_EVENT, 0};
    Check(dev_->CreateQuery(&q, &idle_), "event query");
    // Windows 10 1703 and later (below what capture needs)
    ComPtr<ID3D11Device5> dev5;
    if (SUCCEEDED(dev_.As(&dev5)) && SUCCEEDED(ctx_.As(&ctx4_))) (void)dev5->CreateFence(0, D3D11_FENCE_FLAG_NONE, IID_PPV_ARGS(&fence_));
}

int Gpu::SoftwareAdapter() {
    ComPtr<IDXGIFactory1> fac;
    Check(CreateDXGIFactory1(IID_PPV_ARGS(&fac)), "CreateDXGIFactory1");
    ComPtr<IDXGIAdapter1> ad;
    for (UINT i = 0; fac->EnumAdapters1(i, &ad) != DXGI_ERROR_NOT_FOUND; ++i, ad.Reset()) {
        DXGI_ADAPTER_DESC1 d{};
        ad->GetDesc1(&d);
        if (d.Flags & DXGI_ADAPTER_FLAG_SOFTWARE) return int(i);
    }
    throw GpuError(DXGI_ERROR_NOT_FOUND, "no software adapter");
}

bool Gpu::VideoMemory(uint64_t& budget, uint64_t& usage) const {
    if (!dxgi3_) return false;
    DXGI_QUERY_VIDEO_MEMORY_INFO i{};
    if (FAILED(dxgi3_->QueryVideoMemoryInfo(0, DXGI_MEMORY_SEGMENT_GROUP_LOCAL, &i))) return false;
    budget = i.Budget;
    usage = i.CurrentUsage;
    return true;
}

std::vector<char> Gpu::ShaderCode(const std::string& name, const char* target) {
    const std::wstring wname(name.begin(), name.end());
    std::ifstream f(std::filesystem::path(dir_ + L"\\" + wname + L".cso"), std::ios::binary);
    if (f) return std::vector<char>((std::istreambuf_iterator<char>(f)), {});
    // development fallback: <stem>.hlsl where a permutation suffix "__X" adds #define X 1
    std::string stem = name, def;
    if (const auto p = name.find("__"); p != std::string::npos) { stem = name.substr(0, p); def = name.substr(p + 2); }
    const std::wstring src = dir_ + L"\\" + std::wstring(stem.begin(), stem.end()) + L".hlsl";
    const D3D_SHADER_MACRO macros[2] = {{def.empty() ? nullptr : def.c_str(), "1"}, {nullptr, nullptr}};
    ComPtr<ID3DBlob> code, err;
    const HRESULT hr = D3DCompileFromFile(src.c_str(), def.empty() ? nullptr : macros, D3D_COMPILE_STANDARD_FILE_INCLUDE,
                                          "main", target, D3DCOMPILE_OPTIMIZATION_LEVEL3, 0, &code, &err);
    if (FAILED(hr)) {
        std::string msg = "shader compile " + name;
        if (err) msg += ": " + std::string(static_cast<const char*>(err->GetBufferPointer()));
        throw GpuError(hr, msg);
    }
    const char* p = static_cast<const char*>(code->GetBufferPointer());
    return std::vector<char>(p, p + code->GetBufferSize());
}

ID3D11ComputeShader* Gpu::Shader(const std::string& name) {
    const auto it = shaders_.find(name);
    if (it != shaders_.end()) return it->second.Get();
    const auto code = ShaderCode(name, "cs_5_0");
    ComPtr<ID3D11ComputeShader> cs;
    Check(dev_->CreateComputeShader(code.data(), code.size(), nullptr, &cs), "CreateComputeShader");
    shaders_[name] = cs;
    return cs.Get();
}

Tex Gpu::MakeTex(UINT w, UINT h, DXGI_FORMAT fmt, bool uav, const char* tag) {
    Tex t;
    t.w = w; t.h = h; t.fmt = fmt;
    D3D11_TEXTURE2D_DESC d{};
    d.Width = w; d.Height = h; d.MipLevels = 1; d.ArraySize = 1; d.Format = fmt;
    d.SampleDesc.Count = 1; d.Usage = D3D11_USAGE_DEFAULT;
    d.BindFlags = D3D11_BIND_SHADER_RESOURCE | (uav ? D3D11_BIND_UNORDERED_ACCESS : 0);
    Check(dev_->CreateTexture2D(&d, nullptr, &t.tex), "CreateTexture2D");
    Check(dev_->CreateShaderResourceView(t.tex.Get(), nullptr, &t.srv), "SRV");
    if (uav) Check(dev_->CreateUnorderedAccessView(t.tex.Get(), nullptr, &t.uav), "UAV");
    allocs_.push_back({tag ? tag : "", uint64_t(w) * h * BytesPerPixel(fmt)});
    return t;
}

Buf Gpu::MakeStructured(UINT count, UINT stride, const char* tag) {
    Buf b;
    b.count = count;
    D3D11_BUFFER_DESC d{};
    d.ByteWidth = count * stride;
    d.Usage = D3D11_USAGE_DEFAULT;
    d.BindFlags = D3D11_BIND_UNORDERED_ACCESS | D3D11_BIND_SHADER_RESOURCE;
    d.MiscFlags = D3D11_RESOURCE_MISC_BUFFER_STRUCTURED;
    d.StructureByteStride = stride;
    Check(dev_->CreateBuffer(&d, nullptr, &b.buf), "structured buffer");
    D3D11_UNORDERED_ACCESS_VIEW_DESC u{};
    u.ViewDimension = D3D11_UAV_DIMENSION_BUFFER;
    u.Buffer.NumElements = count;
    Check(dev_->CreateUnorderedAccessView(b.buf.Get(), &u, &b.uav), "buffer UAV");
    D3D11_SHADER_RESOURCE_VIEW_DESC s{};
    s.ViewDimension = D3D11_SRV_DIMENSION_BUFFER;
    s.Buffer.NumElements = count;
    Check(dev_->CreateShaderResourceView(b.buf.Get(), &s, &b.srv), "buffer SRV");
    allocs_.push_back({tag ? tag : "", uint64_t(count) * stride});
    return b;
}

uint64_t Gpu::TrackedBytes(const std::string& prefix) const {
    uint64_t s = 0;
    for (const auto& a : allocs_) if (a.tag.rfind(prefix, 0) == 0) s += a.bytes;
    return s;
}

void Gpu::ResetTracking(const std::string& prefix) {
    std::vector<Alloc> keep;
    for (const auto& a : allocs_) if (a.tag.rfind(prefix, 0) != 0) keep.push_back(a);
    allocs_.swap(keep);
}

void Gpu::Run(const std::string& shader, const Params& p, std::initializer_list<ID3D11ShaderResourceView*> srvs,
              std::initializer_list<ID3D11UnorderedAccessView*> uavs, UINT gx, UINT gy, UINT gz) {
    ID3D11ComputeShader* cs = Shader(shader);
    D3D11_MAPPED_SUBRESOURCE m{};
    Check(ctx_->Map(cb_.Get(), 0, D3D11_MAP_WRITE_DISCARD, 0, &m), "Map cb");
    memcpy(m.pData, &p, sizeof p);
    ctx_->Unmap(cb_.Get(), 0);
    ID3D11ShaderResourceView* sv[12] = {};
    ID3D11UnorderedAccessView* uv[6] = {};
    UINT ns = 0, nu = 0;
    for (auto* s : srvs) sv[ns++] = s;
    for (auto* u : uavs) uv[nu++] = u;
    ctx_->CSSetShader(cs, nullptr, 0);
    ctx_->CSSetConstantBuffers(0, 1, cb_.GetAddressOf());
    ctx_->CSSetSamplers(0, 1, linear_.GetAddressOf());
    if (ns) ctx_->CSSetShaderResources(0, ns, sv);
    if (nu) ctx_->CSSetUnorderedAccessViews(0, nu, uv, nullptr);
    ctx_->Dispatch(gx, gy, gz);
    ID3D11ShaderResourceView* nsv[12] = {};
    ID3D11UnorderedAccessView* nuv[6] = {};
    if (ns) ctx_->CSSetShaderResources(0, ns, nsv);
    if (nu) ctx_->CSSetUnorderedAccessViews(0, nu, nuv, nullptr);
}

int Gpu::TimerBegin() {
    int id;
    if (!freeTimers_.empty()) {
        id = freeTimers_.back();
        freeTimers_.pop_back();
    } else {
        Timer t;
        D3D11_QUERY_DESC q{D3D11_QUERY_TIMESTAMP_DISJOINT, 0};
        Check(dev_->CreateQuery(&q, &t.dj), "query");
        q.Query = D3D11_QUERY_TIMESTAMP;
        Check(dev_->CreateQuery(&q, &t.b), "query");
        Check(dev_->CreateQuery(&q, &t.e), "query");
        timers_.push_back(t);
        id = int(timers_.size()) - 1;
    }
    ctx_->Begin(timers_[id].dj.Get());
    ctx_->End(timers_[id].b.Get());
    return id;
}

void Gpu::TimerEnd(int id) {
    ctx_->End(timers_[id].e.Get());
    ctx_->End(timers_[id].dj.Get());
}

double Gpu::TimerResolveMs(int id) {
    auto& t = timers_[id];
    D3D11_QUERY_DATA_TIMESTAMP_DISJOINT dj{};
    while (ctx_->GetData(t.dj.Get(), &dj, sizeof dj, 0) == S_FALSE) YieldProcessor();
    UINT64 b = 0, e = 0;
    while (ctx_->GetData(t.b.Get(), &b, sizeof b, 0) == S_FALSE) YieldProcessor();
    while (ctx_->GetData(t.e.Get(), &e, sizeof e, 0) == S_FALSE) YieldProcessor();
    freeTimers_.push_back(id);
    if (dj.Disjoint || dj.Frequency == 0) return -1;
    return double(e - b) * 1000.0 / double(dj.Frequency);
}

void Gpu::WaitIdle() {
    ctx_->End(idle_.Get());
    BOOL done = FALSE;
    while (ctx_->GetData(idle_.Get(), &done, sizeof done, 0) == S_FALSE) YieldProcessor();
}

uint64_t Gpu::Mark() {
    if (!fence_) throw GpuError(E_NOINTERFACE, "D3D11 fences are not available");
    Check(ctx4_->Signal(fence_.Get(), ++mark_), "Signal");
    return mark_;
}
uint64_t Gpu::Done() const {
    const uint64_t v = fence_ ? fence_->GetCompletedValue() : 0;
    if (v == UINT64_MAX) throw GpuError(DXGI_ERROR_DEVICE_REMOVED, "GPU device lost");
    return v;
}
void Gpu::NotifyAt(uint64_t mark, HANDLE e) { Check(fence_->SetEventOnCompletion(mark, e), "SetEventOnCompletion"); }

}  // namespace sbfe2
