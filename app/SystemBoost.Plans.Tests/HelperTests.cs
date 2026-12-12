// 부스트 기능 연결 (HelperProbe): "연결됨" only when the file is there, the process runs and a ping was answered in
// time; every other state is named with its cause and what to do. sb_helper.exe is faked.
using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using SystemBoost.App.Services;

namespace SystemBoost.Plans.Tests;

internal sealed class FakeHost : IHelperHost
{
    public bool File = true, Alive = true, Connects = true, DiesAfterPing;
    public HelperStart Start = HelperStart.Started;
    public string? Reply = "ok\tpong";
    public bool Closed, Started, Pinged;
    public int ConnectTimeout, PingTimeout;

    public bool FileExists() => File;
    public Task<(HelperStart Result, string Detail)> StartAsync(bool elevated) { Started = true; return Task.FromResult((Start, Start == HelperStart.Started ? "" : "Windows error")); }
    public bool ProcessAlive() => Alive;
    public Task<bool> ConnectAsync(int timeoutMs) { ConnectTimeout = timeoutMs; return Task.FromResult(Connects); }
    public Task<string?> PingAsync(int timeoutMs)
    {
        Pinged = true; PingTimeout = timeoutMs;
        if (DiesAfterPing) Alive = false;
        return Task.FromResult(Reply);
    }
    public void Close() => Closed = true;
}

internal static class HelperTests
{
    private static HelperReport Connect(FakeHost h, bool elevated = false) => HelperProbe.ConnectAsync(h, elevated).GetAwaiter().GetResult();
    private static HelperReport Ping(FakeHost h) => HelperProbe.PingAsync(h, false).GetAwaiter().GetResult();

    public static void Run()
    {
        T.Test("helper: file missing -> 파일 없음, nothing started, reinstall hint", () =>
        {
            var h = new FakeHost { File = false };
            var r = Connect(h);
            T.Equal(HelperState.FileMissing, r.State, "state");
            T.Check(!h.Started && r.Label == "파일 없음" && r.Hint.Contains("다시 설치"), r.Line());
        });

        T.Test("helper: administrator prompt refused -> 권한 거부 with the prompt hint", () =>
        {
            var h = new FakeHost { Start = HelperStart.Denied };
            var r = Connect(h, elevated: true);
            T.Equal(HelperState.Denied, r.State, "state");
            T.Check(h.Closed && r.Label == "권한 거부" && r.Hint.Contains("관리자 확인 창") && r.Hint.Contains("다시 연결"), r.Hint);
        });

        T.Test("helper: Windows cannot start it -> 시작 실패 with Windows' error", () =>
        {
            var r = Connect(new FakeHost { Start = HelperStart.Failed });
            T.Equal(HelperState.StartFailed, r.State, "state");
            T.Check(r.Cause.Contains("Windows error") && r.Label == "시작 실패" && r.Hint.Contains("다시 연결"), r.Line());
        });

        T.Test("helper: started but ended at once (no pipe) -> 시작 실패", () =>
        {
            var h = new FakeHost { Connects = false, Alive = false };
            var r = Connect(h);
            T.Equal(HelperState.StartFailed, r.State, "state");
            T.Check(h.Closed && !h.Pinged, "closed, never pinged");
        });

        T.Test("helper: runs but the pipe does not open in time -> 응답 없음", () =>
        {
            var h = new FakeHost { Connects = false };
            var r = Connect(h);
            T.Equal(HelperState.NoResponse, r.State, "state");
            T.Equal(HelperProbe.ConnectTimeoutMs, h.ConnectTimeout, "connect limit");
            T.Check(h.Closed && r.Label == "응답 없음", r.Line());
        });

        T.Test("helper: connected but the ping gets no answer in time -> 응답 없음, closed", () =>
        {
            var h = new FakeHost { Reply = null };
            var r = Connect(h);
            T.Equal(HelperState.NoResponse, r.State, "state");
            T.Check(h.Closed && h.PingTimeout == HelperProbe.PingTimeoutMs, "closed, ping limit");
        });

        T.Test("helper: an answer that is not pong -> 응답 없음", () =>
        {
            foreach (var reply in new[] { "err\tbad", "", "ok", "ok\tsomething", "pong" })
                T.Equal(HelperState.NoResponse, Connect(new FakeHost { Reply = reply }).State, "reply " + reply);
        });

        T.Test("helper: the process ends right after answering -> 응답 없음", () =>
            T.Equal(HelperState.NoResponse, Connect(new FakeHost { DiesAfterPing = true }).State, "state"));

        T.Test("helper: file, process and a pong in time -> 연결됨, not closed", () =>
        {
            var h = new FakeHost();
            var r = Connect(h, elevated: true);
            T.Equal(HelperState.Connected, r.State, "state");
            T.Check(!h.Closed && r.Label == "연결됨" && r.Elevated && r.Connected, r.Line());
            var plain = Connect(new FakeHost());
            T.Check(plain.Connected && plain.Hint.Contains("관리자 확인 창"), "plain helper: the prompt comes on first use");
        });

        T.Test("helper: an open helper whose process ended -> 응답 없음 without a ping", () =>
        {
            var h = new FakeHost { Alive = false };
            T.Equal(HelperState.NoResponse, Ping(h).State, "state");
            T.Check(!h.Pinged && h.Closed, "no ping");
        });

        T.Test("helper: an open helper whose file was removed -> 파일 없음", () =>
            T.Equal(HelperState.FileMissing, Ping(new FakeHost { File = false }).State, "state"));

        T.Test("helper: a host that throws is a failure, never 연결됨", () =>
        {
            var r = HelperProbe.ConnectAsync(new ThrowingHost(), false).GetAwaiter().GetResult();
            T.Check(!r.Connected, r.Line());
        });

        T.Test("helper: only the connected state says 연결됨; every other state has a cause and a hint", () =>
        {
            foreach (HelperState s in Enum.GetValues<HelperState>())
            {
                var r = new HelperReport(s, "원인");
                T.Check((r.Label == "연결됨") == (s == HelperState.Connected), s + ": " + r.Label);
                T.Check(r.Hint.Length > 10, s + " hint");
            }
        });

        T.Test("source: no page writes 연결됨 itself; the dashboard and settings show HelperStatusView", () =>
        {
            var pages = Path.Combine(T.AppDir(), "Pages");
            foreach (var f in Directory.GetFiles(pages, "*.cs"))
            {
                var text = File.ReadAllText(f);
                T.Check(!text.Contains("? \"연결됨\"") && !text.Contains("\"연결됨\" :"), Path.GetFileName(f) + " writes 연결됨");
            }
            var main = File.ReadAllText(Path.Combine(pages, "Pages.cs"));
            T.Equal(2, main.Split("new HelperStatusView(").Length - 1, "dashboard and settings");
        });
    }

    private sealed class ThrowingHost : IHelperHost
    {
        public bool FileExists() => true;
        public Task<(HelperStart Result, string Detail)> StartAsync(bool elevated) => throw new InvalidOperationException("boom");
        public bool ProcessAlive() => throw new InvalidOperationException("boom");
        public Task<bool> ConnectAsync(int timeoutMs) => throw new InvalidOperationException("boom");
        public Task<string?> PingAsync(int timeoutMs) => throw new InvalidOperationException("boom");
        public void Close() { }
    }
}
