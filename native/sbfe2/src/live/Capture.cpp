#include "Capture.h"
#include <dwmapi.h>
#include <windows.graphics.capture.interop.h>
#include <windows.graphics.directx.direct3d11.interop.h>
#include <winrt/Windows.Foundation.h>
#include <winrt/Windows.Foundation.Metadata.h>
#include <winrt/Windows.Graphics.Capture.h>
#include <winrt/Windows.Graphics.DirectX.Direct3D11.h>
#include <algorithm>
#include <atomic>

namespace sbfe2 {

double FromQpc(LONGLONG v) {
    static const double f = [] { LARGE_INTEGER x; QueryPerformanceFrequency(&x); return double(x.QuadPart); }();
    return double(v) / f;
}
double Now() {
    LARGE_INTEGER c;
    QueryPerformanceCounter(&c);
    return FromQpc(c.QuadPart);
}
RECT ClientOnScreen(HWND h) {
    RECT r{};
    GetClientRect(h, &r);
    MapWindowPoints(h, nullptr, reinterpret_cast<POINT*>(&r), 2);
    return r;
}

namespace {

namespace gc = winrt::Windows::Graphics::Capture;
namespace gd = winrt::Windows::Graphics::DirectX;
using winrt::Windows::Foundation::Metadata::ApiInformation;

// The part of `r` (screen) inside a w x h image whose top left corner is at `origin` (screen).
bool Region(const RECT& r, POINT origin, UINT w, UINT h, D3D11_BOX& b) {
    const LONG l = std::max<LONG>(0, r.left - origin.x), t = std::max<LONG>(0, r.top - origin.y);
    const LONG x = std::min<LONG>(LONG(w), r.right - origin.x), y = std::min<LONG>(LONG(h), r.bottom - origin.y);
    if (x <= l || y <= t) return false;
    b = {UINT(l), UINT(t), 0, UINT(x), UINT(y), 1};
    return true;
}

class WgcCapture final : public ICapture {
public:
    WgcCapture(ID3D11Device* dev, HWND hwnd, bool cursor) : hwnd_(hwnd) {
        arrived_ = CreateEventW(nullptr, FALSE, FALSE, nullptr);
        ComPtr<IDXGIDevice> dxgi;
        Check(dev->QueryInterface(IID_PPV_ARGS(&dxgi)), "IDXGIDevice");
        winrt::com_ptr<::IInspectable> dev3d;
        Check(CreateDirect3D11DeviceFromDXGIDevice(dxgi.Get(), dev3d.put()), "WinRT device");
        device_ = dev3d.as<gd::Direct3D11::IDirect3DDevice>();
        const auto interop = winrt::get_activation_factory<gc::GraphicsCaptureItem, IGraphicsCaptureItemInterop>();
        Check(interop->CreateForWindow(hwnd, winrt::guid_of<gc::GraphicsCaptureItem>(), winrt::put_abi(item_)), "CreateForWindow");
        size_ = item_.Size();
        pool_ = gc::Direct3D11CaptureFramePool::CreateFreeThreaded(device_, kFormat, kBuffers, size_);
        onFrame_ = pool_.FrameArrived(winrt::auto_revoke, [e = arrived_](auto&&, auto&&) { SetEvent(e); });
        onClosed_ = item_.Closed(winrt::auto_revoke, [this](auto&&, auto&&) { lost_ = true; SetEvent(arrived_); });
        session_ = pool_.CreateCaptureSession(item_);
        const wchar_t* cls = L"Windows.Graphics.Capture.GraphicsCaptureSession";
        if (ApiInformation::IsPropertyPresent(cls, L"IsCursorCaptureEnabled")) session_.IsCursorCaptureEnabled(cursor);
        if (ApiInformation::IsPropertyPresent(cls, L"IsBorderRequired")) {
            try { session_.IsBorderRequired(false); } catch (const winrt::hresult_error&) {}   // not granted: the border stays
        }
        // newer Windows 11 limits updates to about 60 a second unless asked
        if (ApiInformation::IsPropertyPresent(cls, L"MinUpdateInterval")) session_.MinUpdateInterval(std::chrono::milliseconds(1));
        session_.StartCapture();
    }
    ~WgcCapture() override {
        Release();
        onFrame_.revoke();
        onClosed_.revoke();
        try { if (session_) session_.Close(); if (pool_) pool_.Close(); } catch (const winrt::hresult_error&) {}
        CloseHandle(arrived_);
    }

