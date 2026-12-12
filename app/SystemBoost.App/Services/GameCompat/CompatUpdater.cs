// Fetches the signed compatibility list (GET <server>/compat/latest) with the last ETag: at app start when the last
// check is more than an hour old, then once a day while the app runs (CompatSync.Due). Everything that decides is in
// Pure/CompatSync.cs; this file only does the HTTP call, the timer and the files. A plain GET: no key, no account, no
// PC details. SB_COMPAT_URL (an environment variable) points a test copy at another server, "off" turns fetching off;
// a list from anywhere still has to carry the signature of the key in CompatKey. While that key is empty nothing is
// fetched (CompatSync.CanVerify).
using System;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

namespace SystemBoost.App.Services.GameCompat;

public static class CompatUpdater
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(15) };
    private static Timer? _timer;
    private static int _busy;

    public static string Url
    {
        get
        {
            var o = Environment.GetEnvironmentVariable("SB_COMPAT_URL");
            return string.IsNullOrWhiteSpace(o) ? License.ServerUrl + "/compat/latest" : o.Trim();
        }
    }

    /// Last result line for the '호환성 검사' page.
    public static string LastLog { get; private set; } = "";

    /// Once at app start.
    public static void Start()
    {
        if (string.Equals(Url, "off", StringComparison.OrdinalIgnoreCase)) { LastLog = "목록 업데이트 확인을 꺼 두었어요"; return; }
        if (!CompatSync.CanVerify(CompatKey.PublicKeySpki)) { LastLog = CompatSync.NoKey; return; }
        _ = CheckAsync(appStart: true);
        _timer ??= new Timer(_ => _ = CheckAsync(appStart: false), null, TimeSpan.FromHours(1), TimeSpan.FromHours(1));
    }

    public static async Task CheckAsync(bool appStart)
    {
        if (!CompatSync.CanVerify(CompatKey.PublicKeySpki)) { LastLog = CompatSync.NoKey; return; }
        if (Interlocked.Exchange(ref _busy, 1) == 1) return;
        try
        {
            var store = GameCompatGuard.Store;
            var state = store.LoadState();
            if (!CompatSync.Due(state, DateTime.UtcNow, appStart)) return;
            var current = GameCompatGuard.Db;
            var o = await CompatSync.RunAsync(current, state, FetchAsync, CompatKey.PublicKeySpki, GameCompatGuard.AppVersionText, DateTime.UtcNow);
            if (o.Changed && o.EnvelopeToKeep != null)
            {
                store.SaveEnvelope(o.EnvelopeToKeep);
                GameCompatGuard.Replace(o.Db);
            }
            store.SaveState(o.State);
            store.Log(o.Changed ? "update" : "check", o.Log, o.Db.Revision);
            LastLog = o.Log;
        }
        catch (Exception e) { LastLog = "목록 업데이트를 확인하지 못했어요: " + e.GetType().Name; }
        finally { Interlocked.Exchange(ref _busy, 0); }
    }

    private static async Task<CompatFetched> FetchAsync(string? etag)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, Url);
        if (!string.IsNullOrEmpty(etag)) req.Headers.TryAddWithoutValidation("If-None-Match", etag);
        req.Headers.TryAddWithoutValidation("User-Agent", "SystemBoost/" + GameCompatGuard.AppVersionText);
        using var res = await Http.SendAsync(req);
        string? body = res.StatusCode == HttpStatusCode.OK ? await res.Content.ReadAsStringAsync() : null;
        if (body != null && body.Length > CompatSignature.MaxEnvelopeBytes) body = null;
        return new CompatFetched((int)res.StatusCode, res.Headers.ETag?.ToString(), body);
    }
}
