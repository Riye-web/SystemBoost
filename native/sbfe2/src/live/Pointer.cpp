#include "Pointer.h"
#include <atomic>
#include <vector>

namespace sbfe2 {

namespace {
std::atomic<bool> g_hidden{false}, g_confined{false};
// OCR_* ids of the system pointers
constexpr UINT kIds[] = {32512, 32513, 32514, 32515, 32516, 32642, 32643, 32644, 32645, 32646, 32648, 32649, 32650, 32651};

BOOL WINAPI OnConsole(DWORD) { RestorePointer(); return FALSE; }
LONG WINAPI OnCrash(EXCEPTION_POINTERS*) { RestorePointer(); return EXCEPTION_CONTINUE_SEARCH; }
}  // namespace

void RestorePointer() {
    if (g_hidden.exchange(false)) SystemParametersInfoW(SPI_SETCURSORS, 0, nullptr, 0);
    if (g_confined.exchange(false)) ClipCursor(nullptr);
}

void InstallPointerSafety() {
    SetConsoleCtrlHandler(OnConsole, TRUE);
    SetUnhandledExceptionFilter(OnCrash);
}

void Pointer::Begin() {
    if (active_) return;
    active_ = true;
    std::vector<BYTE> ones(128, 0xFF), zeros(128, 0);
    for (const UINT id : kIds) {
        const HCURSOR copy = HCURSOR(CopyIcon(LoadCursorW(nullptr, MAKEINTRESOURCEW(id))));
        if (!copy) continue;
        const HCURSOR blank = CreateCursor(GetModuleHandleW(nullptr), 0, 0, 32, 32, ones.data(), zeros.data());
        g_hidden = true;   // before the first change: a crash in between still restores
        if (blank && SetSystemCursor(blank, id)) real_[LoadCursorW(nullptr, MAKEINTRESOURCEW(id))] = copy;
        else { if (blank) DestroyCursor(blank); DestroyCursor(copy); }
    }
}

void Pointer::Confine(const RECT& r) {
    g_confined = true;
    ClipCursor(&r);
}

void Pointer::End() {
    RestorePointer();
    if (!active_) return;
    active_ = false;
    for (auto& k : real_) DestroyCursor(k.second);
    real_.clear();
    pics_.clear();
}

const Pointer::Picture* Pointer::Current(POINT& pos) {
    CURSORINFO ci{sizeof ci};
    if (!GetCursorInfo(&ci) || !(ci.flags & CURSOR_SHOWING) || !ci.hCursor) return nullptr;
    pos = ci.ptScreenPos;
    const auto it = real_.find(ci.hCursor);
    return Make(it != real_.end() ? it->second : ci.hCursor);
}

const Pointer::Picture* Pointer::Make(HCURSOR h) {
    if (const auto it = pics_.find(h); it != pics_.end()) return it->second.srv ? &it->second : nullptr;
    if (pics_.size() > 64) pics_.clear();
    Picture& p = pics_[h];
    ICONINFO ii{};
    if (!GetIconInfo(h, &ii)) return nullptr;
    BITMAP bm{};
    GetObjectW(ii.hbmMask, sizeof bm, &bm);
    const bool mono = !ii.hbmColor;
    const int w = bm.bmWidth, full = bm.bmHeight, n = mono ? full / 2 : full;
    const HDC dc = GetDC(nullptr);
    auto bits = [&](HBITMAP b, int rows) {
        BITMAPINFO bi{};
        bi.bmiHeader = {sizeof(BITMAPINFOHEADER), w, -rows, 1, 32, BI_RGB, 0, 0, 0, 0, 0};
        std::vector<uint32_t> px(size_t(w) * size_t(rows));
        if (b) GetDIBits(dc, b, 0, UINT(rows), px.data(), &bi, DIB_RGB_COLORS);
        return px;
    };
    const auto mask = bits(ii.hbmMask, full), color = bits(ii.hbmColor, n);
    ReleaseDC(nullptr, dc);
    if (ii.hbmMask) DeleteObject(ii.hbmMask);
    if (ii.hbmColor) DeleteObject(ii.hbmColor);
    if (w <= 0 || n <= 0) return nullptr;
    bool alpha = false;
    if (!mono) for (const uint32_t c : color) alpha = alpha || (c >> 24) != 0;
    std::vector<float> px(size_t(w) * size_t(n) * 4);
    for (size_t i = 0; i < size_t(w) * size_t(n); ++i) {
        float* o = &px[i * 4];
        const bool keep = (mask[i] & 0xFFFFFF) != 0;   // AND mask: the screen stays
        const uint32_t c = mono ? ((mask[i + size_t(w) * size_t(n)] & 0xFFFFFF) ? 0xFFFFFFu : 0u) : color[i];
        o[0] = float((c >> 16) & 255) / 255.f; o[1] = float((c >> 8) & 255) / 255.f; o[2] = float(c & 255) / 255.f;
        if (!mono && alpha) o[3] = float(c >> 24) / 255.f;
        else o[3] = !keep ? 1.f : (c & 0xFFFFFF) ? -1.f : 0.f;   // XOR on a kept pixel: inverted
    }
    D3D11_TEXTURE2D_DESC d{UINT(w), UINT(n), 1, 1, DXGI_FORMAT_R32G32B32A32_FLOAT, {1, 0}, D3D11_USAGE_IMMUTABLE, D3D11_BIND_SHADER_RESOURCE, 0, 0};
    const D3D11_SUBRESOURCE_DATA sd{px.data(), UINT(w) * 16, 0};
    ComPtr<ID3D11Texture2D> tex;
    if (FAILED(dev_->CreateTexture2D(&d, &sd, &tex)) || FAILED(dev_->CreateShaderResourceView(tex.Get(), nullptr, &p.srv))) return nullptr;
    p.w = UINT(w); p.h = UINT(n);
    p.hotX = int(ii.xHotspot); p.hotY = int(ii.yHotspot);
    return &p;
}

}  // namespace sbfe2
