// SB live engine - one run: capture -> engine -> scheduler -> output window.
#pragma once
#include "../pacing/OutputScheduler.h"
#include "Capture.h"
#include "Options.h"
#include <atomic>
#include <functional>
#include <mutex>
#include <string>

namespace sbfe2 {

// Commands that arrived on stdin; applied by the session thread.
struct Commands {
    std::mutex m;
    int mult = -1;            // -1 none, else as Options::mult
    float sharp = -1;
    int enable = -1;          // 0 / 1
    std::atomic<bool> quit{false};
    std::string Apply(const std::string& line);   // "" when understood, else the warning text
};

// What the tests replace or watch. Empty in the shipped program.
struct SessionHooks {
    std::function<std::unique_ptr<ICapture>(ID3D11Device*)> capture;
    std::function<void(const OutputEntry&, double now)> presented;
};

struct SessionEnv {
    Commands* commands = nullptr;
    std::atomic<double>* alive = nullptr;                  // main loop's last pass
    std::function<void(const std::string&)> emit;          // one stdout line
    std::wstring shaderDir;
    SessionHooks hooks;
};

// Exit code: 0 ended normally, 2 no window, 5 capture could not start. Throws GpuError when the GPU failed for good.
int RunSession(const Options& o, SessionEnv& env);

}  // namespace sbfe2
