// Protection mode: may SystemBoost run this feature with this game? Pure and without any way around it: nothing but
// the detection and the list goes in, so no setting, no "다시 보지 않기" and no dialog answer can open a block.
// Decisions are never stored: every start and every runtime check decides again with the list loaded now, so a
// changed list (new revision, changed status, an emergency block) applies at once and no earlier allowance outlives it.
//
// Per feature (CompatFeatures says which kind each feature is and why), in this order:
//   1  an emergency block in the list for this feature (and this game or all)        blocked, whatever else
//   2  the feature's own rule in the list: restricted / notRecommended               blocked
//   3  ReadsOs, SystemSettings, AdviceOnly (monitoring, Windows options, advice)     allowed
//   4  PcWideTuning (overclock): the process list unread, a protected game running,
//      or that game restricted / not recommended                                     blocked, else allowed
//   5  TouchesGameWindow, ObservesGame, GameSpecificSettings:
//        SystemBoost's own window or test scene                                      allowed
//        a launcher's window (frame generation, upscaling, capture)                  blocked: not a game
//        game not identified                                                         blocked
//        feature status allowed (official source, entry not expired)                 allowed, notice still asked
//        restricted / notRecommended (game or feature)                               blocked
//        protected (list, linked anti-cheat), also when its check ran out            blocked
//        otherwise                                                                   allowed (one-time notice for
//                                                                                    frame generation, upscaling, capture)
using System.Collections.Generic;
using System.Linq;

namespace SystemBoost.App.Services.GameCompat;

