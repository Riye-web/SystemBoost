#include "Bench.h"
#include "../engine/Engine.h"
#include "Capture.h"
#include "Protocol.h"
#include "System.h"
#include <algorithm>
#include <cmath>
#include <deque>
#include <thread>

namespace sbfe2 {

std::wstring ShaderFolder(const Options& o) {
    if (!o.shaderDir.empty()) return Wide(o.shaderDir);
    wchar_t p[MAX_PATH];
    GetModuleFileNameW(nullptr, p, MAX_PATH);
    const std::wstring d = p;
    return d.substr(0, d.find_last_of(L"\\/")) + L"\\shaders";
}

namespace {

// A picture with detail at several scales, a little larger than the frame.
ComPtr<ID3D11Texture2D> Picture(Gpu& gpu, UINT w, UINT h) {
    std::vector<uint32_t> px(size_t(w) * h);
    for (UINT y = 0; y < h; ++y)
        for (UINT x = 0; x < w; ++x) {
            const double v = 110 + 50 * std::sin(x * 0.031) * std::cos(y * 0.023) + 30 * std::sin((x + 2 * y) * 0.21) +
                             (((x / 9) ^ (y / 7)) & 1) * 30;
            const uint32_t c = uint32_t(std::clamp(v, 0.0, 255.0));
            px[size_t(y) * w + x] = 0xFF000000u | (c << 16) | ((c * 3 / 4) << 8) | (255 - c);
        }
    const D3D11_TEXTURE2D_DESC d{w, h, 1, 1, DXGI_FORMAT_B8G8R8A8_UNORM, {1, 0}, D3D11_USAGE_IMMUTABLE, D3D11_BIND_SHADER_RESOURCE, 0, 0};
    const D3D11_SUBRESOURCE_DATA s{px.data(), w * 4, 0};
    ComPtr<ID3D11Texture2D> t;
    Check(gpu.Dev()->CreateTexture2D(&d, &s, &t), "bench picture");
    return t;
}

double Median(std::vector<double> v) {
    if (v.empty()) return 0;
    std::sort(v.begin(), v.end());
    return v[v.size() / 2];
}

}  // namespace

int RunBench(const Options& o, const std::function<void(const std::string&)>& emit) {
    const auto fail = [&](const std::string& m, int rc) { emit(JsonLine("error").Str("message", m).End()); return rc; };
    const double t0 = Now(), limit = o.bench ? 15.0 : o.benchLoadSec + 12.0;
    if (o.parentPid)
        if (const HANDLE p = OpenProcess(SYNCHRONIZE, FALSE, o.parentPid))
            std::thread([p] { WaitForSingleObject(p, INFINITE); TerminateProcess(GetCurrentProcess(), 9); }).detach();
    std::thread([&emit, limit] {
        Sleep(DWORD(limit * 1000));
        emit(JsonLine("error").Str("message", "time limit").End());
        TerminateProcess(GetCurrentProcess(), 8);
    }).detach();
    try {
        const auto gpus = ListGpus();
        std::string why;
        Gpu gpu(ShaderFolder(o), o.genGpu == "warp" ? Gpu::SoftwareAdapter() : PickGpu(o.genGpu, GetDesktopWindow(), gpus, why));
        const std::string name = gpu.Adapter().name;
        const UINT w = o.benchW, h = o.benchH;
        const auto pic = Picture(gpu, w + 64, h + 32);
        const auto push = [&](Engine& e, int n) {   // 6 px across and 2 px down per frame, back and forth
            const int s = n % 16;
            const UINT k = UINT(s < 8 ? s : 16 - s);
            const D3D11_BOX b{6 * k, 2 * k, 0, 6 * k + w, 2 * k + h, 1};
            e.OnSourceFrame(pic.Get(), &b);
        };
        if (o.bench) {
            const Mode modes[] = {Mode::Light, Mode::Performance, Mode::Balanced, Mode::Quality};
            for (int q = 0; q < 4; ++q) {
                Engine e2(gpu), e4(gpu);
                e2.Configure(w, h, DXGI_FORMAT_B8G8R8A8_UNORM, ProfileFor(modes[q]), 2);
                e4.Configure(w, h, DXGI_FORMAT_B8G8R8A8_UNORM, ProfileFor(modes[q]), 4);
                const double budget = std::clamp((12.0 - (Now() - t0)) / (4 - q), 0.0, 2.2), s0 = Now();
                std::vector<double> a, b;
                int per = 1, n = 0;
                for (int round = 0; round < 2 || (Now() - s0 < budget && round < 40); ++round) {
                    double ms[2];   // x2 and x4: they differ by two generated frames
                    for (int k = 0; k < 2; ++k) {
                        const int t = gpu.TimerBegin();
                        for (int i = 0; i < per; ++i) push(k ? e4 : e2, n++);
                        gpu.TimerEnd(t);
                        ms[k] = gpu.TimerResolveMs(t) / per;
                    }
                    if (round > 0 && ms[0] > 0 && ms[1] > 0) { a.push_back(ms[0]); b.push_back(ms[1]); }
                    if (round < 4) per = std::clamp(int(25.0 / std::max(0.05, ms[1])), 1, 40);   // clocks go up meanwhile
                }
                const double m2 = Median(a), gen = std::max(0.0, (Median(b) - m2) / 2);
                emit(BenchLine(ModeName(modes[q]), w, h, std::max(0.0, m2 - gen), gen, name));
            }
        } else {
            Engine e(gpu);
            e.Configure(w, h, DXGI_FORMAT_B8G8R8A8_UNORM, ProfileFor(Mode::Balanced), 4);
            std::deque<uint64_t> marks;
            uint64_t frames = 0;
            double s0 = Now();
            for (int n = 0, sec = 0; sec < o.benchLoadSec;) {
                for (int i = 0; i < 4; ++i) push(e, n++);
                marks.push_back(gpu.Mark());
                gpu.Ctx()->Flush();
                while (marks.size() >= 3) {
                    if (gpu.Done() >= marks.front()) { marks.pop_front(); frames += 12; }
                    else Sleep(0);
                }
                if (const double d = Now() - s0; d >= 1) {
                    emit(BenchLoadLine(++sec, double(frames) / d, name));
                    frames = 0;
                    s0 = Now();
                }
            }
        }
        emit(JsonLine("bench_done").End());
        return 0;
    } catch (const GpuError& e) { return fail(e.what(), 3);
    } catch (const std::exception& e) { return fail(e.what(), 4); }
}

}  // namespace sbfe2
