using System.Linq;
using System.Text.Json;
using SystemBoost.App.Services.Update;
using static SystemBoost.Update.Tests.T;

namespace SystemBoost.Update.Tests;

internal static class VersionTests
{
    public static void Run()
    {
        Test("version order follows SemVer precedence", () =>
        {
            var ordered = new[] { "0.8.9", "0.8.22", "0.9.0-beta.2", "0.9.0-beta.10", "0.9.0-rc.1", "0.9.0", "0.9.1-dev.3", "0.9.1-dev.12", "0.9.1", "1.0.0" };
            for (int i = 0; i < ordered.Length; i++)
                for (int j = 0; j < ordered.Length; j++)
                    Equal(i.CompareTo(j), System.Math.Sign(AppVersionOrder.Compare(ordered[i], ordered[j])), $"{ordered[i]} vs {ordered[j]}");
        });
        Test("v prefix and build metadata are ignored", () =>
        {
            Equal(0, AppVersionOrder.Compare("v0.9.0", "0.9.0+abc"), "v0.9.0 = 0.9.0+abc");
            Check(AppVersionOrder.Newer("0.9.0", "0.8.22"), "0.9.0 newer than 0.8.22");
        });
        Test("unreadable versions are never newer", () =>
        {
            Check(!AppVersionOrder.Newer("garbage", "0.0.1"), "garbage not newer");
            Check(AppVersionOrder.Newer("0.0.1", "garbage"), "real newer than garbage");
            Check(!AppVersionOrder.IsValid("0.9"), "two parts invalid");
            Check(!AppVersionOrder.IsValid("0.9.0-"), "empty pre-release invalid");
            Check(!AppVersionOrder.IsValid("-1.0.0"), "negative invalid");
        });
        Test("pre-release tag", () =>
        {
            Equal("beta", AppVersionOrder.PreTag("0.9.1-beta.3"), "beta");
            Equal("", AppVersionOrder.PreTag("0.9.1"), "stable");
        });
    }
}

internal static class ChannelTests
{
    public static void Run()
    {
        Test("stable reads the Velopack channel every 0.8.x app reads", () =>
        {
            Equal("win", UpdateChannels.FeedName(UpdateChannel.Stable), "stable feed");
            Equal("win-beta", UpdateChannels.FeedName(UpdateChannel.Beta), "beta feed");
            Equal("win-dev", UpdateChannels.FeedName(UpdateChannel.Dev), "dev feed");
            Check(!UpdateChannels.Prerelease(UpdateChannel.Stable), "stable does not list prereleases");
            Check(UpdateChannels.Prerelease(UpdateChannel.Beta) && UpdateChannels.Prerelease(UpdateChannel.Dev), "beta/dev list prereleases");
        });
        Test("unknown or missing channel setting is stable", () =>
        {
            foreach (var s in new[] { null, "", "STABLE", "nightly", "  ", "win" })
                Equal(UpdateChannel.Stable, UpdateChannels.Parse(s), $"'{s}'");
            Equal(UpdateChannel.Beta, UpdateChannels.Parse(" Beta "), "beta");
            Equal(UpdateChannel.Dev, UpdateChannels.Parse("dev"), "dev");
        });
        Test("feeds: stable reads only stable, beta and dev also read the steadier feeds", () =>
        {
            Check(UpdateChannels.Feeds(UpdateChannel.Stable).SequenceEqual(new[] { UpdateChannel.Stable }), "stable");
            Check(UpdateChannels.Feeds(UpdateChannel.Beta).SequenceEqual(new[] { UpdateChannel.Beta, UpdateChannel.Stable }), "beta");
            Check(UpdateChannels.Feeds(UpdateChannel.Dev).SequenceEqual(new[] { UpdateChannel.Dev, UpdateChannel.Beta, UpdateChannel.Stable }), "dev");
        });
        Test("channel of a version", () =>
        {
            Equal(UpdateChannel.Stable, UpdateChannels.OfVersion("0.9.0"), "0.9.0");
            Equal(UpdateChannel.Beta, UpdateChannels.OfVersion("0.9.1-beta.2"), "beta");
            Equal(UpdateChannel.Dev, UpdateChannels.OfVersion("0.9.1-dev.40"), "dev");
        });
        Test("switching down from a beta install explains waiting vs going back now", () =>
        {
            var p = UpdateChannels.PlanSwitch("0.9.1-beta.2", UpdateChannel.Stable);
            Check(p.StepsDown && p.CanDowngradeNow, "steps down");
            Check(p.Explain.Contains("지금 되돌리기") && p.Explain.Contains("그대로"), "explains: " + p.Explain);
            var up = UpdateChannels.PlanSwitch("0.9.0", UpdateChannel.Beta);
            Check(!up.StepsDown && !up.CanDowngradeNow, "stable -> beta is not a downgrade");
            Check(!UpdateChannels.PlanSwitch("0.9.0", UpdateChannel.Stable).StepsDown, "stable -> stable");
            Check(UpdateChannels.PlanSwitch("0.9.1-dev.3", UpdateChannel.Beta).StepsDown, "dev -> beta steps down");
        });
        Test("update.json written by 0.8.x reads as stable, its Auto kept", () =>
        {
            var p = JsonSerializer.Deserialize<UpdatePrefs>("{\"Auto\":false}")!;
            Check(!p.Auto, "Auto false kept");
            Equal(UpdateChannel.Stable, p.ChannelValue, "channel");
            Check(!p.DowngradeOnce && p.SkipVersion == null, "nothing else set");
            var back = JsonSerializer.Serialize(p with { Channel = "beta" });
            Check(back.Contains("\"Auto\":false"), "0.8.x still finds Auto: " + back);
        });
        Test("a version rolled back from (and anything older) is skipped, anything newer is not", () =>
        {
            var p = new UpdatePrefs(SkipVersion: "0.9.1");
            Check(p.Skips("0.9.1") && p.Skips("0.9.1-beta.4") && p.Skips("0.9.0"), "skipped");
            Check(!p.Skips("0.9.2") && !p.Skips("0.9.2-beta.1"), "newer not skipped");
            Check(!new UpdatePrefs().Skips("0.9.1"), "no skip set");
        });
    }
}
