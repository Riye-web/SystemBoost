// 실제 게임 측정: the conditions a session ran under, so two sessions can be compared fairly. The resolution is read
// from the game window's size; the preset (the game's own graphics setting) is what the owner chose on the page,
// never guessed. The hardware is read on this PC (Services/Measure/Win/HardwareReader.cs) and parsed here.
// Pure: no Avalonia, no Windows calls.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;

namespace SystemBoost.App.Services.Measure;

public static class MeasurePreset
{
    public const string Unset = "", Low = "low", Mid = "mid", High = "high";
    public static readonly string[] All = { Unset, Low, Mid, High };

    public static string Korean(string? preset) => preset switch
    {
        Low => "저사양",
        Mid => "중사양",
        High => "고사양",
        _ => "고르지 않음",
    };

    public static string Normalize(string? preset) => preset is Low or Mid or High ? preset : Unset;
}

public static class MeasureConditions
{
    /// The window title the test scene uses (tools/bench-scene/src/BenchScene.h TitleUtf8).
    public const string BenchTitlePrefix = "SystemBoost 테스트 장면";
    public const string SceneGame = "game", SceneBench = "bench";

    public static string SceneOf(string? windowTitle) =>
        windowTitle != null && windowTitle.StartsWith(BenchTitlePrefix, StringComparison.Ordinal) ? SceneBench : SceneGame;

    public static string SceneKorean(string? scene) => scene == SceneBench ? "SystemBoost 테스트 장면" : "게임";

    /// "1920×1080 (FHD)". Sizes off the usual ones by a few pixels (a window's edge) keep their own numbers.
    public static string Resolution(int width, int height)
    {
        if (width <= 0 || height <= 0) return "알 수 없음";
        string name = (width, height) switch
        {
            (1280, 720) => "HD",
            (1920, 1080) => "FHD",
            (2560, 1080) => "UW-FHD",
            (2560, 1440) => "QHD",
            (3440, 1440) => "UW-QHD",
            (3840, 2160) => "4K UHD",
            _ => "",
        };
        return name.Length > 0 ? $"{width}×{height} ({name})" : $"{width}×{height}";
    }

    /// The resolution class used to group sessions: 1080p, 1440p, 2160p by height, or "기타".
    public static string ResolutionClass(int height) => height switch
    {
        >= 1000 and <= 1100 => "1080p",
        >= 1380 and <= 1500 => "1440p",
        >= 2100 and <= 2200 => "2160p",
        _ => "기타",
    };
}

/// One graphics adapter: Driver is the version Windows reports (32.0.15.6094); DriverDisplay the vendor's own way
/// of writing it where known (NVIDIA 560.94), else the same.
public sealed record HardwareGpu(string Name, string Vendor, long VramMB, string Driver, string DriverDisplay);

/// The PC a session ran on. Empty strings and 0 mean "could not be read".
public sealed record MeasureHardware(
    string Cpu, int Cores, int Threads, long RamMB, IReadOnlyList<HardwareGpu> Gpus,
    string Os, int OsBuild, int DisplayWidth, int DisplayHeight, double RefreshHz)
{
    /// CPU temperature: Windows has no documented way to read it without a kernel driver; SystemBoost does not load one.
    public const string CpuTemperature = "측정 안 함 (드라이버 없이 읽는 공식 방법이 없어요)";

    public static readonly MeasureHardware Unknown = new("", 0, 0, 0, Array.Empty<HardwareGpu>(), "", 0, 0, 0, 0);

    public IEnumerable<(string Label, string Value)> Lines()
    {
        var inv = CultureInfo.InvariantCulture;
        yield return ("CPU", Cpu.Length > 0 ? Cpu + (Cores > 0 ? $" ({Cores}코어 {Threads}스레드)" : "") : "알 수 없음");
        yield return ("메모리", RamMB > 0 ? (RamMB / 1024.0).ToString("0.#", inv) + " GB" : "알 수 없음");
        if (Gpus.Count == 0) yield return ("GPU", "알 수 없음");
        foreach (var g in Gpus)
            yield return ("GPU", $"{g.Name}" + (g.VramMB > 0 ? $" · VRAM {(g.VramMB / 1024.0).ToString("0.#", inv)} GB" : "") +
                                 (g.DriverDisplay.Length > 0 ? $" · 드라이버 {g.DriverDisplay}" : ""));
        yield return ("운영체제", Os.Length > 0 ? Os + (OsBuild > 0 ? $" (빌드 {OsBuild})" : "") : "알 수 없음");
        yield return ("모니터", DisplayWidth > 0 ? $"{DisplayWidth}×{DisplayHeight}" + (RefreshHz > 0 ? $" · {Math.Round(RefreshHz).ToString("0", inv)}Hz" : "") : "알 수 없음");
        yield return ("CPU 온도", CpuTemperature);
    }
}

public static class HardwareParse
{
    public static string Vendor(uint vendorId) => vendorId switch
    {
        0x10DE => "NVIDIA",
        0x1002 or 0x1022 => "AMD",
        0x8086 => "Intel",
        0x1414 => "Microsoft",
        0x5143 => "Qualcomm",
        _ => vendorId == 0 ? "" : "0x" + vendorId.ToString("X4", CultureInfo.InvariantCulture),
    };

    /// The user-mode driver version from IDXGIAdapter::CheckInterfaceSupport: four 16-bit parts, high to low.
    public static string UmdVersion(long umd)
    {
        if (umd == 0) return "";
        ulong u = unchecked((ulong)umd);
        return $"{(u >> 48) & 0xFFFF}.{(u >> 32) & 0xFFFF}.{(u >> 16) & 0xFFFF}.{u & 0xFFFF}";
    }

    /// NVIDIA writes 32.0.15.6094 as 560.94: the last digit of the third part and the fourth part (5 digits), split
    /// before the last two. Other vendors keep the Windows version. Empty in, empty out.
    public static string DriverDisplay(string vendor, string windowsVersion)
    {
        if (string.IsNullOrEmpty(windowsVersion)) return "";
        if (vendor != "NVIDIA") return windowsVersion;
        var p = windowsVersion.Split('.');
        if (p.Length != 4 || !int.TryParse(p[2], NumberStyles.None, CultureInfo.InvariantCulture, out var third) ||
            !int.TryParse(p[3], NumberStyles.None, CultureInfo.InvariantCulture, out var fourth) || fourth > 9999)
            return windowsVersion;
        int n = (third % 10) * 10000 + fourth;
        return $"{n / 100}.{(n % 100).ToString("00", CultureInfo.InvariantCulture)}";
    }

    /// Windows 11 starts at build 22000; both report major version 10.
    public static string WindowsName(int major, int build) =>
        major < 10 ? $"Windows (버전 {major})" : build >= 22000 ? "Windows 11" : "Windows 10";

    /// "Intel(R) Core(TM) i7-12700K CPU @ 3.60GHz   " -> one-spaced, trimmed.
    public static string CleanCpuName(string? raw) => raw == null ? "" : Regex.Replace(raw, @"\s+", " ").Trim();

    /// Software adapters (the Basic Render Driver) are not hardware to list.
    public static bool IsSoftwareAdapter(string name, uint vendorId) =>
        vendorId == 0x1414 && name.Contains("Basic Render", StringComparison.OrdinalIgnoreCase);

    public static IReadOnlyList<HardwareGpu> Distinct(IEnumerable<HardwareGpu> gpus) =>
        gpus.GroupBy(g => (g.Name, g.Driver)).Select(g => g.First()).ToList();
}
