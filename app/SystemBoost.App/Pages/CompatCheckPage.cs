// 호환성 검사 (every plan, no purchase, nothing sent). First this PC: the requirements in the code against what it has
// (Windows, CPU, GPU with its Direct3D 11 feature level, RAM, VRAM) and every feature of the plans as 사용 가능 / <plan>에서 열려요 /
// 이 PC에서 미지원 with the reason (PcSupport); no frame rates or uplift anywhere. Then the games of the compatibility list found on this PC (install
// folders under the stores' library folders, or running now: file existence and process names only) and, for each,
// what every SystemBoost feature does there and why. Below: how each feature works and why it is allowed or blocked
// in a game with an anti-cheat, and which list is in use (shipped or the signed one from the server) with its history.
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using SystemBoost.App.Services;
using SystemBoost.App.Services.GameCompat;
using System;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;

namespace SystemBoost.App.Pages;

public sealed class CompatCheckPage : UserControl
{
    private static readonly IBrush Orange = new SolidColorBrush(Color.Parse("#FF7A1A"));
    private static readonly IBrush Green = new SolidColorBrush(Color.Parse("#4CC38A"));
    private static readonly IBrush Blue = new SolidColorBrush(Color.Parse("#7AB2FF"));   // a higher plan opens it
    private static readonly IBrush Red = new SolidColorBrush(Color.Parse("#FF6369"));    // a game's anti-cheat: nothing opens it

    private readonly StackPanel _games = new() { Spacing = 12 };
    private readonly StackPanel _pc = new() { Spacing = 8 };
    private readonly TextBlock _others = Ui.Text("", "label", wrap: true);   // how to check a game the list does not have
    private readonly TextBlock _listInfo = Ui.Text("", "muted", wrap: true);
    private readonly TextBlock _history = Ui.Text("", "muted", wrap: true);
    private readonly Button _again = Ui.Button("다시 검사", "primary");
    private readonly Button _update = Ui.Button("목록 업데이트 확인", "ghost");
    private readonly StackPanel _consents = new() { Spacing = 8 };   // the protected games the user agreed to

    public CompatCheckPage()
    {
        var root = new StackPanel { Spacing = 16 };
        root.Children.Add(Ui.Header("호환성 검사",
            "구매하기 전에 이 PC에서 어떤 기능을 쓸 수 있는지, 호환성 목록의 게임 중 이 PC에 있는 게임에서 각 기능이 켜지는지와 그 이유를 보여 줘요. " +
            "무료 플랜에서도 쓸 수 있고, PC 사양과 게임 폴더, 실행 중인 프로그램 이름만 이 PC에서 확인해요. 검사한 내용은 아무 데도 보내지 않아요."));
        if (OperatingSystem.IsWindows())
        {
            var pcCard = new StackPanel { Spacing = 8 };
            pcCard.Children.Add(Ui.Text("이 PC에서 쓸 수 있는 기능", "h2"));
            foreach (var n in PcSupport.Notes) pcCard.Children.Add(Ui.Text(n, "muted", wrap: true));
            pcCard.Children.Add(_pc);
            root.Children.Add(Ui.Card(pcCard));
        }

        var top = new StackPanel { Spacing = 8 };
        top.Children.Add(Ui.Text("검사 결과", "h2"));
        top.Children.Add(Ui.Text("'켤 수 있어요'는 SystemBoost가 그 기능을 막지 않는다는 뜻이에요. 게임사가 허용한다는 뜻도, 계정 조치가 없다는 뜻도 아니에요. " +
                                 "게임사가 공식적으로 허용한다고 확인한 경우에만 '공식 허용 확인'으로 표시해요.", "muted", wrap: true));
        top.Children.Add(_others);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        buttons.Children.Add(_again);
        top.Children.Add(buttons);
        top.Children.Add(_games);
        root.Children.Add(Ui.Card(top));

        var consent = new StackPanel { Spacing = 8 };
        consent.Children.Add(Ui.Text("동의하고 쓰는 보호 게임", "h2"));
        consent.Children.Add(Ui.Text("막힌 게임 가운데 사용자가 '프레임 생성' 화면에서 직접 동의한 게임이에요. 동의는 게임마다 따로이고, 이 PC에만 저장돼요. " +
                                     "동의한 게임에서는 프레임 생성, 업스케일, 화면 캡처, FPS 표시 창, FPS 측정, 게임별 설정, 오버클럭을 켤 수 있어요. " +
                                     "철회하면 그 게임은 바로 다시 막히고, 그 게임에서 돌고 있던 프레임 생성은 몇 초 안에 멈춰요. " +
                                     "게임사가 공식적으로 제한한 게임은 약관 위반과 계정 조치 가능성을 따로 알리는 별도 동의를 해야 켜져요. 긴급 차단이 걸린 기능은 동의해도 켜지지 않아요.", "muted", wrap: true));
        consent.Children.Add(_consents);
        root.Children.Add(Ui.Card(consent));

        root.Children.Add(Ui.Card(FeatureGuide()));

        var list = new StackPanel { Spacing = 8 };
        list.Children.Add(Ui.Text("호환성 목록", "h2"));
        list.Children.Add(_listInfo);
        var ub = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        ub.Children.Add(_update);
        list.Children.Add(ub);
        list.Children.Add(Ui.Text("최근 기록", "label"));
        list.Children.Add(_history);
        root.Children.Add(Ui.Card(list));
        Content = new ScrollViewer { Content = root };

        _again.Click += async (_, _) => await Task.WhenAll(ScanAsync(), PcAsync());
        _update.Click += async (_, _) => { _update.IsEnabled = false; await CompatUpdater.CheckAsync(appStart: true); _update.IsEnabled = true; ShowList(); await ScanAsync(); };
        GameCompatGuard.DbChanged += () => Avalonia.Threading.Dispatcher.UIThread.Post(async () => { ShowList(); await ScanAsync(); });
        AttachedToVisualTree += async (_, _) => { ShowList(); ShowConsents(); await Task.WhenAll(ScanAsync(), PcAsync()); };
        GameCompatGuard.ConsentChanged += () => Avalonia.Threading.Dispatcher.UIThread.Post(ShowConsents);
    }

