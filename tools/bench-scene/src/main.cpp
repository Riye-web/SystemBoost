// SystemBoost test scene (sb_bench_scene.exe): a D3D11 window that stands in for a game, so the owner can measure
// SystemBoost the same way every time without an online game. No admin rights, no network, no files read, no
// third-party assets: everything on screen is drawn by the pixel shader below from the frame slot alone.
//
//   sb_bench_scene.exe --fps 60 --res 1920x1080 --mode windowed --load medium [--seconds 60] [--frames N] [--log f.csv]
//
// On screen: four scenes that cut every --cut seconds (scrolling stripes, a moving diagonal grid, a zooming tunnel,
// scrolling text-like rows), six moving balls, a fast bar that crosses the screen, and a fixed HUD (frame counter,
// scene number, crosshair, minimap, the orange scene clock). The HUD stays still while the picture under it moves,
// the way game HUDs do.
// stdout: {"ready":...} when the first frame is on screen, and the ExitJson line (BenchScene.h) at the end.
#include <d3d11.h>
#include <d3dcompiler.h>
#include <dxgi1_5.h>
#include <windows.h>
#include <wrl/client.h>

#include <cstdio>
#include <string>
#include <vector>

#include "BenchScene.h"

using Microsoft::WRL::ComPtr;

namespace {

const char kShader[] = R"(
cbuffer Scene : register(b0) {
    float2 res; float t; float fps;
    uint frame; uint scene; uint iters; float cut;
};

struct V { float4 pos : SV_Position; };

V vs(uint id : SV_VertexID) {
    V o;
    float2 p = float2((id << 1) & 2, id & 2);
    o.pos = float4(p * float2(2, -2) + float2(-1, 1), 0, 1);
    return o;
}

static const uint kDigits[10] = { 0x7B6F, 0x2C97, 0x73E7, 0x73CF, 0x5BC9, 0x79CF, 0x79EF, 0x7249, 0x7BEF, 0x7BCF };

// 1 where the pixel is on a lit cell of the number drawn right-aligned in a box of n digits at origin.
float Number(uint value, uint n, float2 px, float2 origin, float cell) {
    float2 q = (px - origin) / cell;                 // in font cells; a digit is 3x5 plus a 1-cell gap
    if (q.x < 0 || q.y < 0 || q.y >= 5 || q.x >= n * 4.0) return 0;
    uint slot = (uint)(q.x / 4.0);
    float cx = q.x - slot * 4.0;
    if (cx >= 3) return 0;
    uint d = value;
    for (uint i = slot + 1; i < n; ++i) d /= 10;
    d %= 10;
    uint bit = 14 - ((uint)q.y * 3 + (uint)cx);
    return (kDigits[d] >> bit) & 1;
}

float3 Palette(float x, float3 a, float3 b, float3 c, float3 d) { return a + b * cos(6.28318 * (c * x + d)); }

float3 Background(float2 uv, float aspect) {
    float2 p = float2(uv.x * aspect, uv.y);
    if (scene == 0) {        // vertical stripes scrolling right, a checker drifting down
        float s = step(0.5, frac(uv.x * 24 - t * 4));
        float k = step(0.5, frac(floor(p.x * 8) * 0.5 + floor(p.y * 8 - t * 2) * 0.5));
        return lerp(float3(0.10, 0.11, 0.16), float3(0.80, 0.82, 0.90), s * 0.8) * (0.75 + 0.25 * k);
    }
    if (scene == 1) {        // diagonal grid moving up-left, colours cycling
        float g = frac((p.x + p.y) * 10 + t * 1.5);
        float h = frac((p.x - p.y) * 10 - t * 0.7);
        float grid = step(g, 0.08) + step(h, 0.08);
        return Palette(p.x * 0.3 + t * 0.1, float3(0.4, 0.3, 0.3), float3(0.3, 0.3, 0.3), float3(1, 1, 1), float3(0.0, 0.33, 0.67)) * 0.5 + grid * 0.5;
    }
    if (scene == 2) {        // zooming tunnel with turning spokes
        float2 c = p - float2(aspect * 0.5, 0.5);
        float r = max(length(c), 1e-3);
        float a = atan2(c.y, c.x);
        float ring = step(0.5, frac(log(r) * 5 - t * 1.5));
        float spoke = step(0.5, frac(a / 6.28318 * 16 + t * 0.25));
        return lerp(float3(0.05, 0.10, 0.06), float3(0.30, 0.85, 0.45), 0.6 * ring + 0.4 * spoke);
    }
    // scene 3: rows of word-like dashes scrolling up (fine detail, like a chat log or a menu)
    float y = uv.y * 40 + t * 3;
    float row = floor(y);
    float word = floor(uv.x * 48);
    float hash = frac(sin(row * 12.9898 + word * 78.233) * 43758.5453);
    float on = step(0.35, hash) * step(frac(y), 0.45) * step(0.04, frac(uv.x * 48));
    return lerp(float3(0.13, 0.08, 0.16), float3(0.95, 0.90, 1.0), on);
}

float4 ps(V i) : SV_Target {
    float2 px = i.pos.xy;
    float2 uv = px / res;
    float aspect = res.x / res.y;
    float2 p = float2(uv.x * aspect, uv.y);
    float3 col = Background(uv, aspect);

    // extra GPU work (--load): a sum the compiler cannot drop, added faintly
    float acc = 0;
    [loop] for (uint k = 0; k < iters; ++k) acc += sin(dot(uv, float2(k * 1.31 + 1, k * 0.71 + 2)) * 9 + t);
    col += acc * (0.02 / max(1.0, (float)iters));

    // six moving balls
    for (uint b = 0; b < 6; ++b) {
        float fb = (float)b;
        float2 c = float2(0.5 * aspect + 0.40 * aspect * sin(t * (0.7 + 0.23 * fb) + fb),
                          0.5 + 0.38 * cos(t * (0.9 + 0.17 * fb) + 2 * fb));
        float d = length(p - c);
        float3 bc = Palette(fb / 6 + scene * 0.25, float3(0.6, 0.5, 0.5), float3(0.4, 0.4, 0.4), float3(1, 1, 1), float3(0.0, 0.1, 0.2));
        col = lerp(col, bc, step(d, 0.045));
        col = lerp(col, float3(1, 1, 1), step(abs(d - 0.045), 0.004));
    }
    // a bar crossing the screen every two seconds (fast motion)
    col = lerp(col, float3(1, 1, 1), step(abs(uv.x - frac(t * 0.5)), 0.006));

    // HUD: still on screen while everything under it moves
    float s = res.y / 1080.0;
    if (px.x < 420 * s && px.y < 120 * s) col = lerp(col, float3(0, 0, 0), 0.75);
    float text = Number(frame, 8, px, float2(20, 20) * s, 6 * s) + Number(scene + 1, 1, px, float2(230, 70) * s, 6 * s) +
                 Number((uint)fps, 3, px, float2(20, 70) * s, 6 * s);
    col = lerp(col, float3(1, 1, 1), saturate(text));
    float2 m = abs(px - res * 0.5);                                       // crosshair
    col = lerp(col, float3(1, 1, 1), step(min(m.x, m.y), 1.5 * s) * step(max(m.x, m.y), 18 * s));
    float2 mapO = res - float2(260, 200) * s, mapS = float2(240, 180) * s;   // minimap
    if (all(px > mapO) && all(px < mapO + mapS)) {
        col = lerp(col, float3(0.02, 0.02, 0.02), 0.8);
        float2 c0 = float2(0.5 + 0.40 * sin(t * 0.7), 0.5 + 0.38 * cos(t * 0.9));
        col = lerp(col, float3(1.0, 0.478, 0.102), step(length((px - mapO) / mapS - c0), 0.04));
    }
    float clock = frac(t / cut);                                          // the orange scene clock
    if (px.y > res.y - 8 * s && uv.x < clock) col = float3(1.0, 0.478, 0.102);
    return float4(saturate(col), 1);
}
)";

