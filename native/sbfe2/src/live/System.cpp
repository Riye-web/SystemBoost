#include "System.h"
#include "Capture.h"
#include "Protocol.h"
#include <dwmapi.h>

namespace sbfe2 {

std::string Utf8(const wchar_t* w) {
    const int n = w ? WideCharToMultiByte(CP_UTF8, 0, w, -1, nullptr, 0, nullptr, nullptr) : 0;
    if (n <= 1) return {};
    std::string s(size_t(n), '\0');
    WideCharToMultiByte(CP_UTF8, 0, w, -1, s.data(), n, nullptr, nullptr);
    s.resize(size_t(n) - 1);
    return s;
}
std::wstring Wide(const std::string& s) {
    const int n = MultiByteToWideChar(CP_UTF8, 0, s.c_str(), -1, nullptr, 0);
    if (n <= 1) return {};
    std::wstring w(size_t(n), L'\0');
    MultiByteToWideChar(CP_UTF8, 0, s.c_str(), -1, w.data(), n);
    w.resize(size_t(n) - 1);
    return w;
}

std::vector<GpuInfo> ListGpus() {
    std::vector<GpuInfo> out;
    ComPtr<IDXGIFactory1> f;
    Check(CreateDXGIFactory1(IID_PPV_ARGS(&f)), "CreateDXGIFactory1");
    ComPtr<IDXGIAdapter1> a;
    for (UINT i = 0; f->EnumAdapters1(i, &a) != DXGI_ERROR_NOT_FOUND; ++i, a.Reset()) {
        DXGI_ADAPTER_DESC1 d{};
        a->GetDesc1(&d);
        if (d.Flags & DXGI_ADAPTER_FLAG_SOFTWARE) continue;
        GpuInfo g;
        g.index = int(i);
        g.name = Utf8(d.Description);
        g.dedicatedMB = uint64_t(d.DedicatedVideoMemory) >> 20;
        g.integrated = g.dedicatedMB < 512;
        ComPtr<IDXGIOutput> o;
        g.hasOutputs = a->EnumOutputs(0, &o) != DXGI_ERROR_NOT_FOUND;
        out.push_back(g);
    }
    return out;
}

std::string GpusLine(const std::vector<GpuInfo>& gpus) {
    std::string l = "[";
    for (const auto& g : gpus) {
        JsonLine j("gpu");
        j.Int("index", g.index).Str("name", g.name).Int("dedicatedMB", int64_t(g.dedicatedMB))
            .Bool("integrated", g.integrated).Bool("hasOutputs", g.hasOutputs);
        if (l.size() > 1) l += ',';
        l += j.End();
    }
    return JsonLine("gpus").Raw("list", l + "]").End();
}

std::string WindowsLine() {
    std::string l = "[";
    EnumWindows([](HWND h, LPARAM p) -> BOOL {
        auto& s = *reinterpret_cast<std::string*>(p);
        if (!IsWindowVisible(h) || GetWindow(h, GW_OWNER) || (GetWindowLongW(h, GWL_EXSTYLE) & WS_EX_TOOLWINDOW)) return TRUE;
        BOOL cloaked = FALSE;
        DwmGetWindowAttribute(h, DWMWA_CLOAKED, &cloaked, sizeof cloaked);
        const RECT r = ClientOnScreen(h);
        wchar_t title[256] = {};
        GetWindowTextW(h, title, 256);
        if (cloaked || r.right - r.left < 200 || r.bottom - r.top < 150 || !title[0]) return TRUE;
        JsonLine j("window");
        j.Raw("id", std::to_string(reinterpret_cast<uintptr_t>(h))).Str("app", "").Str("title", Utf8(title))
            .Int("w", r.right - r.left).Int("h", r.bottom - r.top);
        if (s.size() > 1) s += ',';
        s += j.End();
        return TRUE;
    }, reinterpret_cast<LPARAM>(&l));
    return JsonLine("windows").Raw("list", l + "]").End();
}

int AdapterOfWindow(HWND h, const std::vector<GpuInfo>& g) {
    const HMONITOR mon = MonitorFromWindow(h, MONITOR_DEFAULTTONEAREST);
    ComPtr<IDXGIFactory1> f;
    if (SUCCEEDED(CreateDXGIFactory1(IID_PPV_ARGS(&f)))) {
        ComPtr<IDXGIAdapter1> a;
        for (UINT i = 0; f->EnumAdapters1(i, &a) != DXGI_ERROR_NOT_FOUND; ++i, a.Reset()) {
            ComPtr<IDXGIOutput> o;
            for (UINT k = 0; a->EnumOutputs(k, &o) != DXGI_ERROR_NOT_FOUND; ++k, o.Reset()) {
                DXGI_OUTPUT_DESC d{};
                if (SUCCEEDED(o->GetDesc(&d)) && d.Monitor == mon) return int(i);
            }
        }
    }
    return g.empty() ? 0 : g[0].index;
}

int PickGpu(const std::string& wish, HWND game, const std::vector<GpuInfo>& g, std::string& why) {
    const int display = AdapterOfWindow(game, g);
    why = "display GPU";
    if (wish == "same") return display;
    if (wish == "igpu") {
        for (const auto& x : g) if (x.integrated) { why = "integrated GPU"; return x.index; }
        why = "no integrated GPU found, using display GPU";
        return display;
    }
    for (const auto& x : g) if (x.index == std::atoi(wish.c_str())) { why = "chosen GPU"; return x.index; }
    why = "chosen GPU not found, using display GPU";
    return display;
}

double RefreshRate(HWND h) {
    MONITORINFOEXW mi{};
    mi.cbSize = sizeof mi;
    DEVMODEW dm{};
    dm.dmSize = sizeof dm;
    if (GetMonitorInfoW(MonitorFromWindow(h, MONITOR_DEFAULTTONEAREST), &mi) &&
        EnumDisplaySettingsW(mi.szDevice, ENUM_CURRENT_SETTINGS, &dm) && dm.dmDisplayFrequency > 1) return dm.dmDisplayFrequency;
    return 60;
}

std::string RaiseGpuClass(ID3D11Device* dev, const std::string& wish, bool& thread) {
    static const char* const names[] = {"idle", "below_normal", "normal", "above_normal", "high", "realtime"};
    thread = false;
    if (wish == "off") return "normal";
    using Fn = LONG(WINAPI*)(HANDLE, int);
    const HMODULE gdi = GetModuleHandleW(L"gdi32.dll");
    const auto set = gdi ? reinterpret_cast<Fn>(reinterpret_cast<void*>(GetProcAddress(gdi, "D3DKMTSetProcessSchedulingPriorityClass"))) : nullptr;
    int got = 2;
    if (set) {
        const bool pick = wish == "auto";
        const int first = pick ? 4 : std::atoi(wish.c_str()), last = pick ? 3 : first;
        for (int c = first; c >= last; --c) if (set(GetCurrentProcess(), c) >= 0) { got = c; break; }
    }
    ComPtr<IDXGIDevice> d;
    if (got > 2 && SUCCEEDED(dev->QueryInterface(IID_PPV_ARGS(&d)))) thread = SUCCEEDED(d->SetGPUThreadPriority(7));
    return names[got];
}

}  // namespace sbfe2
