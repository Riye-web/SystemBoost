#include "Session.h"
#include "../control/CostController.h"
#include "../engine/Engine.h"
#include "Overlay.h"
#include "Pointer.h"
#include "Protocol.h"
#include "System.h"
#include <algorithm>
#include <cmath>

#ifndef CREATE_WAITABLE_TIMER_HIGH_RESOLUTION
#define CREATE_WAITABLE_TIMER_HIGH_RESOLUTION 0x00000002
#endif

namespace sbfe2 {

std::string Commands::Apply(const std::string& line) {
    const auto sp = line.find(' ');
    const std::string k = line.substr(0, sp), v = sp == std::string::npos ? "" : line.substr(sp + 1);
    std::lock_guard<std::mutex> l(m);
    if (line == "quit") quit = true;
    else if (line == "enable") enable = 1;
    else if (line == "disable") enable = 0;
    else if (k == "mode") {
        const int n = ParseMode(v);
        if (n < 0) return "bad command: " + line;
        mult = n;
    } else if (k == "target") {   // understood, not used: the output is source x multiplier
        double d = 0;
        if (!ParseTarget(v, d)) return "bad command: " + line;
    } else if (k == "sharp") sharp = std::clamp(float(std::atof(v.c_str())), 0.f, 1.f);
    else if (!line.empty()) return "unknown command: " + line;
    return {};
}

namespace {

bool DeviceLost(HRESULT hr) {
    return hr == DXGI_ERROR_DEVICE_REMOVED || hr == DXGI_ERROR_DEVICE_RESET || hr == DXGI_ERROR_DEVICE_HUNG ||
           hr == DXGI_ERROR_DRIVER_INTERNAL_ERROR;
}

// GPU time of one batch: begin, end of analysis, end of generation. Read later, never waited for.
struct BatchTimer {
    ComPtr<ID3D11Query> dj, t[3];
    bool busy = false;
    int generated = 0;
};

struct Batch {
    std::vector<OutputEntry> entries;
    uint64_t first = 0, last = 0;      // GPU marks: first frame finished, everything finished
    double issued = 0;
    bool queued = false;               // handed to the scheduler
};

// What the user chose, kept over a lost GPU device.
struct UserState {
    UserMultiplier mult;
    float sharp = 0.5f;
    bool enabled = true;
};

// Everything that lives as long as one GPU device.
class Run {
public:
    Run(const Options& o, SessionEnv& env, UserState& user, HWND game, int gpuIndex, const std::string& why)
        : o_(o), env_(env), user_(user), game_(game), root_(GetAncestor(game, GA_ROOT) ? GetAncestor(game, GA_ROOT) : game),
          gpu_(env.shaderDir, gpuIndex), engine_(gpu_), overlay_(gpu_, o.capture == "dxgi" && !o.showInCapture),
          pointer_(gpu_.Dev()), why_(why) {
        ComPtr<ID3D11Multithread> mt;
        if (SUCCEEDED(gpu_.Ctx()->QueryInterface(IID_PPV_ARGS(&mt)))) mt->SetMultithreadProtected(TRUE);
        gpuDone_ = CreateEventW(nullptr, FALSE, FALSE, nullptr);
        timer_ = CreateWaitableTimerExW(nullptr, nullptr, CREATE_WAITABLE_TIMER_HIGH_RESOLUTION, TIMER_ALL_ACCESS);
        if (!timer_) timer_ = CreateWaitableTimerW(nullptr, FALSE, nullptr);
    }
    ~Run() {
        pointer_.End();
        overlay_.Show(false);
        cap_.reset();
        CloseHandle(gpuDone_);
        CloseHandle(timer_);
    }
    Run(const Run&) = delete;
    Run& operator=(const Run&) = delete;

    bool StartCapture(std::string& why) {
        cap_.reset();
        if (env_.hooks.capture) cap_ = env_.hooks.capture(gpu_.Dev());
        else if (o_.capture == "dxgi") cap_ = MakeDxgiCapture(gpu_.Dev(), game_, why);
        else cap_ = MakeWgcCapture(gpu_.Dev(), game_, o_.captureCursor && !o_.upscale, why);
        return cap_ != nullptr;
    }