    bool Next(CapturedFrame& f) override {
        try {
            Release();
            frame_ = pool_.TryGetNextFrame();   // oldest first; a full pool makes the system drop, never this code
            if (!frame_) return false;
            const auto cs = frame_.ContentSize();
            auto access = frame_.Surface().as<::Windows::Graphics::DirectX::Direct3D11::IDirect3DDxgiInterfaceAccess>();
            Check(access->GetInterface(IID_PPV_ARGS(&tex_)), "capture texture");
            D3D11_TEXTURE2D_DESC d{};
            tex_->GetDesc(&d);
            const double time = double(frame_.SystemRelativeTime().count()) * 1e-7;   // same clock as Now()
            RECT outer{};
            DwmGetWindowAttribute(hwnd_, DWMWA_EXTENDED_FRAME_BOUNDS, &outer, sizeof outer);
            const bool ok = Region(ClientOnScreen(hwnd_), {outer.left, outer.top}, std::min<UINT>(d.Width, UINT(std::max(0, cs.Width))),
                                   std::min<UINT>(d.Height, UINT(std::max(0, cs.Height))), f.box);
            if ((cs.Width != size_.Width || cs.Height != size_.Height) && cs.Width > 0 && cs.Height > 0) {
                size_ = cs;
                pool_.Recreate(device_, kFormat, kBuffers, size_);
            }
            if (!ok) { Release(); return false; }
            f.tex = tex_.Get();
            f.time = time;
            return true;
        } catch (const winrt::hresult_error&) {
            Release();
            lost_ = true;
            return false;
        }
    }
    void Release() override {
        tex_.Reset();
        if (frame_) { try { frame_.Close(); } catch (const winrt::hresult_error&) {} frame_ = nullptr; }
    }
    HANDLE Arrived() const override { return arrived_; }
    bool Lost() const override { return lost_; }
    const char* Name() const override { return "wgc"; }

private:
    static constexpr int kBuffers = 4;
    static constexpr auto kFormat = gd::DirectXPixelFormat::B8G8R8A8UIntNormalized;
    HWND hwnd_;
    HANDLE arrived_ = nullptr;
    std::atomic<bool> lost_{false};
    gd::Direct3D11::IDirect3DDevice device_{nullptr};
    gc::GraphicsCaptureItem item_{nullptr};
    gc::Direct3D11CaptureFramePool pool_{nullptr};
    gc::GraphicsCaptureSession session_{nullptr};
    gc::Direct3D11CaptureFrame frame_{nullptr};
    gc::Direct3D11CaptureFramePool::FrameArrived_revoker onFrame_;
    gc::GraphicsCaptureItem::Closed_revoker onClosed_;
    winrt::Windows::Graphics::SizeInt32 size_{};
    ComPtr<ID3D11Texture2D> tex_;
};

class DxgiCapture final : public ICapture {
public:
    DxgiCapture(ID3D11Device* dev, HWND hwnd) : hwnd_(hwnd), mon_(MonitorFromWindow(hwnd, MONITOR_DEFAULTTONEAREST)) {
        ComPtr<IDXGIDevice> dxgi;
        Check(dev->QueryInterface(IID_PPV_ARGS(&dxgi)), "IDXGIDevice");
        ComPtr<IDXGIAdapter> ad;
        Check(dxgi->GetAdapter(&ad), "GetAdapter");
        ComPtr<IDXGIOutput> out;
        for (UINT i = 0; ad->EnumOutputs(i, &out) != DXGI_ERROR_NOT_FOUND; ++i, out.Reset()) {
            DXGI_OUTPUT_DESC d{};
            out->GetDesc(&d);
            if (d.Monitor != mon_) continue;
            origin_ = {d.DesktopCoordinates.left, d.DesktopCoordinates.top};
            ComPtr<IDXGIOutput1> o1;
            Check(out.As(&o1), "IDXGIOutput1");
            Check(o1->DuplicateOutput(dev, &dup_), "DuplicateOutput");
            return;
        }
        throw GpuError(DXGI_ERROR_NOT_FOUND, "the game's monitor is not on this GPU");
    }
    ~DxgiCapture() override { Release(); }

