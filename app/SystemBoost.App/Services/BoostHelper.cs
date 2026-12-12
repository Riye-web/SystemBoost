// Talks to sb_helper.exe, the small elevated program behind the admin-only
// features (native/helper). It starts with one UAC prompt the first time it is
// needed and exits together with the app. See native/helper/src/main.cpp for
// how it checks its caller and what it accepts. Plain (elevated: false), it starts
// without a prompt and can only do what this user may do.
// The administrator prompt never comes up over a game: while a game or any full-screen program is in front,
// EnsureAsync changes nothing and says so (Deferred), and the next try after the game asks.
// Starting, connecting and the first "ping" go through HelperProbe (HelperStatus.cs), which also gives the state the
// pages show (LastReport): "연결됨" only after a real answer within the time limit.
using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace SystemBoost.App.Services;

internal sealed class BoostHelper : IHelperChannel, IHelperHost, IDisposable
{
    internal static string HelperPath => Path.Combine(AppContext.BaseDirectory, "sb_helper.exe");

    /// The one elevated helper of this app run, shared by the boost features and the page file setting,
    /// so one prompt covers both.
    public static BoostHelper Admin { get; } = new();

    /// What EnsureAsync answers while a game is in front.
    public const string DeferredText = "게임 화면이 앞에 있어서 관리자 확인 창을 띄우지 않았어요. 게임을 끈 뒤 다시 해 주세요 (바뀐 것 없음)";

    /// A prompt was held back because a game was in front. May fire on any thread.
    public static event Action? Deferred;

    /// Admin's state changed (LastReport). May fire on any thread.
    public static event Action? StatusChanged;

    private readonly bool _elevated;
    public BoostHelper(bool elevated = true) { _elevated = elevated; }

    private readonly SemaphoreSlim _gate = new(1, 1);
    private NamedPipeClientStream? _pipe;
    private StreamReader? _reader;
    private StreamWriter? _writer;
    private Process? _process;
    private string _pipeName = "";

    public bool Running => _pipe?.IsConnected == true;
    public bool Elevated => _elevated;

    /// The outcome of the last start or check of this helper.
    public HelperReport LastReport { get; private set; } = HelperReport.Unchecked;

    private void Report(HelperReport r)
    {
        LastReport = r;
        if (ReferenceEquals(this, Admin)) StatusChanged?.Invoke();
    }

    /// null = ready, otherwise the text to show. Nothing changed in either case.
    public async Task<string?> EnsureAsync()
    {
        await _gate.WaitAsync();
        try
        {
            if (Running) return null;
            if (!File.Exists(HelperPath))
            {
                Report(new HelperReport(HelperState.FileMissing, "sb_helper.exe가 앱 폴더에 없어요", _elevated));
                return "관리자 도우미 파일이 없어요. 앱을 다시 설치해 주세요 (바뀐 것 없음)";
            }
            // the secure desktop would take a game off the screen in the middle of a match
            if (_elevated && !Environment.IsPrivilegedProcess && ResourceManagers.FullscreenInFront())
            {
                Deferred?.Invoke();
                return DeferredText;
            }
            var r = await HelperProbe.ConnectAsync(this, _elevated);
            Report(r);
            return r.State switch
            {
                HelperState.Connected => null,
                HelperState.FileMissing => "관리자 도우미 파일이 없어요. 앱을 다시 설치해 주세요 (바뀐 것 없음)",
                HelperState.Denied => _elevated ? "관리자 권한을 허용하지 않아서 취소했어요 (바뀐 것 없음)" : "관리자 도우미를 실행할 권한이 없어요 (바뀐 것 없음)",
                HelperState.StartFailed => "관리자 도우미를 실행하지 못했어요 (바뀐 것 없음)",
                _ => r.Cause.Contains("연결") ? "관리자 도우미에 연결하지 못했어요 (바뀐 것 없음)" : "관리자 도우미가 응답하지 않아요 (바뀐 것 없음)",
            };
        }
        finally { _gate.Release(); }
    }