    int Loop() {
        bool thread = false;
        const std::string cls = RaiseGpuClass(gpu_.Dev(), gpu_.Adapter().software ? "off" : o_.gpuPriority, thread);
        Layout();
        EmitReady(cls, thread);
        UserStart(Now());
        meterStart_ = activeSince_ = Now();

        while (!env_.commands->quit) {
            MSG msg;
            while (PeekMessageW(&msg, nullptr, 0, 0, PM_REMOVE)) { TranslateMessage(&msg); DispatchMessageW(&msg); }
            if (!IsWindow(game_)) break;
            const double now = Now();
            Beat(now);
            TakeCommands(now);
            if (cap_->Lost() && !Reconnect(now)) return IsWindow(game_) && !env_.commands->quit ? 5 : 0;
            if (!InFront()) { Pause(now); continue; }
            if (!active_) {
                active_ = true;
                DropHistory();            // the user came back to the game: the frames from before are gone
                activeSince_ = now;
                ResetMeter(now);
                if (o_.upscale) pointer_.Begin();
            }
            if (now - lastLayout_ > 0.25) { lastLayout_ = now; Layout(); }
            TakeFrames();
            CheckGpu();
            PresentDue();
            MaybeStats();
            Wait();
        }
        return 0;
    }

private:
    bool Generating() const { return user_.enabled && !user_.mult.Off(); }
    bool Covering() const { return user_.enabled && (Generating() || o_.upscale); }   // our window shows the picture

    static std::string Size(LONG w, LONG h) { return "[" + std::to_string(w) + "," + std::to_string(h) + "]"; }

    void EmitReady(const std::string& cls, bool thread) {
        const auto g = ListGpus();
        const int shown = AdapterOfWindow(game_, g);
        std::string display = "?";
        for (const auto& x : g) if (x.index == shown) display = x.name;
        JsonLine r("ready");
        r.Str("capture", cap_->Name()).Str("genGpu", gpu_.Adapter().name).Str("genGpuReason", why_).Str("displayGpu", display)
            .Num("refreshHz", hz_, 3).Raw("capture_px", Size(client_.right - client_.left, client_.bottom - client_.top))
            .Raw("output_px", Size(pic_.right - pic_.left, pic_.bottom - pic_.top)).Bool("crossAdapterCopy", false)
            .Str("gpuPriority", cls).Bool("gpuThreadPriority", thread).Str("engine", "sbfe2")
            .Int("multiplier", user_.mult.Value()).Str("auto", "last-chosen-or-x2").Bool("autoMultiplier", false);
        env_.emit(r.End());
        if (o_.capture == "dxgi" && !env_.hooks.capture)
            env_.emit(MessageLine("warning", "DXGI 화면 캡처를 골랐어요. 이 방식은 생성 화면을 화면 캡처에서 빼야 해서 안티치트가 문제 삼을 수 있어요."));
    }

    void Beat(double now) {
        if (env_.alive) *env_.alive = now;
        if (now - beat_ >= 1.0) { beat_ = now; env_.emit(AliveLine()); }
    }

    // The start of the run and the user's commands only.
    void UserStart(double now) { cost_.UserStart(o_.quality, now); }

    void TakeCommands(double now) {
        auto& c = *env_.commands;
        std::lock_guard<std::mutex> l(c.m);
        if (c.sharp >= 0) { user_.sharp = c.sharp; c.sharp = -1; }
        if (c.mult >= 0) { user_.mult.Set(c.mult); c.mult = -1; UserStart(now); }
        if (c.enable >= 0) {
            const bool on = c.enable == 1;
            c.enable = -1;
            if (on && !user_.enabled) UserStart(now);
            user_.enabled = on;
        }
    }

    bool InFront() const {
        if (!user_.enabled || IsIconic(root_)) return false;
        const HWND f = GetForegroundWindow();
        return o_.alwaysActive || f == root_ || f == overlay_.Hwnd();
    }

    void Pause(double now) {
        if (active_) {
            active_ = false;
            overlay_.Show(false);
            pointer_.End();
            DropHistory();
            activeSec_ += now - activeSince_;
        }
        CapturedFrame f;
        for (int i = 0; i < 16 && cap_->Next(f); ++i) cap_->Release();
        Sleep(20);
    }

