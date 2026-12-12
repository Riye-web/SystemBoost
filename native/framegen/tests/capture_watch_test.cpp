// When the overlay goes because the capture stopped, and when a still game leaves it alone.
// Build: g++ -std=c++20 -O2 -I../src capture_watch_test.cpp -o capture_watch_test
#include "CaptureWatch.h"
#include "Pacer.h"
#include <cmath>
#include <cstdio>
#include <vector>

using namespace sbfg;
using Do = CaptureWatch::Do;

static int failures = 0;
static void check(bool ok, const char* what) {
    std::printf("%-84s %s\n", what, ok ? "ok" : "FAILED");
    if (!ok) ++failures;
}

struct Seen { double quiet = -1, lost = -1; int probes = 0, lostTold = 0; };

// The main loop polls every millisecond; frames at 60 fps until `stop`, then none. answer: seconds until a probe
// answers, negative = never; refuse: a probe cannot be opened.
static Seen run(double stop, double end, bool broken, bool canProbe, double answer, bool refuse = false) {
    CaptureWatch w;
    Seen s;
    w.start(0);
    double nextFrame = 0, asked = -1;
    for (int i = 0; i < int(end * 1000); ++i) {
        const double t = i / 1000.0;
        if (t >= nextFrame && t < stop) { w.onFrame(t); nextFrame += 1 / 60.0; }
        if (w.asking() && answer >= 0 && asked >= 0 && t - asked >= answer) w.onProbe(t, true);
        switch (w.update(t, broken && t >= stop, canProbe)) {
        case Do::Nothing: break;
        case Do::Probe: ++s.probes; asked = t; if (refuse) w.onProbe(t, false); break;
        case Do::HideQuiet: if (s.quiet < 0) s.quiet = t - stop; break;
        case Do::HideLost: if (s.lost < 0) s.lost = t - stop; ++s.lostTold; break;
        }
    }
    return s;
}

int main() {
    Seen s = run(1e9, 20, false, true, 0.05);
    check(s.probes == 0 && s.quiet < 0 && s.lost < 0, "60 fps: never asked, never hidden");

    s = run(3, 3600, false, true, 0.05);
    check(s.quiet < 0 && s.lost < 0, "still picture for an hour, probes answer: the overlay stays, no message");
    check(s.probes > 100 && s.probes < 130, "and it is asked about twice a minute, not all the time");

    s = run(3, 3600, false, false, -1);
    check(s.quiet < 0 && s.lost < 0 && s.probes == 0, "DXGI, nothing on the monitor changes: the overlay stays, no message");

    s = run(3, 60, false, true, -1);
    check(s.quiet > 1 && s.quiet < 2 && s.lost < 0, "window capture silent, probe silent: hidden within 2 s, no message");

    s = run(3, 60, true, true, -1);
    check(s.lost > 1 && s.lost < 2 && s.lostTold == 1, "window capture broken, probe silent: hidden within 2 s, told once");

    s = run(3, 60, false, true, -1, true);
    check(s.lost >= 0.9 && s.lost < 1.2 && s.lostTold == 1, "the window cannot be captured any more: hidden, told once");

    s = run(3, 3600, true, false, -1);
    check(s.lost >= 0.9 && s.lost < 1.2 && s.lostTold == 1, "DXGI cannot open the monitor: hidden within 2 s, told once");

    {   // back by itself
        CaptureWatch w;
        w.start(0);
        double t = 0;
        while (t < 1.5) { w.update(t, true, false); t += 0.001; }
        check(w.hidden(), "hidden");
        check(w.onFrame(t) && !w.hidden(), "the first new frame brings the overlay back");
        check(!w.onFrame(t + 0.016), "the next one changes nothing");
        bool again = false;
        for (double u = t + 0.016; u < t + 2; u += 0.001) again |= w.update(u, true, false) == Do::HideLost;
        check(again, "lost again later: told again");
    }
    {   // quietly hidden first, then the capture itself reports it
        CaptureWatch w;
        w.start(0);
        bool quiet = false, lost = false;
        for (double t = 0; t < 12; t += 0.001) {
            const Do d = w.update(t, t > 4, true);
            quiet |= d == Do::HideQuiet;
            lost |= d == Do::HideLost;
        }
        check(quiet && lost, "hidden without a message, then known to be lost: told then");
    }
    {   // a slow game is not a lost one
        CaptureWatch w;
        w.start(0);
        bool any = false;
        double next = 0;
        for (double t = 0; t < 30; t += 0.001) {
            if (t >= next) { w.onFrame(t); next += 0.5; }
            any |= w.update(t, false, true) != Do::Nothing;
        }
        check(!any, "2 fps: never asked");
    }
    {   // copies between GPUs
        SlowCopies c;
        check(!c.late(0, 0.05), "one copy over 50 ms: that frame is skipped, the engine goes on");
        c.done();
        bool gave = false;
        for (double t = 0; t < 60; t += 0.5) { gave |= c.late(t, t + 0.05); c.done(); }
        check(!gave, "a slow copy twice a second for a minute: the engine goes on");
        double at = -1;
        for (double t = 100; t < 110 && at < 0; t += 0.05) if (c.late(t, t + 0.05)) at = t - 100;
        check(at > 1.5 && at < 2.5, "no copy finishes at all: given up after about 2 s");
    }
    {   // the latency label: one definition, the app's MeasureStats.EstimateAddedLatency
        PacerConfig pc;
        pc.mode = MulMode::X2;
        pc.refreshHz = 144;
        Pacer p(pc);
        for (int i = 0; i < 200; ++i) { p.onArrival(1 + i / 50.0); p.onSource(1 + i / 50.0, 0.002); }
        check(std::abs(p.addedLatencyMs(2.0 + 3.0 + 1.0, true) - (20 + 6)) < 0.01, "added latency = one source gap + analysis + generation + copy");
        check(std::abs(p.addedLatencyMs(2.0, false) - 2) < 0.01, "upscaling alone waits for no next frame: processing only");
    }
    std::printf(failures ? "%d FAILED\n" : "all ok\n", failures);
    return failures ? 1 : 0;
}