    /// The state now, for the pages: a running helper is pinged again (process alive, answer within the time limit);
    /// one that is not running keeps the last outcome.
    public async Task<HelperReport> CheckAsync()
    {
        await _gate.WaitAsync();
        try
        {
            if (!Running)
            {
                if (LastReport.Connected) Report(new HelperReport(HelperState.NoResponse, "연결이 끊겼어요", _elevated));
                return LastReport;
            }
            var r = await HelperProbe.PingAsync(this, _elevated);
            Report(r);
            return r;
        }
        finally { _gate.Release(); }
    }

    /// Sends one request. Fields must not contain tabs or newlines.
    public async Task<(bool ok, string data)> CallAsync(params string[] fields)
    {
        await _gate.WaitAsync();
        try { return Running ? await ExchangeAsync(string.Join('\t', fields)) : (false, "not running"); }
        finally { _gate.Release(); }
    }

    private async Task<(bool ok, string data)> ExchangeAsync(string line)
    {
        try
        {
            await _writer!.WriteLineAsync(line);
            var reply = await _reader!.ReadLineAsync();
            if (reply == null) { Close(); return (false, "disconnected"); }
            int tab = reply.IndexOf('\t');
            return tab < 0 ? (false, reply) : (reply[..tab] == "ok", reply[(tab + 1)..]);
        }
        catch (IOException) { Close(); return (false, "disconnected"); }
    }

    // ---- IHelperHost: the steps HelperProbe takes (called under _gate) ----------------------------------------
    bool IHelperHost.FileExists() => File.Exists(HelperPath);

    async Task<(HelperStart Result, string Detail)> IHelperHost.StartAsync(bool elevated)
    {
        _pipeName = Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();
        var psi = new ProcessStartInfo(HelperPath, $"--pipe {_pipeName} --parent {Environment.ProcessId}")
        { UseShellExecute = true, Verb = elevated ? "runas" : "", WindowStyle = ProcessWindowStyle.Hidden };
        try
        {
            _process = await Task.Run(() => Process.Start(psi));
            return (HelperStart.Started, "");
        }
        catch (Win32Exception e) when (e.NativeErrorCode is 1223 or 5) { return (HelperStart.Denied, e.Message); }   // cancelled, access denied
        catch (Win32Exception e) { return (HelperStart.Failed, e.Message); }
    }

    bool IHelperHost.ProcessAlive()
    {
        try { return _process == null ? Running : !_process.HasExited; }
        catch (Exception) { return Running; }   // no right to ask: the pipe is the evidence
    }

    async Task<bool> IHelperHost.ConnectAsync(int timeoutMs)
    {
        var pipe = new NamedPipeClientStream(".", "sb-helper-" + _pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
        try { await pipe.ConnectAsync(timeoutMs); }
        catch (Exception) { pipe.Dispose(); return false; }
        _pipe = pipe;
        _reader = new StreamReader(pipe, new UTF8Encoding(false));
        _writer = new StreamWriter(pipe, new UTF8Encoding(false)) { NewLine = "\n", AutoFlush = true };
        return true;
    }

    async Task<string?> IHelperHost.PingAsync(int timeoutMs)
    {
        if (!Running) return null;
        try
        {
            using var cts = new CancellationTokenSource(timeoutMs);
            await _writer!.WriteLineAsync("ping".AsMemory(), cts.Token);
            return await _reader!.ReadLineAsync(cts.Token);
        }
        catch (Exception) { return null; }   // timed out or the pipe broke: HelperProbe closes it
    }

    void IHelperHost.Close() => Close();

    private void Close()
    {
        _reader = null;
        _writer = null;
        _pipe?.Dispose();
        _pipe = null;
        _process?.Dispose();
        _process = null;
    }

    public void Dispose() => Close();
}
