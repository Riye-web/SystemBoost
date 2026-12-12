// Which GitHub release an asset of a GitHub feed came from (Velopack keeps that in a protected type, reachable from a
// subclass of its GitHub source only). Used to find the signed manifest next to a package and the release that really holds
// a package listed by several releases' feeds.
using Velopack;
using Velopack.Sources;

namespace SystemBoost.App.Services.Update;

public sealed class ReleaseOf : GithubSource
{
    private ReleaseOf() : base("https://github.com/x/y", null, false) { }

    public static GithubRelease? Get(VelopackAsset a) => a is GitBaseAsset g ? g.Release : null;
}
