// SB live engine - adapters, windows, display rate, scheduling class.
#pragma once
#include "../gpu/GpuKit.h"
#include <string>
#include <vector>

namespace sbfe2 {

std::string Utf8(const wchar_t* w);
std::wstring Wide(const std::string& s);

struct GpuInfo {
    int index = 0;
    std::string name;
    uint64_t dedicatedMB = 0;
    bool integrated = false, hasOutputs = false;
};
std::vector<GpuInfo> ListGpus();    // hardware adapters
std::string GpusLine(const std::vector<GpuInfo>& g);
std::string WindowsLine();          // visible windows a user could pick; titles and sizes only
int AdapterOfWindow(HWND h, const std::vector<GpuInfo>& g);
// --gen-gpu: adapter index, and why
int PickGpu(const std::string& wish, HWND game, const std::vector<GpuInfo>& g, std::string& why);
double RefreshRate(HWND h);         // of the monitor the window is on: reported to the app, used for nothing else

// GPU scheduling class of this process only: "auto" (high, else above normal), "off", "0".."5".
std::string RaiseGpuClass(ID3D11Device* dev, const std::string& wish, bool& thread);

}  // namespace sbfe2
