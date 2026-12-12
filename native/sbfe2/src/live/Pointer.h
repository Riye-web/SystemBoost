// Mouse pointer while the picture is enlarged: the real one is hidden and kept inside the
// game, and its picture is drawn at the enlarged position. Put back on every way out:
// RestorePointer() is safe from any thread, a crash filter and a console handler.
#pragma once
#include "../gpu/GpuKit.h"
#include <map>

namespace sbfe2 {

void InstallPointerSafety();   // once, before the first Begin()
void RestorePointer();         // idempotent

class Pointer {
public:
    struct Picture { ComPtr<ID3D11ShaderResourceView> srv; UINT w = 0, h = 0; int hotX = 0, hotY = 0; };
    explicit Pointer(ID3D11Device* dev) : dev_(dev) {}
    ~Pointer() { End(); }
    void Begin();
    void Confine(const RECT& r);
    void End();
    bool Active() const { return active_; }
    // Null while the game hides it.
    const Picture* Current(POINT& pos);

private:
    const Picture* Make(HCURSOR h);
    ID3D11Device* dev_;
    bool active_ = false;
    std::map<HCURSOR, HCURSOR> real_;   // blank shared handle -> copy of the real one
    std::map<HCURSOR, Picture> pics_;
};

}  // namespace sbfe2
