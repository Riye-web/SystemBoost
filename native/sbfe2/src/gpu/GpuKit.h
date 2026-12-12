// SB Frame Engine 2.0 - small D3D11 compute toolkit (device, shaders, textures,
// dispatch, GPU timestamps). No window and no swap chain are needed.
#pragma once
#ifndef WIN32_LEAN_AND_MEAN
#define WIN32_LEAN_AND_MEAN
#endif
#ifndef NOMINMAX
#define NOMINMAX
#endif
#include <windows.h>
#include <d3d11_4.h>
#include <dxgi1_6.h>
#include <wrl/client.h>
#include "Params.h"
#include <cstdint>
#include <initializer_list>
#include <map>
#include <stdexcept>
#include <string>
#include <vector>

namespace sbfe2 {
using Microsoft::WRL::ComPtr;

struct GpuError : std::runtime_error {
    HRESULT hr;
    GpuError(HRESULT h, const std::string& what) : std::runtime_error(what), hr(h) {}
};
inline void Check(HRESULT hr, const char* what) {
    if (FAILED(hr)) throw GpuError(hr, what);
}

struct Tex {
    ComPtr<ID3D11Texture2D> tex;
    ComPtr<ID3D11ShaderResourceView> srv;
    ComPtr<ID3D11UnorderedAccessView> uav;
    UINT w = 0, h = 0;
    DXGI_FORMAT fmt = DXGI_FORMAT_UNKNOWN;
    explicit operator bool() const { return tex != nullptr; }
};

struct Buf {
    ComPtr<ID3D11Buffer> buf;
    ComPtr<ID3D11ShaderResourceView> srv;
    ComPtr<ID3D11UnorderedAccessView> uav;
    UINT count = 0;
};

struct AdapterInfo {
    std::string name;
    uint32_t vendorId = 0, deviceId = 0;
    uint64_t dedicatedBytes = 0, sharedBytes = 0;
    std::string driverVersion;   // from UMD version (CheckInterfaceSupport)
    bool software = false;
};

class Gpu {
public:
    // adapterIndex -1 = default hardware adapter. debug = D3D11 debug layer (if installed).
    Gpu(const std::wstring& shaderDir, int adapterIndex = -1, bool debug = false);

    static int SoftwareAdapter();   // index of the CPU renderer (tests)

    ID3D11Device* Dev() const { return dev_.Get(); }
    ID3D11DeviceContext* Ctx() const { return ctx_.Get(); }
    const AdapterInfo& Adapter() const { return adapter_; }
    IDXGIAdapter3* Dxgi3() const { return dxgi3_.Get(); }

    // VRAM: DXGI QueryVideoMemoryInfo (local segment). Returns false when unavailable.
    bool VideoMemory(uint64_t& budget, uint64_t& usage) const;

    // Shader by file stem (shaders/<name>.cso, else compiled from <name>.hlsl with defines).
    ID3D11ComputeShader* Shader(const std::string& name);
    // Compiled code of any shader in the folder (vertex and pixel shaders of the output window).
    std::vector<char> ShaderCode(const std::string& name, const char* target);
    ID3D11SamplerState* Linear() const { return linear_.Get(); }

    Tex MakeTex(UINT w, UINT h, DXGI_FORMAT fmt, bool uav, const char* tag);
    Buf MakeStructured(UINT count, UINT stride, const char* tag);
    // Bytes of all textures / buffers created through this kit, by tag prefix (empty = all).
    uint64_t TrackedBytes(const std::string& tagPrefix = {}) const;
    void ResetTracking(const std::string& tagPrefix);

    // One compute dispatch with the shared constant buffer. Unbinds afterwards.
    void Run(const std::string& shader, const Params& p,
             std::initializer_list<ID3D11ShaderResourceView*> srvs,
             std::initializer_list<ID3D11UnorderedAccessView*> uavs, UINT gx, UINT gy, UINT gz = 1);
    static UINT Groups(UINT n, UINT g = 8) { return (n + g - 1) / g; }

    // Blocking GPU timestamps (harness / benchmark). Begin/End pairs; Resolve waits.
    int TimerBegin();
    void TimerEnd(int id);
    double TimerResolveMs(int id);   // waits for the GPU; -1 if disjoint
    void WaitIdle();

    // Progress of the GPU without waiting: Mark() returns a number that Done() reaches once
    // everything issued before it has finished. doneEvent is set when a given mark is reached.
    uint64_t Mark();
    uint64_t Done() const;
    void NotifyAt(uint64_t mark, HANDLE doneEvent);

private:
    ComPtr<ID3D11Device> dev_;
    ComPtr<ID3D11DeviceContext> ctx_;
    ComPtr<IDXGIAdapter3> dxgi3_;
    AdapterInfo adapter_;
    std::wstring dir_;
    std::map<std::string, ComPtr<ID3D11ComputeShader>> shaders_;
    ComPtr<ID3D11Buffer> cb_;
    ComPtr<ID3D11SamplerState> linear_;
    struct Alloc { std::string tag; uint64_t bytes; };
    std::vector<Alloc> allocs_;
    struct Timer { ComPtr<ID3D11Query> dj, b, e; };
    std::vector<Timer> timers_;
    std::vector<int> freeTimers_;
    ComPtr<ID3D11Query> idle_;
    ComPtr<ID3D11Fence> fence_;
    ComPtr<ID3D11DeviceContext4> ctx4_;
    uint64_t mark_ = 0;
};

uint64_t BytesPerPixel(DXGI_FORMAT f);

}  // namespace sbfe2