public static class CompatPolicy
{
    public static CompatDecision Decide(CompatFeature feature, CompatDetection d, int dbRevision)
    {
        var kind = CompatFeatures.KindOf(feature);
        var entry = d.Entry;
        CompatStatus? status = d.StatusFor(feature);
        string game = d.GameName, what = CompatText.Korean(feature);

        CompatDecision Allow(bool notice, string reason) => new(feature, true, notice, status, reason, dbRevision);
        CompatDecision Block(string reason) => new(feature, false, false, status, reason, dbRevision);

        if (d.Emergency.FirstOrDefault(e => e.Covers(feature, entry?.Id)) is { } em)
            return Block($"긴급 차단: SystemBoost가 {(em.Game == "*" ? "모든 게임" : game)}에서 {what}{Eul(what)} 바로 막아 두었어요({em.From}). {em.Reason}");

        bool ownRule = entry != null && entry.Features.ContainsKey(feature);
        string ruleNote = entry != null && entry.FeatureNotes.TryGetValue(feature, out var n) && n.Length > 0 ? " " + n : "";
        if (ownRule && status == CompatStatus.OfficiallyRestricted)
            return Block($"{game}: 게임사가 {what}{Eul(what)} 공식적으로 제한하고 있어서 막아 두었어요.{ruleNote}");
        if (ownRule && status == CompatStatus.NotRecommended)
            return Block($"{game}: 호환성 목록에서 {what}{Eul(what)} 쓰지 않는 게 좋다고 정해 두어서 켜지 않았어요.{ruleNote}");

        switch (kind)
        {
            case FeatureKind.ReadsOs:
            case FeatureKind.SystemSettings:
            case FeatureKind.AdviceOnly:
                return Allow(false, CompatFeatures.Why(feature));
            case FeatureKind.PcWideTuning:
                if (!d.ListRead)
                    return Block($"실행 중인 프로그램 목록을 읽지 못해서 안티치트 게임이 실행 중인지 알 수 없어요. {what} 값은 바꾸지 않았어요.");
                if (d.Protected || status is CompatStatus.OfficiallyRestricted or CompatStatus.NotRecommended)
                {
                    if (status == CompatStatus.OfficiallyAllowed && ownRule && !d.Hits.Any(h => h.Linked && entry?.AntiCheat.Contains(h.AntiCheatId) != true))
                        return Allow(true, $"{game}: 게임사가 실행 중 {what}{Eul(what)} 공식적으로 허용한다고 확인했어요({entry!.Checked} 확인).");
                    var acs = string.Join(", ", d.Hits.Where(h => h.Linked).Select(h => h.Name).Distinct());
                    string ac = acs.Length > 0 ? $"(안티치트: {acs})" : "";
                    string startup = StartupAdvice(d);
                    if (startup.Length > 0 && OnlyStartupServices(d))
                        return Block($"안티치트({acs})가 실행 중이라 {what} 값은 바꾸지 않았어요. {startup}");
                    return Block(entry != null || d.Target.ExeName != null
                        ? $"{game}{ac}: 이 게임이 실행 중인 동안에는 {what} 값을 바꾸지 않아요. 게임을 끈 뒤에 다시 시도하세요." + (startup.Length > 0 ? " " + startup : "")
                        : startup.Length > 0
                            ? $"안티치트({acs})가 실행 중이라 {what} 값은 바꾸지 않았어요. 안티치트가 있는 게임을 끈 뒤에 다시 시도하세요. {startup}"
                            : $"안티치트({acs})가 실행 중이라 {what} 값은 바꾸지 않았어요. 안티치트가 있는 게임을 끈 뒤에 다시 시도하세요. 게임을 껐는데도 같으면 안티치트가 아직 남아 있는 거라 PC를 다시 시작하면 돼요.");
                }
                return Allow(false, "");
        }

        if (d.Kind == CompatIdentity.Self)
            return Allow(false, $"{game}의 창이나 테스트 장면이에요. 게임이 아니라서 {what}{Eul(what)} 쓸 수 있어요.");
        if (d.Kind == CompatIdentity.Launcher && kind == FeatureKind.TouchesGameWindow && feature != CompatFeature.Overlay)
            return Block($"{game}은(는) 게임이 아니라 런처 창이에요. 게임을 실행한 뒤 게임 창을 골라 주세요.");
        if (!d.ListRead)
            return Block($"실행 중인 프로그램 목록을 읽지 못해서 안티치트가 실행 중인지 알 수 없어요. 그래서 {what}{Eul(what)} 켜지 않았어요.");
        if (!d.Identified)
            return Block($"어떤 게임인지 확인하지 못해서 {what}{Eul(what)} 켜지 않았어요. 보호 모드에서는 게임을 확인할 수 없으면 켜지 않아요.");

        switch (status)
        {
            case CompatStatus.OfficiallyAllowed:
                return Allow(true, $"{game}: 게임사가 {what} 사용을 공식적으로 허용한다고 확인했어요({entry!.Checked} 확인, {(entry.ValidUntil.Length > 0 ? entry.ValidUntil + "까지 유효" : "기간 없음")}). 약관은 바뀔 수 있으니 직접 확인하세요.");
            case CompatStatus.OfficiallyRestricted:
                return Block($"{game}: 게임사가 허가하지 않은 외부 프로그램을 공식적으로 제한하고 있어서 {what}{Eul(what)} 막아 두었어요.");
            case CompatStatus.NotRecommended:
                return Block($"{game}: 외부 프로그램에 대한 공식 안내가 분명하지 않거나 위험이 있어서 {what}{Eul(what)} 막아 두었어요.");
        }

        if (d.Protected)
        {
            var names = string.Join(", ", d.Hits.Where(h => h.Linked).Select(h => h.Name).DefaultIfEmpty("목록에 적힌 안티치트"));
            string state = status is { } s ? CompatText.Korean(s) : "정책 미확인";
            string expired = d.EntryExpired ? $" 목록의 확인 기간({entry!.ValidUntil})도 지났어요." : "";
            bool onlyRunning = entry == null && d.Hits.Where(h => h.Linked).All(h => !h.Evidence.Contains("게임 폴더") && h.Evidence != "호환성 목록");
            string startup = StartupAdvice(d);
            // only unlisted services that start with Windows tie the game: closing a game or restarting cannot help
            if (startup.Length > 0 && OnlyStartupServices(d) && (entry == null || (!entry.Protected && entry.AntiCheat.Count == 0)))
                return Block($"지금 목록에 없는 안티치트 서비스가 실행 중이라 {what}{Eul(what)} 켜지 않았어요. {startup} " +
                             $"({game}의 폴더에서는 안티치트를 찾지 못했지만, 실행 중인 안티치트가 이 게임에 영향을 주지 않는다고 확인되지 않아서 보호 모드로 막아요.)");
            if (onlyRunning && startup.Length > 0)
                return Block($"지금 다른 프로그램의 안티치트({names})가 실행 중이라 {what}{Eul(what)} 켜지 않았어요. 그 안티치트를 쓰는 게임을 끈 뒤 다시 해 보세요. {startup} " +
                             $"({game}의 폴더에서는 안티치트를 찾지 못했지만, 실행 중인 안티치트가 이 게임에 영향을 주지 않는다고 확인되지 않아서 보호 모드로 막아요.)");
            if (onlyRunning)   // an unlisted game with nothing in its folder: what is known is that the anti-cheat runs
                return Block($"지금 다른 프로그램의 안티치트({names})가 실행 중이라 {what}{Eul(what)} 켜지 않았어요. 그 안티치트를 쓰는 게임을 끈 뒤 다시 해 보세요. " +
                             $"껐는데도 같으면 안티치트가 아직 남아 있는 거라 PC를 다시 시작해 주세요. ({game}의 폴더에서는 안티치트를 찾지 못했지만, 실행 중인 안티치트가 이 게임에 영향을 주지 않는다고 확인되지 않아서 보호 모드로 막아요.)");
            return Block($"{game}: 안티치트({names})가 있는 게임이에요. 정책 상태가 '{state}'이고 게임사가 {what} 사용을 공식적으로 허용한다고 확인되지 않아서 보호 모드로 막아 두었어요.{expired}");
        }

        bool notice = kind == FeatureKind.TouchesGameWindow && feature != CompatFeature.Overlay;
        string others = d.Hits.Any(h => h.OwnerGame != null)
            ? " 실행 중인 안티치트는 다른 게임(" + string.Join(", ", d.Hits.Where(h => h.OwnerGame != null).Select(h => h.OwnerGame).Distinct()) + ")의 것이라 이 게임 판단에는 넣지 않았어요."
            : "";
        if (!notice) return Allow(false, (status is { } st0 ? $"{game}: 정책 상태 '{CompatText.Korean(st0)}'. " : "") + "알려진 안티치트를 찾지 못했어요." + others);
        return Allow(true, (status is { } st
            ? $"{game}: 정책 상태 '{CompatText.Korean(st)}'. 알려진 안티치트는 찾지 못했지만 안티치트가 없다는 뜻은 아니에요. 게임 약관을 직접 확인하세요."
            : "알려진 안티치트를 찾지 못했어요. 안티치트가 없다는 뜻은 아니에요. 게임 약관을 직접 확인하세요.") + others);
    }