    // The window is there and its capture ended: try again for a while.
    bool Reconnect(double since) {
        DropHistory();
        std::string why;
        while (IsWindow(game_) && !env_.commands->quit) {
            if (StartCapture(why)) { env_.emit(MessageLine("warning", "화면 캡처가 끊겨서 다시 연결했어요.")); return true; }
            overlay_.Show(false);
            if (Now() - since > 10) {
                env_.emit(MessageLine("error", o_.capture + "_failed: capture ended (" + why + ")"));
                return false;
            }
            Beat(Now());
            Sleep(250);
        }
        return false;
    }

    void Layout() {
        hz_ = RefreshRate(game_);
        client_ = ClientOnScreen(game_);
        RECT win = client_;
        const double cw = std::max<LONG>(1, client_.right - client_.left), ch = std::max<LONG>(1, client_.bottom - client_.top);
        pic_ = {0, 0, LONG(cw), LONG(ch)};
        if (o_.upscale) {
            MONITORINFO mi{};
            mi.cbSize = sizeof mi;
            GetMonitorInfoW(MonitorFromWindow(game_, MONITOR_DEFAULTTONEAREST), &mi);
            win = mi.rcMonitor;
            const double mw = win.right - win.left, mh = win.bottom - win.top, s = std::min(mw / cw, mh / ch);
            const LONG w = LONG(cw * s + 0.5), h = LONG(ch * s + 0.5), x = (LONG(mw) - w) / 2, y = (LONG(mh) - h) / 2;
            pic_ = {x, y, x + w, y + h};
            if (pointer_.Active() && o_.clipCursor) pointer_.Confine(client_);
        }
        if (!EqualRect(&win, &window_)) { window_ = win; overlay_.Place(win); }
    }

    // Frames on the GPU and in the queue belong to a history that ends here (focus, size, capture, off).
    void DropHistory() {
        batches_.clear();
        queue_.Clear();
        engine_.Reset();
        arrivals_.clear();
        srcGaps_.Break();
        outGaps_.Break();
        lastSource_ = 0;
    }

    void TakeFrames() {
        CapturedFrame f;
        // a few per pass: a source faster than the GPU must not keep commands and the heartbeat waiting
        for (int i = 0; i < 4 && !env_.commands->quit && cap_->Next(f); ++i) {
            ++srcFrames_;
            srcGaps_.Add(f.time);
            if (lastSource_ > 0 && f.time > lastSource_) {
                recent_.push_back(f.time - lastSource_);
                if (recent_.size() > 60) recent_.erase(recent_.begin());
            }
            lastSource_ = f.time;
            if (Covering()) Process(f);      // every frame, in arrival order
            cap_->Release();
            CheckGpu();
            PresentDue();
        }
        if (!Covering() && overlay_.Visible()) { overlay_.Show(false); DropHistory(); }
    }

    void Process(const CapturedFrame& f) {
        const UINT w = f.box.right - f.box.left, h = f.box.bottom - f.box.top;
        const int M = user_.mult.Value();
        const auto& g = engine_.Geo();
        const bool size = g.capW != w || g.capH != h;
        if (size || engine_.Multiplier() != M || cost_.Current() != built_) {
            if (size) { Layout(); DropHistory(); }
            else if (engine_.Multiplier() != M) FlushAll();   // its textures go: what is finished is shown first
            // a cost step keeps the frame and output textures: the queue goes on at its own times
            engine_.Configure(w, h, DXGI_FORMAT_B8G8R8A8_UNORM, ProfileFor(cost_.Current()), M);
            built_ = cost_.Current();
        }
        // the textures of older batches are used again now: what is left of them goes out first
        while (Outstanding() > size_t(2 * M)) {
            if (queue_.Pending() == 0) {
                for (const auto& b : batches_) if (!b.queued) { WaitFor(b.first); break; }
                CheckGpu();
            }
            if (auto e = queue_.Pop()) Present(*e);
        }

        BatchTimer* t = FreeTimer();
        auto* ctx = gpu_.Ctx();
        if (t) { ctx->Begin(t->dj.Get()); ctx->End(t->t[0].Get()); }
        struct Stage { Run* r; BatchTimer* t; uint64_t first; } st{this, t, 0};
        const double issued = Now();
        const PairResult r = engine_.OnSourceFrame(f.tex, &f.box, [](void* p, int k) {
            auto& s = *static_cast<Stage*>(p);
            if (k == 0 && s.t) s.r->gpu_.Ctx()->End(s.t->t[1].Get());
            if (k == 1) s.first = s.r->gpu_.Mark();
        }, &st);
        if (t) { ctx->End(t->t[2].Get()); ctx->End(t->dj.Get()); t->busy = true; t->generated = int(r.frames.size()); }

        Batch b;
        for (const auto& k : r.frames) b.entries.push_back({r.plan.curSeq, k.index, M, k.phase, false, k.slot});
        b.entries.push_back({r.plan.curSeq, M, M, 1.f, true, r.realSlot});
        b.last = gpu_.Mark();
        b.first = st.first ? st.first : b.last;
        b.issued = issued;
        gpu_.NotifyAt(b.first, gpuDone_);
        if (b.last != b.first) gpu_.NotifyAt(b.last, gpuDone_);
        ctx->Flush();
        arrivals_.push_back({r.plan.curSeq, f.time});
        if (arrivals_.size() > 8) arrivals_.erase(arrivals_.begin());
        queue_.OnArrival(f.time);
        batches_.push_back(std::move(b));
    }

