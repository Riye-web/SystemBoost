#include "Overlay.h"
#include "Capture.h"
#include <dcomp.h>
#include <algorithm>

#ifndef WDA_EXCLUDEFROMCAPTURE
#define WDA_EXCLUDEFROMCAPTURE 0x00000011
#endif

namespace sbfe2 {

namespace {
LRESULT CALLBACK Proc(HWND h, UINT m, WPARAM w, LPARAM l) {
    if (m == WM_NCHITTEST) return HTTRANSPARENT;
    if (m == WM_MOUSEACTIVATE) return MA_NOACTIVATE;
    if (m == WM_ERASEBKGND) return 1;
    return DefWindowProcW(h, m, w, l);
}
struct PresentConsts { float picPos[2], picSize[2], srcSize[2], sharp, scale, curPos[2], curSize[2]; };
static_assert(sizeof(PresentConsts) == 48);
}  // namespace

Overlay::Overlay(Gpu& gpu, bool hiddenFromCapture) : gpu_(gpu) {
    WNDCLASSEXW wc{sizeof wc};
    wc.lpfnWndProc = Proc;
    wc.hInstance = GetModuleHandleW(nullptr);
    wc.lpszClassName = L"SystemBoostFrameGenOverlay";
    RegisterClassExW(&wc);
    hwnd_ = CreateWindowExW(WS_EX_NOREDIRECTIONBITMAP | WS_EX_TOPMOST | WS_EX_LAYERED | WS_EX_TRANSPARENT | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE,
                            wc.lpszClassName, L"SystemBoost FrameGen", WS_POPUP, 0, 0, 16, 16, nullptr, nullptr, wc.hInstance, nullptr);
    if (!hwnd_) throw GpuError(HRESULT_FROM_WIN32(GetLastError()), "output window");
    SetLayeredWindowAttributes(hwnd_, 0, 255, LWA_ALPHA);
    if (hiddenFromCapture) SetWindowDisplayAffinity(hwnd_, WDA_EXCLUDEFROMCAPTURE);

    ComPtr<IDXGIDevice> dxgi;
    Check(gpu.Dev()->QueryInterface(IID_PPV_ARGS(&dxgi)), "IDXGIDevice");
    ComPtr<IDCompositionDevice> dc;
    Check(DCompositionCreateDevice(dxgi.Get(), IID_PPV_ARGS(&dc)), "DirectComposition");
    ComPtr<IDCompositionTarget> t;
    Check(dc->CreateTargetForHwnd(hwnd_, TRUE, &t), "composition target");
    ComPtr<IDCompositionVisual> v;
    Check(dc->CreateVisual(&v), "composition visual");
    Check(t->SetRoot(v.Get()), "SetRoot");
    dcomp_ = dc; target_ = t; visual_ = v;

    const auto vs = gpu.ShaderCode("sb2_present_vs", "vs_5_0"), ps = gpu.ShaderCode("sb2_present_ps", "ps_5_0");
    Check(gpu.Dev()->CreateVertexShader(vs.data(), vs.size(), nullptr, &vs_), "vertex shader");
    Check(gpu.Dev()->CreatePixelShader(ps.data(), ps.size(), nullptr, &ps_), "pixel shader");
    D3D11_BUFFER_DESC b{};
    b.ByteWidth = sizeof(PresentConsts);
    b.Usage = D3D11_USAGE_DYNAMIC;
    b.BindFlags = D3D11_BIND_CONSTANT_BUFFER;
    b.CPUAccessFlags = D3D11_CPU_ACCESS_WRITE;
    Check(gpu.Dev()->CreateBuffer(&b, nullptr, &cb_), "present constants");
}

Overlay::~Overlay() {
    rtv_.Reset();
    swap_.Reset();
    visual_.Reset(); target_.Reset(); dcomp_.Reset();
    if (hwnd_) DestroyWindow(hwnd_);
}

void Overlay::Buffers(UINT w, UINT h) {
    rtv_.Reset();
    if (swap_) {
        Check(swap_->ResizeBuffers(0, w, h, DXGI_FORMAT_UNKNOWN, 0), "ResizeBuffers");
    } else {
        ComPtr<IDXGIDevice> dxgi;
        Check(gpu_.Dev()->QueryInterface(IID_PPV_ARGS(&dxgi)), "IDXGIDevice");
        ComPtr<IDXGIAdapter> ad;
        Check(dxgi->GetAdapter(&ad), "GetAdapter");
        ComPtr<IDXGIFactory2> f;
        Check(ad->GetParent(IID_PPV_ARGS(&f)), "IDXGIFactory2");
        DXGI_SWAP_CHAIN_DESC1 d{};
        d.Width = w; d.Height = h;
        d.Format = DXGI_FORMAT_R8G8B8A8_UNORM;
        d.SampleDesc.Count = 1;
        d.BufferUsage = DXGI_USAGE_RENDER_TARGET_OUTPUT;
        d.BufferCount = 4;
        d.SwapEffect = DXGI_SWAP_EFFECT_FLIP_DISCARD;
        d.AlphaMode = DXGI_ALPHA_MODE_IGNORE;
        Check(f->CreateSwapChainForComposition(gpu_.Dev(), &d, nullptr, &swap_), "swap chain");
        ComPtr<IDCompositionVisual> v;
        ComPtr<IDCompositionDevice> dc;
        Check(visual_.As(&v), "visual");
        Check(dcomp_.As(&dc), "composition");
        Check(v->SetContent(swap_.Get()), "SetContent");
        Check(dc->Commit(), "Commit");
    }
    ComPtr<ID3D11Texture2D> bb;
    Check(swap_->GetBuffer(0, IID_PPV_ARGS(&bb)), "GetBuffer");
    Check(gpu_.Dev()->CreateRenderTargetView(bb.Get(), nullptr, &rtv_), "RTV");
}

void Overlay::Place(const RECT& r) {
    const UINT w = UINT(std::max<LONG>(1, r.right - r.left)), h = UINT(std::max<LONG>(1, r.bottom - r.top));
    const bool size = !swap_ || LONG(w) != rect_.right - rect_.left || LONG(h) != rect_.bottom - rect_.top;
    rect_ = r;
    SetWindowPos(hwnd_, HWND_TOPMOST, r.left, r.top, int(w), int(h), SWP_NOACTIVATE);
    if (size) Buffers(w, h);
}

void Overlay::Present(const Tex& frame, const RECT& pic, bool scale, float sharpness, const CursorPicture& cur) {
    if (!swap_ || !frame) return;
    const double t0 = Now();
    auto* ctx = gpu_.Ctx();
    PresentConsts c{{float(pic.left), float(pic.top)}, {float(pic.right - pic.left), float(pic.bottom - pic.top)},
                    {float(frame.w), float(frame.h)}, sharpness, scale ? 1.f : 0.f, {cur.x, cur.y}, {cur.srv ? cur.w : 0.f, cur.h}};
    D3D11_MAPPED_SUBRESOURCE m{};
    Check(ctx->Map(cb_.Get(), 0, D3D11_MAP_WRITE_DISCARD, 0, &m), "Map present constants");
    memcpy(m.pData, &c, sizeof c);
    ctx->Unmap(cb_.Get(), 0);
    const D3D11_VIEWPORT vp{0, 0, float(rect_.right - rect_.left), float(rect_.bottom - rect_.top), 0, 1};
    ID3D11ShaderResourceView* sv[2] = {frame.srv.Get(), cur.srv};
    ctx->OMSetRenderTargets(1, rtv_.GetAddressOf(), nullptr);
    ctx->RSSetViewports(1, &vp);
    ctx->IASetPrimitiveTopology(D3D11_PRIMITIVE_TOPOLOGY_TRIANGLELIST);
    ctx->IASetInputLayout(nullptr);
    ctx->VSSetShader(vs_.Get(), nullptr, 0);
    ctx->PSSetShader(ps_.Get(), nullptr, 0);
    ctx->PSSetConstantBuffers(0, 1, cb_.GetAddressOf());
    ctx->PSSetShaderResources(0, 2, sv);
    ID3D11SamplerState* smp = gpu_.Linear();
    ctx->PSSetSamplers(0, 1, &smp);
    ctx->Draw(3, 0);
    ID3D11ShaderResourceView* none[2] = {};
    ctx->PSSetShaderResources(0, 2, none);
    ctx->OMSetRenderTargets(0, nullptr, nullptr);
    const HRESULT hr = swap_->Present(0, 0);   // no refresh is waited for; the system shows the newest one it has
    Check(hr, "Present");
    const double ms = (Now() - t0) * 1000.0;
    timing_.sumMs += ms;
    timing_.maxMs = std::max(timing_.maxMs, ms);
    ++timing_.count;
}

bool Overlay::ShownCount(UINT& n) const {
    DXGI_FRAME_STATISTICS st{};
    if (!swap_ || FAILED(swap_->GetFrameStatistics(&st))) return false;
    n = st.PresentCount;
    return true;
}

void Overlay::Show(bool on) {
    if (on == visible_) return;
    visible_ = on;
    ShowWindow(hwnd_, on ? SW_SHOWNOACTIVATE : SW_HIDE);
}

}  // namespace sbfe2
