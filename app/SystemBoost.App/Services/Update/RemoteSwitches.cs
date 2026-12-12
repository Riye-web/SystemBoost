// Remote feature switches at run time (rules: Pure/RemoteFlags.cs). GET <server>/flags/latest with the last ETag, at
// app start when the last check is a day old and then once a day; a plain GET (no key, account or PC details).
// A newly accepted file applies at once: Changed fires, and a running frame generation that is now switched off is
// stopped by its watch (FrameGenEngine). SB_FLAGS_URL points a test copy at another server ("off" stops fetching);
// a file from anywhere still needs the signature of FlagsKey.
using System;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

namespace SystemBoost.App.Services.Update;

/// The public key that signs the switches (ECDSA P-256, SubjectPublicKeyInfo, base64). tools/signing/owner_keys.mjs
/// makes the pair on the owner's PC (private key in C:\keys, encrypted for that Windows user, never in the repository) and
/// fills in this value and FLAGS_PUBLIC_KEY in server/license-worker/wrangler.toml. Empty: no switch file is accepted,
/// and none is asked for.
public static class FlagsKey
{
    public const string PublicKeySpki = "MFkwEwYHKoZIzj0CAQYIKoZIzj0DAQcDQgAEITDCFrz4z98PD+ZwEyJ8L7GZ/Qbxd/uIFI4+1/pmQ+YwtSyrlcb/jWQh/ERZ18ap9UOofsN1jRDLevn+b192gw==";
}

public static class RemoteSwitches
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(15) };
    private static Timer? _timer;
    private static int _busy;
    private static FlagSet _set = FlagSet.Empty;
    private static FlagView? _view;
    private static bool _loaded;

    public static UpdateFiles Files => new(System.IO.Path.Combine(Platform.DataDir, "update"));
    public static string AppVersion => Updater.CurrentVersion.Split('+')[0];

    public static string Url
    {
        get
        {
            var o = Environment.GetEnvironmentVariable("SB_FLAGS_URL");
            return string.IsNullOrWhiteSpace(o) ? License.ServerUrl + "/flags/latest" : o.Trim();
        }
    }

    public static string LastLog { get; private set; } = "";
    /// Raised (on a worker thread) when a new switch file is accepted.
    public static event Action? Changed;

    public static FlagView View
    {
        get
        {
            EnsureLoaded();
            return _view ??= new FlagView(_set, AppVersion);
        }
    }

    /// Why `feature` must not run now, or null.
    public static string? Blocked(string feature) => View.OffReason(feature);

    /// Why one engine run must not run now (or must stop), or null: frame generation when the mode generates frames, upscaling
    /// and the capture method when asked for, the real-game measurement when it is one.
    public static string? BlockedFor(GameCompat.EngineRequest r, bool measure)
    {
        var v = View;
        return (r.FrameGeneration ? v.OffReason(RemoteFeature.FrameGen) : v.AppBlocked)
               ?? (r.Upscaling ? v.OffReason(RemoteFeature.Upscaling) : null)
               ?? v.OffReason(r.Dxgi ? RemoteFeature.CaptureDxgi : RemoteFeature.CaptureWgc)
               ?? (measure ? v.OffReason(RemoteFeature.Measure) : null);
    }

    private static void EnsureLoaded()
    {
        if (_loaded) return;
        _loaded = true;
        try
        {
            var (set, log) = Files.LoadFlags(FlagsKey.PublicKeySpki, AppVersion);
            _set = set;
            if (log.Length > 0) { Files.Log("flags", log); LastLog = log; }
        }
        catch (Exception) { _set = FlagSet.Empty; }
    }

    /// Without the public key no file could ever be used, so the server is not asked: it does not see this PC at all.
    private static bool CanVerify => !string.IsNullOrWhiteSpace(FlagsKey.PublicKeySpki);
    private const string NoKey = "이 판에는 원격 설정의 서명을 확인할 키가 없어서 서버에 묻지 않아요";

    public static void Start()
    {
        EnsureLoaded();
        if (!CanVerify) { LastLog = NoKey; return; }
        if (string.Equals(Url, "off", StringComparison.OrdinalIgnoreCase)) { LastLog = "원격 설정 확인을 꺼 두었어요"; return; }
        _ = CheckAsync();
        _timer ??= new Timer(_ => _ = CheckAsync(), null, TimeSpan.FromHours(1), TimeSpan.FromHours(1));
    }

    public static async Task CheckAsync()
    {
        if (!CanVerify) { LastLog = NoKey; return; }
        if (Interlocked.Exchange(ref _busy, 1) == 1) return;
        try
        {
            EnsureLoaded();
            var files = Files;
            var state = files.Load<FlagsSyncState>("flags-state.json") ?? FlagsSyncState.Fresh;
            if (!FlagsSync.Due(state, DateTime.UtcNow)) return;
            var o = await FlagsSync.RunAsync(_set, state, FetchAsync, FlagsKey.PublicKeySpki, AppVersion, DateTime.UtcNow);
            if (o.Changed && o.EnvelopeToKeep != null)
            {
                files.WriteText("flags.json", o.EnvelopeToKeep);
                _set = o.Set;
                _view = null;
            }
            files.Save("flags-state.json", o.State);
            files.Log(o.Changed ? "flags" : "flags-check", o.Log);
            LastLog = o.Log;
            if (o.Changed) Changed?.Invoke();
        }
        catch (Exception e) { LastLog = "원격 설정을 확인하지 못했어요: " + e.GetType().Name; }
        finally { Interlocked.Exchange(ref _busy, 0); }
    }

    private static async Task<FlagsFetched> FetchAsync(string? etag)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, Url);
        if (!string.IsNullOrEmpty(etag)) req.Headers.TryAddWithoutValidation("If-None-Match", etag);
        req.Headers.TryAddWithoutValidation("User-Agent", "SystemBoost/" + AppVersion);
        using var res = await Http.SendAsync(req);
        string? body = res.StatusCode == HttpStatusCode.OK ? await res.Content.ReadAsStringAsync() : null;
        if (body != null && body.Length > SignedEnvelope.MaxBytes) body = null;
        return new FlagsFetched((int)res.StatusCode, res.Headers.ETag?.ToString(), body);
    }
}
