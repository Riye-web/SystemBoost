// Windows.Graphics.Capture source (MSVC + C++/WinRT, Windows 10 2004+).
// Built only when SBFG_WITH_WGC is defined (see CMakeLists.txt).
#ifdef SBFG_WITH_WGC
#include "Capture.h"
#include <atomic>
#include <dwmapi.h>
#include <inspectable.h>
#include <cstdio>
#include <windows.graphics.capture.interop.h>
#include <windows.graphics.directx.direct3d11.interop.h>
#include <winrt/Windows.Foundation.h>
#include <winrt/Windows.Foundation.Metadata.h>
#include <winrt/Windows.Graphics.Capture.h>
#include <winrt/Windows.Graphics.DirectX.Direct3D11.h>

namespace wgc = winrt::Windows::Graphics::Capture;
namespace wd3d = winrt::Windows::Graphics::DirectX::Direct3D11;

namespace sbfg {

class WgcCapture final : public ICapture {
public:
    WgcCapture(ID3D11Device* dev, HWND hwnd, bool cursor) : hwnd_(hwnd), cursor_(cursor) {
        ComPtr<IDXGIDevice> dxgi;
        Check(dev->QueryInterface(IID_PPV_ARGS(&dxgi)), "IDXGIDevice");
        winrt::com_ptr<::IInspectable> insp;
        Check(CreateDirect3D11DeviceFromDXGIDevice(dxgi.Get(), insp.put()), "CreateDirect3D11DeviceFromDXGIDevice");
        device_ = insp.as<wd3d::IDirect3DDevice>();
        run_.Open(device_, hwnd, cursor);
    }

    ~WgcCapture() override {
        EndProbe();
        Release();
        run_.Close();
    }

    bool TryGet(CapturedFrame& f) override {
        try { return TryGetImpl(f); }
        catch (const winrt::hresult_error&) {  // window closing, device lost
            failed_ = true;
            Release();
            f.texture = nullptr;
            return false;
        }
    }

    bool Broken() const override { return failed_ || (run_.closed && *run_.closed); }

    // A new capture starts with the window's present picture, also when nothing in it moves.
    bool CanProbe() const override { return true; }
    bool StartProbe() override {
        EndProbe();
        try { probe_.Open(device_, hwnd_, cursor_); return true; }
        catch (const winrt::hresult_error&) {}
        catch (const HrError&) {}
        EndProbe();
        return false;
    }
    Probe ProbeAnswer(CapturedFrame& f, bool want) override {
        if (!probe_.pool) return Probe::Failed;
        try {
            auto fr = probe_.pool.TryGetNextFrame();
            if (!fr) return Probe::Waiting;
            Release();
            f.texture = nullptr;
            run_.Close();
            run_ = std::move(probe_);
            probe_ = {};
            failed_ = false;
            if (want) Take(fr, 1, f);
            else fr.Close();
            return Probe::Alive;
        } catch (const winrt::hresult_error&) {
            EndProbe();
            return Probe::Failed;
        }
    }
    void EndProbe() override { probe_.Close(); }

    bool TryGetImpl(CapturedFrame& f) {
        // drain to the newest frame (older ones would only add latency)
        wgc::Direct3D11CaptureFrame newest{nullptr};
        int frames = 0;
        while (auto fr = run_.pool.TryGetNextFrame()) { newest = fr; ++frames; }
        if (!newest) return false;
        return Take(newest, frames, f);
    }

    bool Take(const wgc::Direct3D11CaptureFrame& newest, int frames, CapturedFrame& f) {
        Release();
        frame_ = newest;
        auto cs = frame_.ContentSize();
        if (cs.Width != run_.size.Width || cs.Height != run_.size.Height) {  // window resized
            run_.size = cs;
            run_.pool.Recreate(device_, winrt::Windows::Graphics::DirectX::DirectXPixelFormat::B8G8R8A8UIntNormalized, kBuffers, run_.size);
        }
        auto access = frame_.Surface().as<::Windows::Graphics::DirectX::Direct3D11::IDirect3DDxgiInterfaceAccess>();
        Check(access->GetInterface(IID_PPV_ARGS(&tex_)), "GetInterface(tex)");

        // client area inside the captured window image (which starts at the
        // DWM extended frame bounds)
        RECT frameR{};
        DwmGetWindowAttribute(hwnd_, DWMWA_EXTENDED_FRAME_BOUNDS, &frameR, sizeof frameR);
        RECT c = ClientRectScreen(hwnd_);
        D3D11_TEXTURE2D_DESC d{};
        tex_->GetDesc(&d);
        LONG l = std::max<LONG>(0, c.left - frameR.left), t = std::max<LONG>(0, c.top - frameR.top);
        LONG r = std::min<LONG>(LONG(std::min<UINT>(d.Width, UINT(cs.Width))), c.right - frameR.left);
        LONG b = std::min<LONG>(LONG(std::min<UINT>(d.Height, UINT(cs.Height))), c.bottom - frameR.top);
        if (r <= l || b <= t) { Release(); f.texture = nullptr; return false; }
        f.texture = tex_.Get();
        f.box = {UINT(l), UINT(t), 0, UINT(r), UINT(b), 1};
        // SystemRelativeTime = QPC converted to 100 ns ticks (same clock as QpcNow)
        f.time = double(frame_.SystemRelativeTime().count()) * 1e-7;
        f.frames = frames;
        failed_ = false;
        return true;
    }

