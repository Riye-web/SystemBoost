// SB Capture: frames of one window from the operating system's own capture services.
// Never opens, injects into or reads the memory of the captured program.
#pragma once
#include "../gpu/GpuKit.h"
#include <memory>
#include <string>

namespace sbfe2 {

struct CapturedFrame {
    ID3D11Texture2D* tex = nullptr;
    D3D11_BOX box{};           // the window's client area inside tex
    double time = 0;           // seconds, QPC clock
};

class ICapture {
public:
    virtual ~ICapture() = default;
    // The oldest frame not handed out yet, in arrival order. False = none now. Valid until Release().
    virtual bool Next(CapturedFrame& f) = 0;
    virtual void Release() = 0;
    virtual HANDLE Arrived() const { return nullptr; }   // auto-reset event, null = has to be polled
    virtual bool Lost() const = 0;                       // the source ended or failed: make a new one
    virtual const char* Name() const = 0;
};

// Windows.Graphics.Capture. Null and `why` when it cannot start.
std::unique_ptr<ICapture> MakeWgcCapture(ID3D11Device* dev, HWND hwnd, bool cursor, std::string& why);
// DXGI desktop duplication: only when the user chose it.
std::unique_ptr<ICapture> MakeDxgiCapture(ID3D11Device* dev, HWND hwnd, std::string& why);

double Now();                          // QPC seconds
double FromQpc(LONGLONG v);
RECT ClientOnScreen(HWND h);

}  // namespace sbfe2
