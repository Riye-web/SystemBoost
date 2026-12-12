// An update source that offers exactly one version from another source: the full package of `version`. Used to go
// back (rollback after failed starts, a version the seller switched off, "지금 되돌리기" on a channel switch).
// GitHub: every release's releases.win.json lists earlier versions too, so the same package can appear under several
// releases; the entry whose release really holds the file is used.
using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Velopack;
using Velopack.Logging;
using Velopack.Sources;

namespace SystemBoost.App.Services.Update;

public sealed class PinnedSource : IUpdateSource
{
    private readonly IUpdateSource _inner;
    private readonly string _version;

    public PinnedSource(IUpdateSource inner, string version) { _inner = inner; _version = version; }

    public async Task<VelopackAssetFeed> GetReleaseFeed(IVelopackLogger logger, string? appId, string channel, Guid? stagingId = null,
                                                        VelopackAsset? latestLocalRelease = null)
    {
        var feed = await _inner.GetReleaseFeed(logger, appId, channel, stagingId, latestLocalRelease).ConfigureAwait(false);
        var hits = (feed.Assets ?? Array.Empty<VelopackAsset>())
            .Where(a => a.Type == VelopackAssetType.Full && string.Equals(a.Version?.ToString(), _version, StringComparison.OrdinalIgnoreCase))
            .ToList();
        var best = hits.FirstOrDefault(a => ReleaseOf.Get(a)?.Assets?.Any(x => string.Equals(x.Name, a.FileName, StringComparison.OrdinalIgnoreCase)) == true)
                   ?? hits.FirstOrDefault();
        return new VelopackAssetFeed { Assets = best == null ? Array.Empty<VelopackAsset>() : new[] { best } };
    }

    public Task DownloadReleaseEntry(IVelopackLogger logger, VelopackAsset releaseEntry, string localFile, Action<int> progress,
                                     CancellationToken cancelToken = default) =>
        _inner.DownloadReleaseEntry(logger, releaseEntry, localFile, progress, cancelToken);
}