    /// Every feature for one target, in the pages' order (the '호환성 검사' view).
    public static IReadOnlyList<CompatDecision> DecideAll(CompatDetection d, int dbRevision) =>
        CompatText.All.Select(f => Decide(f, d, dbRevision)).ToList();

    /// One engine run: every feature it uses has to be allowed; the first block wins.
    public static CompatDecision DecideEngine(EngineRequest request, CompatDetection d, int dbRevision)
    {
        CompatDecision? allowed = null;
        foreach (var f in request.Features())
        {
            var decision = Decide(f, d, dbRevision);
            if (!decision.Allowed) return decision;
            allowed ??= decision;
        }
        return allowed ?? Decide(CompatFeature.FrameGeneration, d, dbRevision);
    }

    /// While the engine runs: stop when the run would not be allowed now (an anti-cheat appeared, the list changed,
    /// an emergency block came). Null = keep running, else the reason to show.
    public static string? RuntimeStop(EngineRequest request, CompatDetection now, int dbRevision)
    {
        var decision = DecideEngine(request, now, dbRevision);
        if (decision.Allowed) return null;
        var evidence = string.Join(", ", now.Hits.Where(h => h.Linked).Select(h => $"{h.Name} ({h.Evidence})").Take(3));
        string run = string.Join(" · ", request.Features().Select(CompatText.Korean));
        return $"{run}{Eul(run)} 바로 멈췄어요. " + (evidence.Length > 0 ? $"실행 중에 안티치트가 감지됐어요: {evidence}. " : "") +
               decision.Reason + " 게임 위의 창을 없애고, 바꿨던 커서와 게임 프레임 제한은 원래대로 돌려요.";
    }