struct alignas(16) SceneConstants {
    float res[2];
    float t, fps;
    UINT frame, scene, iters;
    float cut;
};

bool g_quit = false;

LRESULT CALLBACK Proc(HWND h, UINT m, WPARAM w, LPARAM l) {
    switch (m) {
    case WM_KEYDOWN:
        if (w == VK_ESCAPE) { DestroyWindow(h); return 0; }
        break;
    case WM_GETMINMAXINFO: {   // a window as large as asked, even beyond the screen
        auto* mm = reinterpret_cast<MINMAXINFO*>(l);
        mm->ptMaxTrackSize = {16384, 16384};
        return 0;
    }
    case WM_DESTROY:
        g_quit = true;
        PostQuitMessage(0);
        return 0;
    case WM_ERASEBKGND: return 1;
    }
    return DefWindowProcW(h, m, w, l);
}

double Now() {
    static const LARGE_INTEGER f = [] { LARGE_INTEGER v; QueryPerformanceFrequency(&v); return v; }();
    LARGE_INTEGER c;
    QueryPerformanceCounter(&c);
    return double(c.QuadPart) / double(f.QuadPart);
}

std::string Utf8(const wchar_t* s) {
    const int n = WideCharToMultiByte(CP_UTF8, 0, s, -1, nullptr, 0, nullptr, nullptr);
    std::string out(n > 0 ? size_t(n - 1) : 0, '\0');
    if (n > 1) WideCharToMultiByte(CP_UTF8, 0, s, -1, out.data(), n, nullptr, nullptr);
    return out;
}