    size_t Outstanding() const {
        size_t n = queue_.Pending();
        for (const auto& b : batches_) if (!b.queued) n += b.entries.size();
        return n;
    }
    void WaitFor(uint64_t mark) {
        const double t0 = Now();
        while (gpu_.Done() < mark) {
            WaitForSingleObject(gpuDone_, 5);
            if (Now() - t0 > 4) throw GpuError(DXGI_ERROR_DEVICE_HUNG, "GPU does not answer");
        }
    }
    void FlushAll() {
        if (!batches_.empty()) WaitFor(batches_.back().last);
        CheckGpu();
        while (auto e = queue_.Pop()) Present(*e);
    }

    // A batch enters the queue when the GPU has reported its first frame finished; that moment is `ready`.
    void CheckGpu() {
        const uint64_t done = gpu_.Done();
        for (auto& b : batches_) {
            if (b.queued || done < b.first) continue;
            const double now = Now();
            const double I = queue_.SourceInterval();
            if (I > 0 && queue_.Pending() == 0 && lastPresent_ > 0 && now > lastPresent_ + 2 * I / double(b.entries.size())) ++late_;
            queue_.Submit(b.entries, now);
            b.queued = true;
        }
        // finished batches leave; their cost is read from the GPU's own clock below, because several often
        // finish between two looks and the CPU's clock would split one batch's time among them
        while (!batches_.empty() && batches_.front().queued && done >= batches_.front().last) batches_.pop_front();
        for (auto& t : timers_) ReadTimer(*t);
    }

    void ReadTimer(BatchTimer& t) {
        if (!t.busy) return;
        auto* ctx = gpu_.Ctx();
        D3D11_QUERY_DATA_TIMESTAMP_DISJOINT dj{};
        UINT64 v[3] = {};
        if (ctx->GetData(t.dj.Get(), &dj, sizeof dj, D3D11_ASYNC_GETDATA_DONOTFLUSH) != S_OK) return;
        bool ok = !dj.Disjoint && dj.Frequency > 0;
        for (int i = 0; i < 3 && ok; ++i) ok = ctx->GetData(t.t[i].Get(), &v[i], sizeof v[i], D3D11_ASYNC_GETDATA_DONOTFLUSH) == S_OK;
        t.busy = false;
        if (!ok || t.generated == 0) return;
        const double f = 1000.0 / double(dj.Frequency);
        const double batchMs = double(v[2] - v[0]) * f;       // analysis and every generated frame of one source frame
        analyzeMs_ += 0.2 * (double(v[1] - v[0]) * f - analyzeMs_);
        genMs_ += 0.2 * (double(v[2] - v[1]) * f / t.generated - genMs_);
        gpuMs_ += 0.2 * (batchMs - gpuMs_);
        switch (cost_.OnBatch(Now(), batchMs, queue_.SourceInterval())) {
            case CostAction::StepDown: env_.emit(StepDownLine(ModeName(cost_.Current()))); break;
            case CostAction::TooSlow: env_.emit(TooSlowLine()); break;
            case CostAction::None: break;
        }
    }
    BatchTimer* FreeTimer() {
        for (auto& t : timers_) if (!t->busy) return t.get();
        if (timers_.size() >= 8) return nullptr;
        auto t = std::make_unique<BatchTimer>();
        D3D11_QUERY_DESC q{D3D11_QUERY_TIMESTAMP_DISJOINT, 0};
        Check(gpu_.Dev()->CreateQuery(&q, &t->dj), "timer");
        q.Query = D3D11_QUERY_TIMESTAMP;
        for (auto& x : t->t) Check(gpu_.Dev()->CreateQuery(&q, &x), "timer");
        timers_.push_back(std::move(t));
        return timers_.back().get();
    }

