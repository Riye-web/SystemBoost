// 테스트 장면: starts and closes the SystemBoost test scene (tools/bench-scene, sb_bench_scene.exe next to the app in
// tools\) for the 실제 게임 측정 page. Only the process started here is closed; nothing is looked up by name.
using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;

namespace SystemBoost.App.Services.Measure;

public sealed class BenchSceneLauncher : IDisposable
{
    public static readonly int[] FpsChoices = { 30, 45, 60, 72, 90 };
    public static readonly (string Value, string Label)[] Resolutions =
        { ("1920x1080", "1920×1080"), ("2560x1440", "2560×1440"), ("3840x2160", "3840×2160") };

    public static string ExePath => Path.Combine(AppContext.BaseDirectory, "tools", "sb_bench_scene.exe");

    public int Fps { get; set; } = 60;
    public string Resolution { get; set; } = "1920x1080";
    public string Mode { get; set; } = "windowed";   // or "borderless"
    public string Load { get; set; } = "medium";     // light, medium, heavy

    private Process? _p;
    public bool Running { get { try { return _p is { HasExited: false }; } catch (InvalidOperationException) { return false; } } }

    /// What happened, in words for the page.
    public string Start()
    {
        if (!OperatingSystem.IsWindows()) return "테스트 장면은 Windows에서만 돼요";
        if (Running) return "테스트 장면이 이미 켜져 있어요";
        if (!File.Exists(ExePath)) return $"테스트 장면 파일이 없어요: {ExePath}";
        var psi = new ProcessStartInfo(ExePath) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(ExePath)! };
        foreach (var a in new[] { "--fps", Fps.ToString(CultureInfo.InvariantCulture), "--res", Resolution, "--mode", Mode, "--load", Load })
            psi.ArgumentList.Add(a);
        try
        {
            _p?.Dispose();
            _p = Process.Start(psi);
            return _p == null ? "테스트 장면을 켜지 못했어요"
                : $"테스트 장면을 켰어요 ({Resolution.Replace('x', '×')}, {Fps}fps). 끝내려면 그 창에서 Esc를 누르거나 '테스트 장면 닫기'를 누르세요";
        }
        catch (Exception e) { return "테스트 장면을 켜지 못했어요: " + e.Message; }
    }

    public string Close()
    {
        if (!Running) return "켜진 테스트 장면이 없어요";
        try
        {
            _p!.CloseMainWindow();
            if (!_p.WaitForExit(3000)) _p.Kill();   // the process started above, nothing else
            return "테스트 장면을 닫았어요";
        }
        catch (Exception e) { return "테스트 장면을 닫지 못했어요: " + e.Message; }
    }

    public void Dispose()
    {
        _p?.Dispose();
        _p = null;
    }
}
