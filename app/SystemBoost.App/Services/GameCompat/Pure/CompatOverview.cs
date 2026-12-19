// The dashboard's protection line: how many games of the shipped list protection mode keeps frame generation off for.
// It asks CompatPolicy itself (the same decision an engine start gets) for each listed game identified by its program
// name with nothing else running, so the count can never say less than the guard does. Pure (GameCompat.Tests).
using System.Collections.Generic;
using System.Linq;

namespace SystemBoost.App.Services.GameCompat;

public sealed record CompatSummary(int Revision, string Updated, int Games, int FrameGenBlocked,
                                   IReadOnlyList<string> BlockedNames, bool ListLoaded)
{
    /// One line for the dashboard, e.g. "호환성 목록 4판 (2026-12-11) · 목록의 게임 14개 중 14개는 프레임 생성 · 업스케일을 막아 둬요".
    public string Line() => !ListLoaded
        ? "호환성 목록을 읽지 못했어요. 게임과 안티치트 감지만으로 판단해요."
        : $"호환성 목록 {Revision}판" + (Updated.Length > 0 ? $" ({Updated})" : "") +
          $" · 목록의 게임 {Games}개 중 {FrameGenBlocked}개는 프레임 생성 · 업스케일을 막아 둬요";

    /// Said above every price and before paying: the paid features do not open these games. Counted from the list.
    public string BuyingNote() =>
        "안티치트가 있는 게임에서는 기본으로 프레임 생성과 업스케일이 켜지지 않아요. 유료 플랜을 사도 같아요. " +
        (!ListLoaded || FrameGenBlocked == 0 ? ""
         : FrameGenBlocked == Games ? $"목록에 있는 인기 게임 {Games}개({string.Join(", ", BlockedNames)})는 지금 모두 막혀 있어요. "
         : $"목록에 있는 게임 {Games}개 중 {FrameGenBlocked}개({string.Join(", ", BlockedNames)})가 지금 막혀 있어요. ") +
        "목록은 바뀔 수 있으니, 사기 전에 '호환성 검사'에서 내 게임을 먼저 확인해 주세요. " +
        "막힌 게임도 사용자가 그 게임 하나에 직접 동의하면 켤 수 있지만(게임사가 공식적으로 제한한 게임은 약관 위반을 알리는 별도 동의가 필요해요), 게임 계정에 조치가 있을 수 있어서 그걸 기대하고 사는 건 권하지 않아요.";

    /// 호환성 검사 finds only the listed games on this PC: how to check any other one. Always shown with the results.
    public string OtherGamesNote() =>
        (ListLoaded ? $"여기서는 목록에 있는 게임 {Games}개만 찾아요." : "호환성 목록을 읽지 못해서 여기서는 게임을 찾을 수 없어요.") + " 다른 게임은 여기에 나오지 않는다고 해서 되는 게임이라는 뜻은 아니에요. " +
        "그 게임을 켠 뒤 왼쪽 '프레임 생성' 화면에서 게임 창을 고르면, 그 게임에서 켤 수 있는지 바로 알려 줘요.";
}

public static class CompatOverview
{
    public static CompatSummary Of(CompatDb db)
    {
        var blocked = new List<string>();
        foreach (var g in db.Games)
        {
            var target = new GameTarget(g.Exe.FirstOrDefault(), null, null);
            var d = CompatDetector.Detect(db, target, SystemSnapshot.Empty);
            if (!CompatPolicy.Decide(CompatFeature.FrameGeneration, d, db.Revision).Allowed) blocked.Add(g.Name);
        }
        return new CompatSummary(db.Revision, db.Updated, db.Games.Count, blocked.Count, blocked, db.Revision > 0);
    }
}
