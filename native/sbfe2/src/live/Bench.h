// GPU time of the engine's own passes for the app's PC check: no window, no capture.
#pragma once
#include "Options.h"
#include <functional>
#include <string>

namespace sbfe2 {
std::wstring ShaderFolder(const Options& o);
int RunBench(const Options& o, const std::function<void(const std::string&)>& emit);
}  // namespace sbfe2
