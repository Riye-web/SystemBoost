// FrameTimes checks: gaps between timestamps, batches split evenly, breaks start a new chain, the JSON part.
//   g++ -std=c++20 -O2 -Wall -Wextra -Isrc tests/frametimes_test.cpp -o frametimes_test
#include "FrameTimes.h"
#include <cmath>
#include <cstdio>
#include <string>

using sbfg::FrameTimes;

static int g_failed = 0;

static void Expect(const char* what, double got, double want, double tol = 1e-9) {
    const bool ok = std::abs(got - want) <= tol;
    std::printf("%-48s %10.3f want %10.3f %s\n", what, got, want, ok ? "ok" : "FAIL");
    g_failed += !ok;
}

static void ExpectText(const char* what, const std::string& got, const std::string& want) {
    const bool ok = got == want;
    std::printf("%-48s %s\n", what, ok ? "ok" : ("FAIL: " + got).c_str());
    g_failed += !ok;
}

int main() {
    {
        FrameTimes ft;
        ft.onSource(10.000, 1);       // first frame: no gap yet
        ft.onSource(10.010, 1);       // 10 ms
        ft.onSource(10.030, 2);       // two frames in 20 ms: 10 ms each
        Expect("source gaps counted", double(ft.source().ms.size()), 3);
        Expect("first gap 10 ms", ft.source().ms[0], 10.0, 1e-6);
        Expect("batch split evenly", ft.source().ms[2], 10.0, 1e-6);
    }
    {
        FrameTimes ft;
        ft.onOutput(1.0);
        ft.onOutput(1.004);
        ft.breakOutput();             // nothing of ours on screen for a while
        ft.onOutput(5.0);             // no 3996 ms gap
        ft.onOutput(5.005);
        Expect("output break leaves no long gap", double(ft.output().ms.size()), 2);
        Expect("second output gap 5 ms", ft.output().ms[1], 5.0, 1e-6);
    }
    {
        FrameTimes ft;
        ft.onSource(1.0, 1);
        ft.onSource(1.016, 1);
        ft.pause();                   // game behind another window
        Expect("pause clears", double(ft.source().ms.size()), 0);
        ft.onSource(9.0, 1);
        ft.onSource(9.020, 1);
        Expect("after pause only new gaps", double(ft.source().ms.size()), 1);
        Expect("after pause gap 20 ms", ft.source().ms[0], 20.0, 1e-6);
    }
    {
        FrameTimes ft;
        ft.onSource(2.0, 1);
        ft.onSource(1.5, 1);          // a timestamp going back is not a gap
        Expect("time going back ignored", double(ft.source().ms.size()), 0);
    }
    {
        FrameTimes ft;
        double t = 0;
        ft.onSource(t, 1);
        for (size_t i = 0; i < FrameTimes::kMaxPerLine + 5; ++i) ft.onSource(t += 0.001, 1);
        Expect("line cut at the limit", double(ft.source().ms.size()), double(FrameTimes::kMaxPerLine));
        Expect("cut gaps counted", double(ft.source().dropped), 5);
    }
    {
        FrameTimes ft;
        ft.onSource(1.0, 1);
        ft.onSource(1.0125, 1);
        ft.onOutput(1.0);
        ft.onOutput(1.00625);
        ExpectText("json part", ft.takeJson(), ",\"srcMs\":[12.500],\"outMs\":[6.250],\"srcCut\":0,\"outCut\":0");
        ExpectText("json part after take is empty", ft.takeJson(), ",\"srcMs\":[],\"outMs\":[],\"srcCut\":0,\"outCut\":0");
        ft.onSource(1.0250, 1);       // the chain goes on across lines
        Expect("chain continues across lines", ft.source().ms.size() == 1 ? ft.source().ms[0] : -1, 12.5, 1e-6);
    }
    std::printf(g_failed ? "%d FAILED\n" : "all ok\n", g_failed);
    return g_failed ? 1 : 0;
}