    void Release() override {
        tex_.Reset();
        if (frame_) {
            try { frame_.Close(); } catch (const winrt::hresult_error&) {}
            frame_ = nullptr;
        }
    }
    const char* Name() const override { return "wgc"; }

private:
    // the frame in use, the next one, and one more while the engine waits on the GPU
    static constexpr int kBuffers = 3;

    // One running capture of the window. A probe is a second one.
    struct Running {
        wgc::GraphicsCaptureItem item{nullptr};
        wgc::Direct3D11CaptureFramePool pool{nullptr};
        wgc::GraphicsCaptureSession session{nullptr};
        winrt::Windows::Graphics::SizeInt32 size{};
        std::shared_ptr<std::atomic<bool>> closed;   // set by Windows on a thread of its own

        void Open(const wd3d::IDirect3DDevice& device, HWND hwnd, bool cursor) {
            auto interop = winrt::get_activation_factory<wgc::GraphicsCaptureItem, IGraphicsCaptureItemInterop>();
            Check(interop->CreateForWindow(hwnd, winrt::guid_of<wgc::GraphicsCaptureItem>(), winrt::put_abi(item)),
                  "CreateForWindow");
            closed = std::make_shared<std::atomic<bool>>(false);
            item.Closed([flag = closed](auto&&, auto&&) { *flag = true; });
            size = item.Size();
            pool = wgc::Direct3D11CaptureFramePool::CreateFreeThreaded(
                device, winrt::Windows::Graphics::DirectX::DirectXPixelFormat::B8G8R8A8UIntNormalized, kBuffers, size);
            session = pool.CreateCaptureSession(item);
            using winrt::Windows::Foundation::Metadata::ApiInformation;
            if (ApiInformation::IsPropertyPresent(L"Windows.Graphics.Capture.GraphicsCaptureSession", L"IsCursorCaptureEnabled"))
                session.IsCursorCaptureEnabled(cursor);
            if (ApiInformation::IsPropertyPresent(L"Windows.Graphics.Capture.GraphicsCaptureSession", L"IsBorderRequired")) {
                try { session.IsBorderRequired(false); }   // Windows 11: no yellow border
                catch (const winrt::hresult_error&) {}       // not allowed -> keep the border
            }
            // Windows 11 24H2 limits updates to about 60 per second by default, and on a
            // 144 Hz display that lands on every third vblank: at most 48 fps, 20.8 ms apart.
            if (ApiInformation::IsPropertyPresent(L"Windows.Graphics.Capture.GraphicsCaptureSession", L"MinUpdateInterval"))
                session.MinUpdateInterval(std::chrono::milliseconds(1));
            session.StartCapture();
        }
        void Close() {
            try {
                if (session) session.Close();
                if (pool) pool.Close();
            } catch (const winrt::hresult_error&) {}   // gone already (device lost)
            session = nullptr;
            pool = nullptr;
            item = nullptr;
        }
    };

    HWND hwnd_;
    bool cursor_;
    bool failed_ = false;   // a call into the capture failed and no frame has come since
    wd3d::IDirect3DDevice device_{nullptr};
    Running run_, probe_;
    wgc::Direct3D11CaptureFrame frame_{nullptr};
    ComPtr<ID3D11Texture2D> tex_;
};

std::unique_ptr<ICapture> CreateWgcCapture(ID3D11Device* dev, HWND hwnd, bool cursor, std::string* why) {
    char buf[128] = "";
    try {
        return std::make_unique<WgcCapture>(dev, hwnd, cursor);
    } catch (const winrt::hresult_error& e) {
        std::snprintf(buf, sizeof buf, "hr=0x%08lX", static_cast<unsigned long>(e.code().value));
    } catch (const HrError& e) {
        std::snprintf(buf, sizeof buf, "%s hr=0x%08lX", e.what, static_cast<unsigned long>(e.hr));
    }
    if (why) *why = buf;
    return nullptr;  // the caller stops and the app asks the user (no switch to DXGI behind their back)
}

}  // namespace sbfg
#endif