    /// What the user can do about anti-cheat services the list does not name that start with Windows (a restart does not
    /// end them): "" when no linked sign is one.
    public static string StartupAdvice(CompatDetection d)
    {
        var services = d.Hits.Where(h => h.Linked && h.StartsWithWindows && h.Service != null).ToList();
        if (services.Count == 0) return "";
        const string unlisted = "목록에 없는 안티치트(";
        string File(AntiCheatHit h) => h.Name.StartsWith(unlisted) && h.Name.EndsWith(")") ? h.Name[unlisted.Length..^1] : h.Name;
        string list = string.Join(", ", services.Select(h => $"목록에 없는 안티치트 '{h.Service}' 서비스({File(h)})"));
        string first = services[0].Service!;
        return $"{list}{(services.Count > 1 ? "는 모두" : "는")} Windows가 켜질 때 같이 시작돼서, 게임을 끄거나 PC를 다시 시작해도 계속 실행돼요. " +
               "이 안티치트를 설치한 게임을 더 하지 않는다면 그 게임을 지우세요(보통 안티치트도 같이 지워져요). " +
               $"계속 하는 게임이라면 그 게임이나 런처 설정에서 안티치트를 끄거나, Windows '서비스' 앱(services.msc)에서 '{first}'의 시작 유형을 '수동'으로 바꾼 뒤 PC를 다시 시작해 주세요. " +
               "보통 게임을 실행하면 안티치트가 다시 켜지고, 게임이 실행되지 않으면 시작 유형을 원래대로 되돌리면 돼요.";
    }

    /// Every linked sign is an unlisted service that starts with Windows.
    public static bool OnlyStartupServices(CompatDetection d) =>
        d.Hits.Where(h => h.Linked).ToList() is { Count: > 0 } linked && linked.All(h => h.StartsWithWindows);

    /// 을 or 를 after a Korean word: by the last Hangul syllable (화면 캡처(DXGI) -> 를).
    public static string Eul(string word)
    {
        for (int i = word.Length - 1; i >= 0; i--)
        {
            char c = word[i];
            if (c >= 0xAC00 && c <= 0xD7A3) return (c - 0xAC00) % 28 != 0 ? "을" : "를";
        }
        return "을(를)";
    }

    /// The short lines for the page: what the game is and how it was found, what was found around it, the status.
    public static IReadOnlyList<string> Describe(CompatDetection d)
    {
        string who = d.Kind switch
        {
            CompatIdentity.Self => $"SystemBoost ({d.MatchedBy})",
            CompatIdentity.Launcher => $"{d.Target.ExeName} (런처: {d.LauncherName})",
            _ => (d.Target.ExeName ?? "확인 못 함") + (d.Entry != null ? $" ({d.Entry.Name}, {d.MatchedBy}로 확인)" : " (목록에 없는 게임)"),
        };
        var lines = new List<string>
        {
            "게임: " + who,
            "안티치트: " + (d.Hits.Count == 0 ? "알려진 안티치트를 찾지 못했어요"
                : string.Join(" · ", d.Hits.Select(h => $"{h.Name} ({h.Evidence})" + (h.Linked ? "" : h.OwnerGame != null ? " - 다른 게임 것이라 판단에서 뺐어요" : " - 상주형이라 이 게임과 묶지 않았어요")))),
            "정책 상태: " + (d.Entry is { } e
                ? $"{CompatText.Korean(e.Status)} · {e.Checked} 확인" + (e.ValidUntil.Length > 0 ? $" · {e.ValidUntil}까지 유효" : "") + (d.EntryExpired ? " (기간 지남: 허용이 있어도 쓰지 않아요)" : "")
                : "목록에 없는 게임"),
        };
        if (d.Emergency.Count > 0) lines.Add("긴급 차단: " + string.Join(" · ", d.Emergency.Select(x => x.Reason)));
        return lines;
    }
}