    void PresentDue() {
        while (auto e = queue_.Next(Now())) Present(*e);
    }
    void Present(const OutputEntry& e) {
        CursorPicture c;
        if (pointer_.Active()) {
            POINT p{};
            if (const auto* i = pointer_.Current(p)) {
                const float s = float(pic_.right - pic_.left) / float(std::max<LONG>(1, client_.right - client_.left));
                c = {i->srv.Get(), float(p.x - client_.left - i->hotX) * s, float(p.y - client_.top - i->hotY) * s, float(i->w) * s, float(i->h) * s};
            }
        }
        overlay_.Present(e.real ? engine_.Real(e.slot) : engine_.Out(e.slot), pic_, o_.upscale, user_.sharp, c);
        overlay_.Show(true);   // after the first frame is in it
        const double now = Now();
        lastPresent_ = now;
        ++outFrames_;
        outGaps_.Add(now);
        if (e.real) for (const auto& a : arrivals_) if (a.first == e.seq) { latSum_ += now - a.second; ++latN_; }
        if (env_.hooks.presented) env_.hooks.presented(e, now);
    }

    void Wait() {
        const double now = Now();
        double until = now + (cap_->Arrived() ? 0.010 : 0.001);
        if (const double d = queue_.NextDue(); d >= 0) until = std::min(until, d);
        if (until - now > 0.0004) {
            LARGE_INTEGER due;
            due.QuadPart = -LONGLONG((until - now - 0.0002) * 1e7);   // relative, 100 ns
            SetWaitableTimer(timer_, &due, 0, nullptr, nullptr, FALSE);
            const HANDLE h[3] = {timer_, gpuDone_, cap_->Arrived()};
            if (WaitForMultipleObjects(h[2] ? 3 : 2, h, FALSE, 50) != WAIT_OBJECT_0) return;   // news first
        }
        const double d = queue_.NextDue();
        if (d >= 0 && d - Now() < 0.0005) while (Now() < d) YieldProcessor();
    }

    void ResetMeter(double now) {
        meterStart_ = now;
        srcAt_ = srcFrames_;
        outAt_ = outFrames_;
        srcGaps_.Clear();
        outGaps_.Clear();
        latSum_ = 0;
        latN_ = 0;
        overlay_.TakeTiming();
    }
    void MaybeStats() {
        const double now = Now(), sec = now - meterStart_;
        if (sec * 1000 < o_.statsMs) return;
        const bool on = Generating();
        StatsData d;
        d.srcFps = double(srcFrames_ - srcAt_) / sec;
        d.outFps = double(outFrames_ - outAt_) / sec;
        d.refreshHz = hz_;
        if (latN_ > 0) latency_ = latSum_ / latN_ * 1000;
        d.latencyMs = on ? latency_ : 0;
        d.genMs = on ? genMs_ : 0;
        d.analyzeMs = on ? analyzeMs_ : 0;
        d.gpuMs = on ? gpuMs_ : 0;
        d.mode = user_.mult.Value();
        d.multiplier = user_.mult.Value();
        d.srcFrames = srcFrames_;
        d.outFrames = outFrames_;
        d.late = late_;
        UINT n = 0;
        if (overlay_.ShownCount(n)) d.shownFrames = n;
        d.clockSec = now;
        d.measuredSec = sec;
        d.activeSec = activeSec_ + now - activeSince_;
        d.intervalMs = queue_.SourceInterval() * 1000 / user_.mult.Value();
        std::vector<double> v = recent_;
        std::sort(v.begin(), v.end());
        const auto pct = [&](double p) { return v.empty() ? 0.0 : v[std::min(v.size() - 1, size_t(p * double(v.size())))] * 1000; };
        d.p10 = pct(.1); d.p50 = pct(.5); d.p90 = pct(.9);
        const auto t = overlay_.TakeTiming();
        d.presents = t.count;
        d.presentMs = t.count ? t.sumMs / t.count : 0;
        d.maxPresentMs = t.maxMs;
        d.state = on ? "shown" : o_.upscale ? "upscale" : "off";
        d.quality = ModeName(cost_.Current());
        d.tooSlow = cost_.TooSlow();
        if (o_.frameTimes) { d.src = &srcGaps_.ms; d.out = &outGaps_.ms; d.srcCut = srcGaps_.cut; d.outCut = outGaps_.cut; }
        env_.emit(StatsLine(d));
        ResetMeter(now);
    }