std::wstring Wide(const std::string& s) {
    const int n = MultiByteToWideChar(CP_UTF8, 0, s.c_str(), -1, nullptr, 0);
    std::wstring out(n > 0 ? size_t(n - 1) : 0, L'\0');
    if (n > 1) MultiByteToWideChar(CP_UTF8, 0, s.c_str(), -1, out.data(), n);
    return out;
}

void Say(const std::string& line) {
    std::fputs(line.c_str(), stdout);
    std::fputc('\n', stdout);
    std::fflush(stdout);
}

int Fail(const char* what, HRESULT hr) {
    char buf[160];
    std::snprintf(buf, sizeof buf, "{\"error\":\"%s\",\"hr\":\"0x%08lX\"}", what, (unsigned long)hr);
    Say(buf);
    return 1;
}

ComPtr<ID3DBlob> Compile(const char* entry, const char* target) {
    ComPtr<ID3DBlob> code, errors;
    if (FAILED(D3DCompile(kShader, sizeof kShader - 1, "bench_scene", nullptr, nullptr, entry, target,
                          D3DCOMPILE_OPTIMIZATION_LEVEL3, 0, &code, &errors))) {
        if (errors) std::fprintf(stderr, "%s\n", static_cast<const char*>(errors->GetBufferPointer()));
        return nullptr;
    }
    return code;
}

}  // namespace

