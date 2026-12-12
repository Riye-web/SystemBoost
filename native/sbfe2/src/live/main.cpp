// SB Frame Engine 2.0 - live program. A process of its own beside the game: input is the
// operating system's window capture, output is a click-through window over the game. It never
// opens, injects into or reads the memory of the game.
//
// stdin : mode auto|off|x2..x8, target N, sharp 0..1, enable, disable, quit
// stdout: one JSON object per line (Protocol.h): ready, stats, alive, fit, warning, error, exit
// Ends when stdin closes, on "quit", or when --parent-pid ends. Exit codes: 0 done, 1 arguments,
// 2 no window, 3 GPU, 4 other, 5 capture, 6 asked to quit and stuck, 7 main loop stuck.
#include "Bench.h"
#include "Pointer.h"
#include "Protocol.h"
#include "Session.h"
#include "System.h"
#include <cstdio>
#include <iostream>
#include <thread>

using namespace sbfe2;

namespace {

std::mutex g_out;
Commands g_commands;
std::atomic<double> g_alive{0}, g_quitAt{0};
constexpr double kStuckSec = 15, kQuitSec = 3;

void Emit(const std::string& line) {
    std::lock_guard<std::mutex> l(g_out);
    std::fwrite(line.data(), 1, line.size(), stdout);
    std::fputc('\n', stdout);
    std::fflush(stdout);
}

void Quit() {
    double none = 0;
    g_quitAt.compare_exchange_strong(none, Now());
    g_commands.quit = true;
}

void ReadStdin() {
    std::string line;
    while (std::getline(std::cin, line)) {
        if (!line.empty() && line.back() == '\r') line.pop_back();
        if (line == "quit") break;
        if (const auto w = g_commands.Apply(line); !w.empty()) Emit(MessageLine("warning", w));
    }
    Quit();
}

// The last resort when the main loop cannot end by itself: the output window must not stay over the game.
void Watch() {
    double prev = Now();
    for (;;) {
        Sleep(500);
        const double now = Now();
        const bool slept = now - prev > 3;   // the PC slept: the main loop did too
        prev = now;
        if (slept) { if (g_alive > 0) g_alive = now; continue; }
        UINT code = 0;
        if (g_quitAt > 0 && now - g_quitAt > kQuitSec) code = 6;
        else if (g_alive > 0 && now - g_alive > kStuckSec) code = 7;
        if (code) { RestorePointer(); TerminateProcess(GetCurrentProcess(), code); }
    }
}

int Run(int argc, wchar_t** argv) {
    std::vector<std::string> args;
    for (int i = 1; i < argc; ++i) args.push_back(Utf8(argv[i]));
    Options o;
    const std::string bad = ParseOptions(args, o);
    if (o.BenchMode()) {
        if (!bad.empty()) { Emit(JsonLine("error").Str("message", bad).End()); return 1; }
        return RunBench(o, Emit);
    }
    if (!bad.empty()) { Emit(MessageLine("error", bad)); return 1; }
    SetProcessDpiAwarenessContext(DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2);
    if (o.listWindows) { Emit(WindowsLine()); return 0; }
    if (o.listGpus) { Emit(GpusLine(ListGpus())); return 0; }
    if (o.parentPid) {
        if (const HANDLE p = OpenProcess(SYNCHRONIZE, FALSE, o.parentPid))
            std::thread([p] { WaitForSingleObject(p, INFINITE); CloseHandle(p); Quit(); }).detach();
    }
    std::thread(Watch).detach();
    std::thread(ReadStdin).detach();
    SetPriorityClass(GetCurrentProcess(), ABOVE_NORMAL_PRIORITY_CLASS);
    SessionEnv env;
    env.commands = &g_commands;
    env.alive = &g_alive;
    env.emit = Emit;
    env.shaderDir = ShaderFolder(o);
    return RunSession(o, env);
}

}  // namespace

int wmain(int argc, wchar_t** argv) {
    (void)CoInitializeEx(nullptr, COINIT_MULTITHREADED);
    int rc = 4;
    try {
        rc = Run(argc, argv);
    } catch (const GpuError& e) {
        char hr[32];
        std::snprintf(hr, sizeof hr, " (hr=0x%08lX)", static_cast<unsigned long>(e.hr));
        Emit(MessageLine("error", e.what() + std::string(hr)));
        rc = 3;
    } catch (const std::exception& e) {
        Emit(MessageLine("error", e.what()));
    } catch (...) {
        Emit(MessageLine("error", "unexpected error"));
    }
    RestorePointer();
    std::fflush(stdout);
    ExitProcess(UINT(rc));   // the stdin thread may sit in a read
}