    private void ShowConsents()
    {
        _consents.Children.Clear();
        var list = GameCompatGuard.Consents();
        if (GameCompatGuard.ConsentOff is { } off)
            _consents.Children.Add(Ui.Text("보호 게임 동의 기능이 지금 꺼져 있어서, 아래 게임도 막혀 있어요. " + off, "label", wrap: true));
        if (list.Count == 0) { _consents.Children.Add(Ui.Text("동의한 게임이 없어요.", "muted")); return; }
        foreach (var c in list)
        {
            var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Margin = new Thickness(0, 2) };
            var text = new StackPanel { Spacing = 2 };
            text.Children.Add(Ui.Text(c.Name, "label"));
            text.Children.Add(Ui.Text($"{c.At} {(c.Restricted ? "공식 제한 게임 동의" : "동의")} · 앱 {c.AppVersion} · 호환성 목록 {c.ListRevision}판" +
                                      (c.AntiCheatLabels.Count > 0 ? $" · 안티치트 {string.Join(", ", c.AntiCheatLabels)}" : ""), "muted", wrap: true));
            row.Children.Add(text);
            var withdraw = Ui.Button("동의 철회", "ghost");
            withdraw.VerticalAlignment = VerticalAlignment.Center;
            var key = c.Game;
            withdraw.Click += (_, _) =>
            {
                var error = GameCompatGuard.WithdrawConsent(key);
                ShowConsents();
                if (error != null) _consents.Children.Insert(0, Ui.Text(error, "label", wrap: true));
            };
            Grid.SetColumn(withdraw, 1);
            row.Children.Add(withdraw);
            _consents.Children.Add(row);
        }
    }

    // ---- this PC (Windows): the requirements and the feature lines, for the plan in force
    private bool _pcBusy;

    private async Task PcAsync()
    {
        if (!OperatingSystem.IsWindows() || _pcBusy) return;
        _pcBusy = true;
        _pc.Children.Clear();
        _pc.Children.Add(Ui.Text("이 PC의 사양을 읽는 중이에요…", "muted"));
        try
        {
            var facts = await ReadFactsAsync();
            _pc.Children.Clear();
            _pc.Children.Add(Ui.Text("요구 사항", "label"));
            foreach (var r in PcSupport.Requirements(facts)) _pc.Children.Add(RequirementRow(r));
            _pc.Children.Add(Ui.Text($"예상 사용 가능 기능 · 지금 플랜: {PlanRules.Name(License.Tier)}", "label"));
            foreach (var l in PcSupport.Lines(facts, License.Tier, AmdBuild.DriverFeatures)) _pc.Children.Add(FeatureRow(l));
            _pc.Children.Add(Ui.Text("게임마다의 결과는 아래 '검사 결과'에 있어요. 목록에 없는 게임은 실행할 때 안티치트를 찾아 판단해요.", "muted", wrap: true));
        }
        catch (Exception e)
        {
            _pc.Children.Clear();
            _pc.Children.Add(Ui.Text("이 PC의 사양을 읽지 못했어요: " + e.Message, "label", wrap: true));
        }
        finally { _pcBusy = false; }
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static async Task<PcFacts> ReadFactsAsync()
    {
        var specs = await Services.PcCheck.PcSpecReader.ReadAsync();
        var v = Environment.OSVersion.Version;
        string os = v.Major >= 10 ? v.Build >= 22000 ? "Windows 11" : "Windows 10" : "Windows " + v.Major + "." + v.Minor;
        return new PcFacts(os, v.Major, v.Build, Environment.Is64BitOperatingSystem, specs.CpuName, specs.Cores, specs.Threads, specs.RamMB,
                           specs.Gpus.Select(g => new GpuFacts(g.Name, g.Vendor, g.Integrated, g.VramMB, g.FeatureLevel)).ToList(),
                           specs.Laptop, Platform.EngineAvailable, System.IO.File.Exists(BoostHelper.HelperPath));
    }

    private static Control RequirementRow(Requirement r)
    {
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("230,100,*"), Margin = new Thickness(0, 2) };
        row.Children.Add(Ui.Text(r.What, "label"));
        var met = Ui.Text(r.Met switch { true => "충족", false => "미충족", _ => "확인 못 함" }, "label");
        met.Foreground = r.Met == false ? Orange : r.Met == true ? Green : null;
        Grid.SetColumn(met, 1);
        row.Children.Add(met);
        var text = Ui.Text($"이 PC: {r.ThisPc} · 필요: {r.Needed}", "muted", wrap: true);
        Grid.SetColumn(text, 2);
        row.Children.Add(text);
        return row;
    }

    private static Control FeatureRow(SupportLine l)
    {
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("300,160,*"), Margin = new Thickness(0, 2) };
        row.Children.Add(Ui.Text($"{l.Feature} ({l.Plan})", "label", wrap: true));
        var verdict = Ui.Text(l.Word, "label");
        verdict.Foreground = l.Verdict switch { Verdict.Available => Green, Verdict.Blocked => Blue, _ => Orange };
        Grid.SetColumn(verdict, 1);
        row.Children.Add(verdict);
        var why = Ui.Text(l.Reason, "muted", wrap: true);
        Grid.SetColumn(why, 2);
        row.Children.Add(why);
        return row;
    }

    private void ShowList()
    {
        var db = GameCompatGuard.Db;
        _others.Text = CompatOverview.Of(db).OtherGamesNote();
        _listInfo.Text = db.LoadError.Length > 0
            ? "호환성 목록을 읽지 못했어요. 안티치트 감지만으로 판단해요."
            : $"{db.Revision}판 · {db.Updated} 기준 · {(GameCompatGuard.Source == "server" ? "서버에서 받은 서명된 목록" : "앱에 들어 있는 목록")} · 게임 {db.Games.Count}개 · 안티치트 {db.AntiCheats.Count}개" +
              (db.Emergency.Count > 0 ? $" · 긴급 차단 {db.Emergency.Count}건" : "") +
              (!CompatSync.CanVerify(CompatKey.PublicKeySpki) ? "" : "\n앱을 켤 때와 하루에 한 번쯤 서버에서 새 목록을 확인해요(서버에 IP 주소와 앱 버전이 보여요). 서명이 맞지 않거나 예전 목록이면 쓰지 않고, 서버에 연결하지 못해도 보호 기준은 느슨해지지 않아요.") +
              (CompatUpdater.LastLog.Length > 0 ? "\n마지막 확인: " + CompatUpdater.LastLog : "");
        var lines = GameCompatGuard.Store.ReadHistory().TakeLast(5).Reverse().Select(l =>
        {
            try
            {
                using var j = JsonDocument.Parse(l);
                var r = j.RootElement;
                return $"{r.GetProperty("at").GetString()} · {r.GetProperty("revision").GetInt32()}판 · {r.GetProperty("message").GetString()}";
            }
            catch (Exception) { return ""; }
        }).Where(x => x.Length > 0).ToList();
        _history.Text = lines.Count == 0 ? "아직 기록이 없어요" : string.Join("\n", lines);
    }

    private async Task ScanAsync()
    {
        _again.IsEnabled = false;
        _games.Children.Clear();
        _games.Children.Add(Ui.Text("확인하는 중이에요…", "muted"));
        try
        {
            var (db, found, snapRead) = await Task.Run(() =>
            {
                var d = GameCompatGuard.Db;
                var snap = GameCompatGuard.Snapshot(d);
                var f = CompatInstalled.Find(d, GameCompatGuard.LibraryRoots(), snap)
                                       .Select(g => (g, CompatInstalled.DetectFor(d, g.Entry, snap))).ToList();
                return (d, f, snap.ProcessListRead);
            });
            _games.Children.Clear();
            if (!snapRead) _games.Children.Add(Ui.Text("실행 중인 프로그램 목록을 읽지 못했어요. 보호 모드는 이때 위험한 기능을 켜지 않아요.", "label", wrap: true));
            if (found.Count == 0)
                _games.Children.Add(Ui.Text("목록에 있는 게임을 이 PC에서 찾지 못했어요. 목록에 없는 게임은 실행할 때 안티치트를 찾아 판단해요: " +
                                            "알려진 안티치트가 없으면 프레임 생성을 쓸 수 있고(처음에 한 번 안내), 있으면 막아요.", "muted", wrap: true));
            foreach (var (g, d) in found) _games.Children.Add(GameCard(db, g, d));
        }
        catch (Exception e)
        {
            _games.Children.Clear();
            _games.Children.Add(Ui.Text("검사하지 못했어요: " + e.Message, "label", wrap: true));
        }
        finally { _again.IsEnabled = true; }
    }

    private static Control GameCard(CompatDb db, InstalledGame g, CompatDetection d)
    {
        var p = new StackPanel { Spacing = 4 };
        var head = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        head.Children.Add(Ui.Text(g.Entry.Name, "label"));
        head.Children.Add(Ui.Badge(CompatText.Korean(g.Entry.Status)));
        if (g.Running) head.Children.Add(Ui.Badge("실행 중"));
        if (g.Installed) head.Children.Add(Ui.Badge("설치됨"));
        p.Children.Add(head);
        var acs = string.Join(", ", g.Entry.AntiCheat.Select(id => db.AntiCheat(id)?.Name ?? id));
        p.Children.Add(Ui.Text($"안티치트: {(acs.Length > 0 ? acs : "목록에 없음")} · 확인일 {g.Entry.Checked}" +
                               (g.Entry.ValidUntil.Length > 0 ? $" · 다음 확인 예정 {g.Entry.ValidUntil}" : "") + (d.EntryExpired ? " (기간 지남)" : ""), "muted", wrap: true));
        foreach (var dec in CompatPolicy.DecideAll(d, db.Revision))
        {
            var row = new Grid { ColumnDefinitions = new ColumnDefinitions("150,130,*"), Margin = new Thickness(0, 2) };
            row.Children.Add(Ui.Text(CompatText.Korean(dec.Feature), "label"));
            // overclocking is for the whole PC: an installed game blocks it only while it runs
            bool later = !dec.Allowed && !g.Running && CompatFeatures.KindOf(dec.Feature) == FeatureKind.PcWideTuning;
            var verdict = Ui.Text(dec.Allowed ? "켤 수 있어요" : later ? "게임 중 안 돼요" : "이 게임에서 안 돼요", "label");
            verdict.Foreground = dec.Allowed ? Green : Red;
            Grid.SetColumn(verdict, 1);
            row.Children.Add(verdict);
            var why = Ui.Text(dec.Reason, "muted", wrap: true);
            Grid.SetColumn(why, 2);
            row.Children.Add(why);
            p.Children.Add(row);
        }
        if (g.Entry.Notes.Length > 0) p.Children.Add(Ui.Text("메모: " + g.Entry.Notes, "muted", wrap: true));
        foreach (var s in g.Entry.Sources)
            p.Children.Add(Ui.Text($"근거: {s.Url} ({s.Checked} 확인{(s.Official ? ", 공식 페이지" : "")})", "muted", wrap: true));
        return Ui.Card(p);
    }

    private static Control FeatureGuide()
    {
        var p = new StackPanel { Spacing = 8 };
        p.Children.Add(Ui.Text("기능별 기준", "h2"));
        p.Children.Add(Ui.Text("게임사가 공식적으로 제한한 기능은 기본으로 막고, 그 게임에 공식 제한 게임용 동의를 따로 했을 때만 켜요. 긴급 차단이 걸린 기능은 동의와 상관없이 막아요. 아래는 안티치트가 있는 게임에서의 기본 기준이에요.", "muted", wrap: true));
        foreach (var f in CompatText.All)
        {
            var item = new StackPanel { Spacing = 2 };
            var head = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            head.Children.Add(Ui.Text(CompatText.Korean(f), "label"));
            head.Children.Add(Ui.Badge(CompatFeatures.Risky(f) ? "안티치트 게임에서 기본 차단" : "켜 둠"));
            item.Children.Add(head);
            item.Children.Add(Ui.Text(CompatFeatures.How(f), "muted", wrap: true));
            item.Children.Add(Ui.Text(CompatFeatures.Why(f), "muted", wrap: true));
            p.Children.Add(item);
        }
        return p;
    }
}