    bool Next(CapturedFrame& f) override {
        Release();
        if (lost_) return false;
        if (MonitorFromWindow(hwnd_, MONITOR_DEFAULTTONEAREST) != mon_) { lost_ = true; return false; }
        DXGI_OUTDUPL_FRAME_INFO info{};
        ComPtr<IDXGIResource> res;
        const HRESULT hr = dup_->AcquireNextFrame(0, &info, &res);
        if (hr == DXGI_ERROR_WAIT_TIMEOUT) return false;
        if (FAILED(hr)) { lost_ = true; return false; }   // mode change, secure desktop, device loss
        held_ = true;
        D3D11_TEXTURE2D_DESC d{};
        if (info.LastPresentTime.QuadPart == 0 || FAILED(res.As(&tex_))) { Release(); return false; }   // pointer only
        tex_->GetDesc(&d);
        if (!Region(ClientOnScreen(hwnd_), origin_, d.Width, d.Height, f.box) || !Touches(info, f.box)) { Release(); return false; }
        f.tex = tex_.Get();
        f.time = FromQpc(info.LastPresentTime.QuadPart);
        return true;
    }
    void Release() override {
        tex_.Reset();
        if (held_) dup_->ReleaseFrame();
        held_ = false;
    }
    bool Lost() const override { return lost_; }
    const char* Name() const override { return "dxgi"; }

private:
    // a screen update elsewhere on the monitor is not a frame of the game
    bool Touches(const DXGI_OUTDUPL_FRAME_INFO& info, const D3D11_BOX& b) {
        if (info.TotalMetadataBufferSize == 0) return true;
        dirty_.resize(info.TotalMetadataBufferSize / sizeof(RECT) + 1);
        UINT bytes = 0;
        if (FAILED(dup_->GetFrameDirtyRects(UINT(dirty_.size() * sizeof(RECT)), dirty_.data(), &bytes)) || bytes == 0) return true;
        for (UINT i = 0; i < bytes / sizeof(RECT); ++i) {
            const RECT& r = dirty_[i];
            if (r.left < LONG(b.right) && r.right > LONG(b.left) && r.top < LONG(b.bottom) && r.bottom > LONG(b.top)) return true;
        }
        return false;
    }

    HWND hwnd_;
    HMONITOR mon_;
    POINT origin_{};
    ComPtr<IDXGIOutputDuplication> dup_;
    ComPtr<ID3D11Texture2D> tex_;
    std::vector<RECT> dirty_;
    bool held_ = false, lost_ = false;
};

std::string Hex(HRESULT hr) {
    char b[24];
    std::snprintf(b, sizeof b, " 0x%08lX", static_cast<unsigned long>(hr));
    return b;
}

template <class F> std::unique_ptr<ICapture> Try(F&& make, std::string& why) {
    try { return make(); }
    catch (const GpuError& e) { why = e.what() + Hex(e.hr); }
    catch (const winrt::hresult_error& e) { why = "capture" + Hex(e.code()); }
    return nullptr;
}

}  // namespace

std::unique_ptr<ICapture> MakeWgcCapture(ID3D11Device* dev, HWND hwnd, bool cursor, std::string& why) {
    return Try([&] { return std::make_unique<WgcCapture>(dev, hwnd, cursor); }, why);
}
std::unique_ptr<ICapture> MakeDxgiCapture(ID3D11Device* dev, HWND hwnd, std::string& why) {
    return Try([&] { return std::make_unique<DxgiCapture>(dev, hwnd); }, why);
}

}  // namespace sbfe2
