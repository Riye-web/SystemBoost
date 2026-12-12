// The dashboard's protection line (CompatOverview): it counts what CompatPolicy blocks, nothing else.
using System.Linq;
using SystemBoost.App.Services.GameCompat;
using static SystemBoost.GameCompat.Tests.T;

namespace SystemBoost.GameCompat.Tests;

internal static class OverviewTests
{
    public static void Run()
    {
        Test("overview: small list -> blocked = protected, restricted, not recommended, Riot", () =>
        {
            var s = CompatOverview.Of(Fx.SmallDb());
            Equal(6, s.Games, "games");
            Equal(4, s.FrameGenBlocked, "blocked");
            Check(!s.BlockedNames.Contains("Review Game") && !s.BlockedNames.Contains("Allowed Game"), string.Join(", ", s.BlockedNames));
            Check(s.Line().Contains("7판") && s.Line().Contains("6개 중 4개"), s.Line());
        });

        Test("overview: shipped list -> all 15 games blocked for frame generation", () =>
        {
            var s = CompatOverview.Of(Fx.Shipped());
            Equal(15, s.Games, "games");
            Equal(15, s.FrameGenBlocked, "blocked");
            Check(s.ListLoaded, "loaded");
        });

        Test("overview: what is said before buying is counted from the list and names the games", () =>
        {
            var all = CompatOverview.Of(Fx.Shipped());
            Check(all.BuyingNote().Contains($"{all.Games}개") && all.BuyingNote().Contains("모두 막혀 있어요") && all.BlockedNames.All(all.BuyingNote().Contains), all.BuyingNote());
            foreach (var s in new[] { all, CompatOverview.Of(Fx.SmallDb()), CompatOverview.Of(CompatDb.Empty("missing")) })
                Check(s.BuyingNote().Contains("유료 플랜을 사도 같아요") && s.BuyingNote().Contains("호환성 검사"), s.BuyingNote());
            var some = CompatOverview.Of(Fx.SmallDb()).BuyingNote();
            Check(some.Contains("6개 중 4개") && !some.Contains("모두") && !some.Contains("Allowed Game"), some);
            Check(!CompatOverview.Of(CompatDb.Empty("missing")).BuyingNote().Any(char.IsDigit), "no list, no count");
            Check(all.OtherGamesNote().Contains($"{all.Games}개만") && all.OtherGamesNote().Contains("프레임 생성"), all.OtherGamesNote());
        });

        Test("overview: a list that did not load says so, with no count", () =>
        {
            var s = CompatOverview.Of(CompatDb.Empty("missing"));
            Check(!s.ListLoaded && s.Line().Contains("읽지 못했어요") && !s.Line().Any(char.IsDigit), s.Line());
        });
    }
}
