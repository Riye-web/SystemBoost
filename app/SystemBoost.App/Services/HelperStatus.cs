// The state of sb_helper.exe (the small program behind the boost items that need Windows settings or administrator
// rights) as the pages show it. "연결됨" only when all three hold: the file is there, its process runs, and it answered
// a real "ping" over its pipe within the time limit. Anything else is said as it is, with the cause and what to do.
// HelperProbe runs the steps against an IHelperHost: BoostHelper is the real one, the tests use fakes.
// Pure: no Windows or Avalonia calls (SystemBoost.Plans.Tests links this file). The helper answers "ping" with
// "ok<TAB>pong" (native/helper/src/commands.cpp); any other line is not an answer.
using System;
using System.Threading.Tasks;

namespace SystemBoost.App.Services;

public enum HelperState
{
    NotChecked,    // not looked at yet (the page asks as soon as it opens)
    FileMissing,   // sb_helper.exe is not next to the app
    StartFailed,   // Windows did not start it, or it ended right away
    Denied,        // the administrator prompt was refused, or Windows refused access
    NoResponse,    // it runs (or ran) but did not connect or answer the ping in time
    Connected,     // it runs and answered the ping
}

public enum HelperStart { Started, Denied, Failed }

/// What BoostHelper does on Windows, one step at a time; fakes in the tests.
public interface IHelperHost
{
    bool FileExists();
    /// Starts the helper (elevated: through the administrator prompt). Detail: Windows' error, if any.
    Task<(HelperStart Result, string Detail)> StartAsync(bool elevated);
    /// The started process has not ended.
    bool ProcessAlive();
    /// Opens the pipe. False when it did not open within the time limit.
    Task<bool> ConnectAsync(int timeoutMs);
    /// Sends "ping" and reads one line. Null when no line came within the time limit (or the pipe broke).
    Task<string?> PingAsync(int timeoutMs);
    void Close();
}

public sealed record HelperReport(HelperState State, string Cause, bool Elevated = false)
{
    public static readonly HelperReport Unchecked = new(HelperState.NotChecked, "아직 확인하지 않았어요");

    public bool Connected => State == HelperState.Connected;

    /// The word on the page. Only Connected says "연결됨".
    public string Label => State switch
    {
        HelperState.Connected => "연결됨",
        HelperState.FileMissing => "파일 없음",
        HelperState.StartFailed => "시작 실패",
        HelperState.Denied => "권한 거부",
        HelperState.NoResponse => "응답 없음",
        _ => "확인 전",
    };

    /// What to do about it.
    public string Hint => State switch
    {
        HelperState.Connected => Elevated ? "관리자 권한으로 실행 중이에요." : "관리자 권한이 필요한 항목을 처음 켤 때 Windows 관리자 확인 창이 한 번 떠요.",
        HelperState.FileMissing => "앱을 다시 설치해 주세요. 백신 프로그램이 sb_helper.exe를 격리했다면 복원하고 예외로 등록해 주세요.",
        HelperState.StartFailed => "'다시 연결'을 눌러 보세요. 계속 안 되면 백신 프로그램의 차단 기록을 확인하거나 앱을 다시 설치해 주세요.",
        HelperState.Denied => "'다시 연결'을 누르고 Windows 관리자 확인 창에서 '예'를 눌러 주세요. 회사 PC라면 관리자 권한이 있는 계정이 필요해요.",
        HelperState.NoResponse => "'다시 연결'을 눌러 보세요. 계속 안 되면 PC를 다시 시작해 주세요.",
        _ => "'다시 연결'을 누르면 확인해요.",
    };

    /// The one line for a status row: "연결됨 · <cause>" etc.
    public string Line() => Label + " · " + Cause;
}

public static class HelperProbe
{
    public const int ConnectTimeoutMs = 15000;
    public const int PingTimeoutMs = 3000;
    private const string Pong = "ok\tpong";

    /// Starts the helper, connects and pings. Connected only when the ping answered "ok" and the process still runs.
    /// On any other outcome the host is closed.
    public static async Task<HelperReport> ConnectAsync(IHelperHost host, bool elevated,
                                                        int connectTimeoutMs = ConnectTimeoutMs, int pingTimeoutMs = PingTimeoutMs)
    {
        if (!host.FileExists()) return new(HelperState.FileMissing, "sb_helper.exe가 앱 폴더에 없어요", elevated);
        (HelperStart result, string detail) start;
        try { start = await host.StartAsync(elevated); }
        catch (Exception e) { start = (HelperStart.Failed, e.Message); }
        switch (start.result)
        {
            case HelperStart.Denied:
                host.Close();
                return new(HelperState.Denied, (elevated ? "관리자 확인 창에서 허용하지 않았거나 Windows가 권한을 주지 않았어요" : "Windows가 실행 권한을 주지 않았어요") + Detail(start.detail), elevated);
            case HelperStart.Failed:
                host.Close();
                return new(HelperState.StartFailed, "Windows가 sb_helper.exe를 실행하지 못했어요" + Detail(start.detail), elevated);
        }
        bool connected;
        try { connected = await host.ConnectAsync(connectTimeoutMs); }
        catch (Exception) { connected = false; }
        if (!connected)
        {
            bool alive = SafeAlive(host);
            host.Close();
            return alive
                ? new(HelperState.NoResponse, $"실행은 됐지만 {connectTimeoutMs / 1000}초 안에 연결되지 않았어요", elevated)
                : new(HelperState.StartFailed, "실행되자마자 끝났어요", elevated);
        }
        return await PingAsync(host, elevated, pingTimeoutMs);
    }

    /// Checks a helper that is already connected: its process runs and it answers "ping" in time.
    public static async Task<HelperReport> PingAsync(IHelperHost host, bool elevated, int pingTimeoutMs = PingTimeoutMs)
    {
        if (!host.FileExists())
        {
            host.Close();
            return new(HelperState.FileMissing, "sb_helper.exe가 앱 폴더에서 사라졌어요", elevated);
        }
        if (!SafeAlive(host))
        {
            host.Close();
            return new(HelperState.NoResponse, "sb_helper.exe 프로세스가 끝나 있어요", elevated);
        }
        string? reply;
        try { reply = await host.PingAsync(pingTimeoutMs); }
        catch (Exception) { reply = null; }
        if (reply == null)
        {
            host.Close();
            return new(HelperState.NoResponse, $"{pingTimeoutMs / 1000}초 안에 응답하지 않았어요", elevated);
        }
        if (reply.TrimEnd() != Pong)
        {
            host.Close();
            return new(HelperState.NoResponse, "확인 요청에 정상 응답하지 않았어요", elevated);
        }
        if (!SafeAlive(host))
        {
            host.Close();
            return new(HelperState.NoResponse, "응답 직후 프로세스가 끝났어요", elevated);
        }
        return new(HelperState.Connected, elevated ? "관리자 권한으로 실행 중이고 확인 요청에 응답했어요" : "실행 중이고 확인 요청에 응답했어요", elevated);
    }

    private static bool SafeAlive(IHelperHost host)
    {
        try { return host.ProcessAlive(); }
        catch (Exception) { return false; }
    }

    private static string Detail(string d) => string.IsNullOrWhiteSpace(d) ? "" : $" ({d.Trim()})";
}