int WINAPI wWinMain(HINSTANCE inst, HINSTANCE, PWSTR, int) {
    std::vector<std::string> args;
    for (int i = 1; i < __argc; ++i) args.push_back(Utf8(__wargv[i]));
    const bench::Options o = bench::Parse(args);
    if (o.help) { std::fputs(bench::Usage(), stdout); return 0; }
    if (!o.error.empty()) {
        Say("{\"error\":\"bad arguments\"}");
        std::fprintf(stderr, "%s\n%s", o.error.c_str(), bench::Usage());
        return 2;
    }
    SetProcessDpiAwarenessContext(DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2);   // client size in real pixels

    WNDCLASSW wc{};
    wc.lpfnWndProc = Proc;
    wc.hInstance = inst;
    wc.lpszClassName = L"SystemBoostBenchScene";
    wc.hCursor = LoadCursorW(nullptr, IDC_ARROW);
    wc.hIcon = LoadIconW(nullptr, IDI_APPLICATION);
    RegisterClassW(&wc);
    const DWORD style = o.mode == bench::WindowMode::Borderless ? WS_POPUP
                                                                 : WS_OVERLAPPED | WS_CAPTION | WS_SYSMENU | WS_MINIMIZEBOX;
    RECT r{0, 0, o.width, o.height};
    AdjustWindowRect(&r, style, FALSE);
    int x = 40, y = 40;
    if (o.mode == bench::WindowMode::Borderless) {
        MONITORINFO mi{sizeof mi};
        GetMonitorInfoW(MonitorFromPoint({0, 0}, MONITOR_DEFAULTTOPRIMARY), &mi);
        x = mi.rcMonitor.left;
        y = mi.rcMonitor.top;
    }
    const std::wstring title = Wide(bench::TitleUtf8(o));
    HWND hwnd = CreateWindowExW(0, wc.lpszClassName, title.c_str(), style, x, y, r.right - r.left, r.bottom - r.top,
                                nullptr, nullptr, inst, nullptr);
    if (!hwnd) return Fail("window", HRESULT_FROM_WIN32(GetLastError()));

    ComPtr<ID3D11Device> dev;
    ComPtr<ID3D11DeviceContext> ctx;
    const D3D_FEATURE_LEVEL levels[] = {D3D_FEATURE_LEVEL_11_0};
    HRESULT hr = D3D11CreateDevice(nullptr, D3D_DRIVER_TYPE_HARDWARE, nullptr, 0, levels, 1, D3D11_SDK_VERSION, &dev,
                                   nullptr, &ctx);
    if (FAILED(hr)) return Fail("device", hr);
    ComPtr<IDXGIDevice> dxgiDev;
    ComPtr<IDXGIAdapter> adapter;
    ComPtr<IDXGIFactory2> factory;
    dev.As(&dxgiDev);
    dxgiDev->GetAdapter(&adapter);
    hr = adapter->GetParent(IID_PPV_ARGS(&factory));
    if (FAILED(hr)) return Fail("factory", hr);
    BOOL tearing = FALSE;
    if (ComPtr<IDXGIFactory5> f5; SUCCEEDED(factory.As(&f5)))
        if (FAILED(f5->CheckFeatureSupport(DXGI_FEATURE_PRESENT_ALLOW_TEARING, &tearing, sizeof tearing))) tearing = FALSE;

    DXGI_SWAP_CHAIN_DESC1 sd{};
    sd.Width = UINT(o.width);
    sd.Height = UINT(o.height);
    sd.Format = DXGI_FORMAT_B8G8R8A8_UNORM;
    sd.SampleDesc.Count = 1;
    sd.BufferUsage = DXGI_USAGE_RENDER_TARGET_OUTPUT;
    sd.BufferCount = 2;
    sd.SwapEffect = DXGI_SWAP_EFFECT_FLIP_DISCARD;
    sd.Scaling = DXGI_SCALING_STRETCH;
    sd.Flags = tearing ? DXGI_SWAP_CHAIN_FLAG_ALLOW_TEARING : 0;
    ComPtr<IDXGISwapChain1> swap;
    hr = factory->CreateSwapChainForHwnd(dev.Get(), hwnd, &sd, nullptr, nullptr, &swap);
    if (FAILED(hr)) return Fail("swap chain", hr);
    factory->MakeWindowAssociation(hwnd, DXGI_MWA_NO_ALT_ENTER);   // stays windowed / borderless

    ComPtr<ID3D11Texture2D> back;
    ComPtr<ID3D11RenderTargetView> rtv;
    swap->GetBuffer(0, IID_PPV_ARGS(&back));
    hr = dev->CreateRenderTargetView(back.Get(), nullptr, &rtv);
    if (FAILED(hr)) return Fail("render target", hr);
    auto vsCode = Compile("vs", "vs_5_0");
    auto psCode = Compile("ps", "ps_5_0");
    if (!vsCode || !psCode) return Fail("shader", E_FAIL);
    ComPtr<ID3D11VertexShader> vs;
    ComPtr<ID3D11PixelShader> ps;
    dev->CreateVertexShader(vsCode->GetBufferPointer(), vsCode->GetBufferSize(), nullptr, &vs);
    dev->CreatePixelShader(psCode->GetBufferPointer(), psCode->GetBufferSize(), nullptr, &ps);
    D3D11_BUFFER_DESC bd{};
    bd.ByteWidth = sizeof(SceneConstants);
    bd.Usage = D3D11_USAGE_DEFAULT;
    bd.BindFlags = D3D11_BIND_CONSTANT_BUFFER;
    ComPtr<ID3D11Buffer> cb;
    hr = dev->CreateBuffer(&bd, nullptr, &cb);
    if (FAILED(hr) || !vs || !ps) return Fail("pipeline", FAILED(hr) ? hr : E_FAIL);

    FILE* log = nullptr;
    if (!o.log.empty()) {
        if (_wfopen_s(&log, Wide(o.log).c_str(), L"wb") != 0) log = nullptr;
        if (log) std::fputs("frame,slot,t_ms,gap_ms\n", log);
    }

    ShowWindow(hwnd, SW_SHOW);
    HANDLE timer = CreateWaitableTimerExW(nullptr, nullptr, CREATE_WAITABLE_TIMER_HIGH_RESOLUTION, TIMER_ALL_ACCESS);
    if (!timer) timer = CreateWaitableTimerW(nullptr, FALSE, nullptr);   // before Windows 10 1803

    const D3D11_VIEWPORT vp{0, 0, float(o.width), float(o.height), 0, 1};
    const double start = Now();
    bench::Timeline line(start, o.fps);
    std::vector<double> gaps;
    gaps.reserve(size_t(o.fps) * 120);
    long long frames = 0;
    double lastPresent = -1;
    const char* end = "closed";
    while (!g_quit) {
        MSG msg;
        while (PeekMessageW(&msg, nullptr, 0, 0, PM_REMOVE)) {
            if (msg.message == WM_QUIT) g_quit = true;
            TranslateMessage(&msg);
            DispatchMessageW(&msg);
        }
        if (g_quit) break;
        const double now = Now();
        if (bench::Done(o, frames, now - start)) { end = o.frames > 0 && frames >= o.frames ? "frames" : "seconds"; break; }
        const double wait = line.WaitFor(now);
        if (wait > 0) {
            if (wait > 0.0015 && timer) {   // sleep most of it, then a short yield-spin for the last part
                LARGE_INTEGER due;
                due.QuadPart = -LONGLONG((wait - 0.001) * 1e7);
                SetWaitableTimer(timer, &due, 0, nullptr, nullptr, FALSE);
                MsgWaitForMultipleObjects(1, &timer, FALSE, 50, QS_ALLINPUT);
            } else {
                SwitchToThread();
            }
            continue;
        }
        const long long slot = line.Take(now);
        SceneConstants c{};
        c.res[0] = float(o.width);
        c.res[1] = float(o.height);
        c.t = float(bench::SceneTime(slot, o.fps));
        c.fps = float(o.fps);
        c.frame = UINT(slot);
        c.scene = UINT(bench::SceneIndex(slot, o.fps, o.cutSeconds));
        c.iters = UINT(bench::LoadIterations(o.load));
        c.cut = float(o.cutSeconds);
        ctx->UpdateSubresource(cb.Get(), 0, nullptr, &c, 0, 0);
        ctx->OMSetRenderTargets(1, rtv.GetAddressOf(), nullptr);
        ctx->RSSetViewports(1, &vp);
        ctx->IASetPrimitiveTopology(D3D11_PRIMITIVE_TOPOLOGY_TRIANGLELIST);
        ctx->IASetInputLayout(nullptr);
        ctx->VSSetShader(vs.Get(), nullptr, 0);
        ctx->PSSetShader(ps.Get(), nullptr, 0);
        ctx->PSSetConstantBuffers(0, 1, cb.GetAddressOf());
        ctx->Draw(3, 0);
        hr = swap->Present(0, tearing ? DXGI_PRESENT_ALLOW_TEARING : 0);
        if (FAILED(hr)) { end = "present failed"; break; }
        const double presented = Now();
        if (lastPresent >= 0) {
            const double gap = (presented - lastPresent) * 1000.0;
            gaps.push_back(gap);
            if (log) std::fprintf(log, "%lld,%lld,%.3f,%.3f\n", frames, slot, (presented - start) * 1000.0, gap);
        } else {
            char buf[200];
            std::snprintf(buf, sizeof buf, "{\"ready\":true,\"hwnd\":%llu,\"width\":%d,\"height\":%d,\"fps\":%d,\"tearing\":%s}",
                          (unsigned long long)(uintptr_t)hwnd, o.width, o.height, o.fps, tearing ? "true" : "false");
            Say(buf);
            if (log) std::fprintf(log, "%lld,%lld,%.3f,\n", frames, slot, (presented - start) * 1000.0);
        }
        lastPresent = presented;
        ++frames;
    }
    const double elapsed = Now() - start;
    if (log) std::fclose(log);
    if (timer) CloseHandle(timer);
    Say(bench::ExitJson(o, frames, line.missed, elapsed, bench::Summarize(gaps), end));
    if (IsWindow(hwnd)) DestroyWindow(hwnd);
    return 0;
}
