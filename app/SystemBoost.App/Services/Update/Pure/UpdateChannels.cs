// Update channels. All three live in the same GitHub releases; each release carries the Velopack feed of its channel
// (releases.<channel>.json), so an app reading one channel never sees another channel's packages.
//
//   안정판 stable  Velopack channel "win"      tags v0.9.0        normal release   what every 0.8.x app reads, unchanged
//   베타   beta    Velopack channel "win-beta" tags v0.9.1-beta.N GitHub prerelease
//   개발판 dev     Velopack channel "win-dev"  manual CI run      GitHub prerelease
//
// A beta app also reads the stable feed and a dev app reads beta and stable, so a newer stable version always reaches
// them (0.9.1 beats 0.9.1-beta.3). Choosing a steadier channel than the installed version never downgrades by itself:
// the app waits until that channel has a version newer than the installed one, unless the person chose "지금 되돌리기"
// (a one-time downgrade to that channel's newest version, a full download).
using System;
using System.Collections.Generic;

namespace SystemBoost.App.Services.Update;

public enum UpdateChannel { Stable = 0, Beta = 1, Dev = 2 }

public static class UpdateChannels
{
    public static string FeedName(UpdateChannel c) => c switch
    {
        UpdateChannel.Beta => "win-beta",
        UpdateChannel.Dev => "win-dev",
        _ => "win",
    };

    /// GitHub marks beta and dev releases as prereleases; a source must list prereleases to see them.
    public static bool Prerelease(UpdateChannel c) => c != UpdateChannel.Stable;

    public static string Label(UpdateChannel c) => c switch
    {
        UpdateChannel.Beta => "베타",
        UpdateChannel.Dev => "개발판",
        _ => "안정판",
    };

    public static string Key(UpdateChannel c) => c switch
    {
        UpdateChannel.Beta => "beta",
        UpdateChannel.Dev => "dev",
        _ => "stable",
    };

    /// Unknown or empty text is stable: a broken setting never moves anyone off the stable channel.
    public static UpdateChannel Parse(string? s) => (s ?? "").Trim().ToLowerInvariant() switch
    {
        "beta" => UpdateChannel.Beta,
        "dev" => UpdateChannel.Dev,
        _ => UpdateChannel.Stable,
    };

    /// The channel a version was released on, from its pre-release tag (0.9.1-beta.2 -> beta).
    public static UpdateChannel OfVersion(string? version) => AppVersionOrder.PreTag(version) switch
    {
        "beta" or "rc" => UpdateChannel.Beta,
        "dev" => UpdateChannel.Dev,
        _ => UpdateChannel.Stable,
    };

    /// The feeds a chosen channel reads, riskiest first; the newest version among them wins.
    public static IReadOnlyList<UpdateChannel> Feeds(UpdateChannel chosen) => chosen switch
    {
        UpdateChannel.Dev => new[] { UpdateChannel.Dev, UpdateChannel.Beta, UpdateChannel.Stable },
        UpdateChannel.Beta => new[] { UpdateChannel.Beta, UpdateChannel.Stable },
        _ => new[] { UpdateChannel.Stable },
    };

    public sealed record SwitchPlan(bool StepsDown, bool CanDowngradeNow, string Explain);

    /// What switching to `to` means for an app at `installedVersion`.
    public static SwitchPlan PlanSwitch(string installedVersion, UpdateChannel to)
    {
        var from = OfVersion(installedVersion);
        if (to >= from)
            return new(false, false, to == UpdateChannel.Stable
                ? "안정판 업데이트만 받아요."
                : $"{Label(to)} 업데이트도 받아요. {Label(to)}은 먼저 시험하는 판이라 문제가 있을 수 있어요. 언제든 안정판으로 돌아올 수 있어요.");
        return new(true, true,
            $"지금 쓰는 {installedVersion}은 {Label(from)}이에요. {Label(to)}으로 바꾸면 {Label(to)}에 이보다 새 버전이 나올 때까지 " +
            $"지금 버전을 그대로 쓰다가 그 버전으로 넘어가요(권장). '지금 되돌리기'를 누르면 {Label(to)}의 최신 버전을 통째로 받아 바로 바꿔요. " +
            "설정과 기록은 그대로 남아요.");
    }
}

/// update.json. 0.8.x apps read and write only "Auto"; the other fields are ignored by them and kept here.
public sealed record UpdatePrefs(bool Auto = true, string Channel = "stable", bool DowngradeOnce = false,
                                 string? SkipVersion = null, string? SkipReason = null)
{
    [System.Text.Json.Serialization.JsonIgnore] public UpdateChannel ChannelValue => UpdateChannels.Parse(Channel);

    /// A version this PC rolled back from is not installed again by the automatic check; anything newer is.
    public bool Skips(string version) => SkipVersion != null && AppVersionOrder.Compare(version, SkipVersion) <= 0;
}