    const Options& o_;
    SessionEnv& env_;
    UserState& user_;
    HWND game_, root_;
    Gpu gpu_;
    Engine engine_;
    Overlay overlay_;
    Pointer pointer_;
    std::string why_;
    Mode built_ = Mode::LowLatency;
    std::unique_ptr<ICapture> cap_;
    HANDLE gpuDone_ = nullptr, timer_ = nullptr;
    OutputScheduler queue_;
    CostController cost_;
    std::deque<Batch> batches_;
    std::vector<std::unique_ptr<BatchTimer>> timers_;
    std::vector<std::pair<uint64_t, double>> arrivals_;
    bool active_ = false;
    double hz_ = 60;
    RECT client_{}, window_{}, pic_{};
    double beat_ = 0, lastLayout_ = 0, lastSource_ = 0, lastPresent_ = 0;
    // meters
    uint64_t srcFrames_ = 0, outFrames_ = 0, srcAt_ = 0, outAt_ = 0, late_ = 0;
    double meterStart_ = 0, activeSince_ = 0, activeSec_ = 0, gpuMs_ = 0, genMs_ = 0, analyzeMs_ = 0, latSum_ = 0, latency_ = 0;
    int latN_ = 0;
    std::vector<double> recent_;
    GapList srcGaps_, outGaps_;
};

}  // namespace

int RunSession(const Options& o, SessionEnv& env) {
    const HWND game = reinterpret_cast<HWND>(static_cast<uintptr_t>(o.hwnd));
    if (!IsWindow(game)) { env.emit(MessageLine("error", "game window not found")); return 2; }
    if (o.upscale) InstallPointerSafety();
    UserState user;
    user.mult.Set(o.mult);
    user.sharp = o.sharpness;
    double lastLoss = -1e9;
    for (;;) {
        std::string why = "software (tests)";
        int gpu = -1;
        if (o.genGpu == "warp") gpu = Gpu::SoftwareAdapter();
        else {
            const auto gpus = ListGpus();
            gpu = PickGpu(o.genGpu, game, gpus, why);
            const int display = AdapterOfWindow(game, gpus);
            if (o.capture == "dxgi" && gpu != display) {   // duplication works on the monitor's own GPU only
                gpu = display;
                why = "display GPU (screen duplication)";
                env.emit(MessageLine("warning", "DXGI 캡처는 모니터가 연결된 그래픽카드에서만 돼서 그 그래픽카드로 만들어요."));
            }
        }
        std::unique_ptr<Run> run;
        try {
            run = std::make_unique<Run>(o, env, user, game, gpu, why);
            std::string failed;
            if (!run->StartCapture(failed)) {
                env.emit(MessageLine("error", o.capture + "_failed: capture could not start (" + failed + ")"));
                return 5;
            }
            const int rc = run->Loop();
            run.reset();               // window, pointer and capture are gone before the last line
            env.emit(ExitLine());
            return rc;
        } catch (const GpuError& e) {
            if (!DeviceLost(e.hr) || Now() - lastLoss < 30 || !IsWindow(game) || env.commands->quit) throw;
            // The driver was reset or updated: everything on the GPU is gone, what the user chose is not.
            lastLoss = Now();
            run.reset();
            env.emit(MessageLine("warning", "그래픽 드라이버가 다시 시작돼서 프레임 생성도 다시 준비했어요."));
            Sleep(500);
        }
    }
}

}  // namespace sbfe2
