// SB output window: a click-through, never focused window exactly over the game, and the
// swap chain in it. Present hands the frame over at once; nothing here waits for a refresh.
#pragma once
#include "../gpu/GpuKit.h"

namespace sbfe2 {

struct CursorPicture {
    ID3D11ShaderResourceView* srv = nullptr;   // rgb + a; a < 0 = invert what is under it
    float x = 0, y = 0, w = 0, h = 0;          // in output pixels, relative to the picture
};

class Overlay {
public:
    // hiddenFromCapture: only for screen duplication, which would otherwise copy this window into itself.
    Overlay(Gpu& gpu, bool hiddenFromCapture);
    ~Overlay();
    Overlay(const Overlay&) = delete;
    Overlay& operator=(const Overlay&) = delete;

    void Place(const RECT& r);
    // pic: where the picture goes inside the window (black around it); scale: filter instead of copying
    void Present(const Tex& frame, const RECT& pic, bool scale, float sharpness, const CursorPicture& cursor);
    void Show(bool on);
    bool Visible() const { return visible_; }
    HWND Hwnd() const { return hwnd_; }
    bool ShownCount(UINT& n) const;
    struct Timing { double sumMs = 0, maxMs = 0; int count = 0; };
    Timing TakeTiming() { Timing t = timing_; timing_ = {}; return t; }

private:
    void Buffers(UINT w, UINT h);
    Gpu& gpu_;
    HWND hwnd_ = nullptr;
    RECT rect_{};
    bool visible_ = false;
    ComPtr<IDXGISwapChain1> swap_;
    ComPtr<ID3D11RenderTargetView> rtv_;
    ComPtr<IUnknown> dcomp_, target_, visual_;
    ComPtr<ID3D11VertexShader> vs_;
    ComPtr<ID3D11PixelShader> ps_;
    ComPtr<ID3D11Buffer> cb_;
    Timing timing_;
};

}  // namespace sbfe2
