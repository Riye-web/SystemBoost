// Start guard at run time (rules: Pure/StartGuardRules.cs). AtStart runs in Program.Main before the window is built,
// so it still works when the new version fails while starting its UI: after StartGuardRules.CrashStarts starts in a
// row within StartGuardRules.Window that never reached the main window, it asks (a plain Windows message box) whether
// to go back to the version that ran before, and does so (Updater.RollbackAsync: the kept package, else GitHub).
// "No" is remembered for this version. Reached is called when the main window opens.
// Versions before 0.9.0 left no starts.json; the first start after one of them takes the version to go back to from
// what they did leave, the agreement record (StartGuardRules.BeforeRecords).
//
// SB_SIMULATE_START_CRASH=1 (environment variable, for testing a release): the app exits with code 3 right after
// AtStart, as a version that cannot start would.
using System;
using System.IO;
using System.Runtime.InteropServices;

namespace SystemBoost.App.Services.Update;

public static class StartGuard
{
    private const string File_ = "starts.json";
    private static UpdateFiles Files => new(Path.Combine(Platform.DataDir, "update"));

    public static string? PreviousVersion
    {
        get { try { return Files.Load<StartGuardState>(File_)?.Previous; } catch (Exception) { return null; } }
    }

    public static void AtStart()
    {
        try
        {
            if (!Updater.Supported) return;
            var version = Updater.CurrentVersion;
            var files = Files;
            var now = DateTime.UtcNow;
            StartGuardState s;
            using (Lock())   // two copies started at once must not lose each other's record
            {
                s = StartGuardRules.OnStart(files.Load<StartGuardState>(File_) ?? StartGuardState.Fresh, version, now);
                if (s.Previous == null) s = s with { Previous = StartGuardRules.BeforeRecords(TermsRules.ReadRecord(ReadEula())?.AppVersion, version) };
                files.Save(File_, s);
            }
            if (!StartGuardRules.ShouldOffer(s, version, now)) return;
            var target = Updater.KeptVersion is { } kept && AppVersionOrder.Compare(kept, version) < 0 ? kept : StartGuardRules.RollbackTarget(s, version)!;
            files.Log("crash-loop", $"{version}: {StartGuardRules.CrashStarts}번 연속으로 시작하지 못했어요. {target}(으)로 되돌리기를 물어요");
            var text = $"SystemBoost {version}이(가) 업데이트 뒤 {StartGuardRules.CrashStarts}번 연속으로 제대로 시작하지 못했어요.\n\n" +
                       $"이전 버전 {target}(으)로 되돌릴까요? 설정과 기록은 그대로 남아요.\n\n" +
                       "'아니요'를 누르면 이 버전을 계속 써요(다시 묻지 않아요).\n\n" + Updater.RollbackEffect(target);
            if (!Ask(text))
            {
                using (Lock()) files.Save(File_, StartGuardRules.Declined(files.Load<StartGuardState>(File_) ?? s, version));
                files.Log("crash-loop", "되돌리지 않기로 했어요");
                return;
            }
            var err = Updater.RollbackAsync(target, $"{version} 시작 실패 {StartGuardRules.CrashStarts}회").GetAwaiter().GetResult();
            if (err != null) Tell($"되돌리지 못했어요. {err}\n\n다운로드 페이지에서 이전 버전을 받아 설치할 수 있어요. 설정과 기록은 그대로 남아요.");
        }
        catch (Exception) { }
    }

    public static void Reached()
    {
        try
        {
            var files = Files;
            using var _ = Lock();
            var s = files.Load<StartGuardState>(File_);
            if (s != null) files.Save(File_, StartGuardRules.MarkReached(s, Updater.CurrentVersion));
        }
        catch (Exception) { }
    }

    public static void NoteRollback(string from)
    {
        try
        {
            var files = Files;
            using var _ = Lock();
            var s = files.Load<StartGuardState>(File_) ?? StartGuardState.Fresh;
            files.Save(File_, s with { RolledBackFrom = from });
        }
        catch (Exception) { }
    }

    // starts.json is read and written under one lock per user session (waits at most 5 s, then goes on without it)
    private sealed class Held : IDisposable
    {
        private readonly System.Threading.Mutex _m; private readonly bool _has;
        public Held() { _m = new System.Threading.Mutex(false, @"Local\SystemBoost.update.starts"); try { _has = _m.WaitOne(5000); } catch (System.Threading.AbandonedMutexException) { _has = true; } }
        public void Dispose() { if (_has) try { _m.ReleaseMutex(); } catch (Exception) { } _m.Dispose(); }
    }
    private static IDisposable Lock() => new Held();

    public static void SimulateCrashIfAsked()
    {
        if (Environment.GetEnvironmentVariable("SB_SIMULATE_START_CRASH") == "1") Environment.Exit(3);
    }

    private const int IdYes = 6;
    // Set elsewhere only by SystemBoost.UpdateFlow.Tests, which has no desktop to show a box on.
    internal static Func<string, bool> Ask = text => OperatingSystem.IsWindows() && MessageBoxW(IntPtr.Zero, text, "SystemBoost", 0x4 | 0x30 | 0x10000) == IdYes;   // YESNO, WARNING, SETFOREGROUND
    internal static Action<string> Tell = text => { if (OperatingSystem.IsWindows()) MessageBoxW(IntPtr.Zero, text, "SystemBoost", 0x10 | 0x10000); };

    private static string? ReadEula()
    {
        try { var f = Path.Combine(Platform.DataDir, "eula.json"); return File.Exists(f) ? File.ReadAllText(f) : null; } catch (Exception) { return null; }
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int MessageBoxW(IntPtr hWnd, string text, string caption, uint type);
}
