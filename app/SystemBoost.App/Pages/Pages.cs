using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Threading;
using SystemBoost.App.Services;
using SystemBoost.App.ViewModels;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;

namespace SystemBoost.App.Pages;

// ---------------------------------------------------------------- dashboard
// An overview made only of what this PC reports now: the system and SystemBoost's own state, the protection list,
// the newest saved measurement (or an empty state), quick ways to the main pages, and the existing tiles.
// Nothing here is an example or a made-up number; what is not known says so.
public sealed class DashboardPage : UserControl
{
    public DashboardPage(FrameGenViewModel fg, IBoostBackend backend, Action<string> go)
    {
        var root = new StackPanel { Spacing = 16 };   // cards apart, as on the 프레임 생성 page
        root.Children.Add(Ui.Header("대시보드", "이 PC에서 지금 읽은 상태와 이 PC에 저장된 기록만 보여 줘요."));
        bool win = OperatingSystem.IsWindows() && backend is WindowsBoostBackend;

        // ---- row 1: system status · protection · newest measurement
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,20,*,20,*") };
        void Put(Control c, int col) { var card = Ui.Card(c); Grid.SetColumn(card, col); grid.Children.Add(card); }

        var sys = new StackPanel { Spacing = 8 };
        sys.Children.Add(Ui.Text("시스템 상태", "h2"));
        sys.Children.Add(Line("운영체제", Platform.Name));
        sys.Children.Add(Line("SystemBoost", Updater.CurrentVersion.Split('+')[0]));
        sys.Children.Add(Line("프레임 생성 엔진", Platform.EngineAvailable ? "설치됨" : "없음 (앱을 다시 설치해 주세요)"));
        if (OperatingSystem.IsWindows() && backend is WindowsBoostBackend) sys.Children.Add(new HelperStatusView());
        if (OperatingSystem.IsWindows() && backend is WindowsBoostBackend wb)
        {
            var changed = Line("SystemBoost가 바꾼 설정", "");
            sys.Children.Add(changed);
            void Count()
            {
                var n = wb.ChangedItems().Count;
                ((TextBlock)changed.Children[1]).Text = n == 0 ? "없음" : $"{n}개 · '백업 · 되돌리기'에서 되돌려요";
            }
            Count();
            wb.Changed += () => Dispatcher.UIThread.Post(Count);
        }
        Put(sys, 0);

        var prot = new StackPanel { Spacing = 8 };
        prot.Children.Add(Ui.Text("게임 호환성 보호", "h2"));
        var summary = Services.GameCompat.CompatOverview.Of(Services.GameCompat.GameCompatGuard.Db);
        prot.Children.Add(Ui.Text(summary.Line(), "label", wrap: true));
        prot.Children.Add(Ui.Text("프레임 생성과 업스케일을 켜기 전과 켜진 동안 게임과 안티치트를 확인해요. 보호 모드는 설정으로 끌 수 없고, 막힌 게임은 사용자가 그 게임 하나에 직접 동의했을 때만 켤 수 있어요(게임사가 공식적으로 제한한 게임은 별도 동의가 필요해요). " +
                                  "목록에 없는 게임이라도 안티치트가 없다는 뜻은 아니에요.", "muted", wrap: true));
        prot.Children.Add(QuickButton("호환성 검사 열기", "compat", go, "ghost"));
        Put(prot, 2);

        var meas = new StackPanel { Spacing = 8 };
        meas.Children.Add(Ui.Text("최근 측정", "h2"));
        var measBody = new StackPanel { Spacing = 6 };
        meas.Children.Add(measBody);
        void FillMeasure()
        {
            measBody.Children.Clear();
            Services.Measure.MeasureSessionInfo? last = null;
            if (OperatingSystem.IsWindows())
            {
                try { last = Services.Measure.MeasureOverview.Latest(Services.Measure.MeasureFiles.LoadAll(Services.Measure.MeasureRunner.Root)); }
                catch (Exception) { last = null; }
            }
            if (last != null)
            {
                measBody.Children.Add(Ui.Text(Services.Measure.MeasureOverview.Title(last), "label", wrap: true));
                measBody.Children.Add(Ui.Text(Services.Measure.MeasureOverview.Numbers(last), "muted", wrap: true));
                measBody.Children.Add(Ui.Text(Services.Measure.MeasureOverview.Scope, "muted", wrap: true));
                if (OperatingSystem.IsWindows()) measBody.Children.Add(QuickButton("측정 기록 보기", "measure", go, "ghost"));
                return;
            }
            if (FrameGenViewModel.Sessions.FirstOrDefault() is { } s)
            {
                measBody.Children.Add(Ui.Text("'실제 게임 측정' 기록은 아직 없어요. 마지막 프레임 생성 세션의 평균이에요:", "muted", wrap: true));
                measBody.Children.Add(Ui.Text(s.ToString(), "label", wrap: true));
                measBody.Children.Add(QuickButton("세션 기록 보기", "bench", go, "ghost"));
                return;
            }
            measBody.Children.Add(Ui.Text("아직 잰 기록이 없어요. '실제 게임 측정'에서 같은 게임 창을 프레임 생성 없이 한 번, 켜고 한 번 재면 여기에 보여요. 기록은 이 PC에만 저장돼요.", "muted", wrap: true));
            if (OperatingSystem.IsWindows()) measBody.Children.Add(QuickButton("실제 게임 측정 열기", "measure", go, "primary"));
        }
        FillMeasure();
        AttachedToVisualTree += (_, _) => FillMeasure();   // the page is kept: look again each time it is shown
        Put(meas, 4);
        root.Children.Add(grid);

        // ---- row 2: quick actions (only pages this PC has)
        var quick = new StackPanel { Spacing = 10 };
        quick.Children.Add(Ui.Text("빠른 실행", "h2"));
        var buttons = new WrapPanel { Orientation = Orientation.Horizontal };
        void Add(string text, string key) { var b = QuickButton(text, key, go, "ghost"); b.Margin = new Thickness(0, 0, 10, 6); buttons.Children.Add(b); }
        Add("프레임 생성", "fg");
        if (OperatingSystem.IsWindows()) Add("실제 게임 측정", "measure");
        if (win) Add("맞춤 추천", "pccheck");
        if (Platform.IsMac) Add("윈도우 게임", "wine");
        Add("백업 · 되돌리기", "backup");
        quick.Children.Add(buttons);
        root.Children.Add(Ui.Card(quick));

        // ---- the existing tiles
        if (OperatingSystem.IsWindows() && backend is WindowsBoostBackend) root.Children.Add(Ui.Card(PcCheckPage.Tile(go)));
        if (OperatingSystem.IsWindows() && backend is WindowsBoostBackend gpu) root.Children.Add(Ui.Card(GpuCards.Tile(gpu, go)));
        if (OperatingSystem.IsWindows()) root.Children.Add(Ui.Card(FpsOverlay.Card()));
        Content = new ScrollViewer { Content = root };
    }

    private static StackPanel Line(string label, string value)
    {
        var p = new StackPanel { Spacing = 0 };
        p.Children.Add(Ui.Text(label, "muted"));
        p.Children.Add(Ui.Text(value, "label", wrap: true));
        return p;
    }

    private static Button QuickButton(string text, string key, Action<string> go, string cls)
    {
        var b = Ui.Button(text, cls);
        b.HorizontalAlignment = HorizontalAlignment.Left;
        b.Click += (_, _) => go(key);
        return b;
    }
}

// ------------------------------------------------------------- boost pages
public sealed class BoostPage : UserControl
{
    public BoostPage(BoostCategory category, string title, IBoostBackend backend, BoostCategory? extra = null)
    {
        var root = new StackPanel { Spacing = 16 };   // cards apart, as on the 프레임 생성 page
        root.Children.Add(Ui.Header(title, backend.Connected
            ? "모든 변경은 적용 전에 자동으로 백업되고, '백업 · 되돌리기'에서 한 번에 원래대로 돌릴 수 있어요."
            : "'준비 중' 항목은 아직 켤 수 없고, 시스템을 바꾸지 않아요."));
        var status = Ui.Text("", "muted", wrap: true);
        status.Margin = new Thickness(0, 0, 0, 12);
        root.Children.Add(status);

        var list = new StackPanel();
        bool first = true;
        var toggles = new List<(ToggleSwitch sw, string id)>();
        var rows = new Dictionary<string, (Border row, ToggleSwitch sw)>();
        var features = BoostCatalog.For(category).ToList();
        if (extra is BoostCategory e) features.AddRange(BoostCatalog.For(e));
        foreach (var f in features)
        {
            var sw = new ToggleSwitch { OnContent = "", OffContent = "", Tag = "loading" };
            Avalonia.Automation.AutomationProperties.SetName(sw, f.Title);
            sw.IsCheckedChanged += async (_, _) =>
            {
                if (sw.Tag is "loading") return;  // initial state from the backend, not a user change
                if (f.Needs is { } need && sw.IsChecked == true && !License.Allowed(need))
                {
                    sw.Tag = "loading"; sw.IsChecked = false; sw.Tag = null;
                    status.Text = $"{f.Title}은(는) {License.PlanOf(need)} 기능이에요. 왼쪽 '★ 플랜'에서 열 수 있어요.";
                    return;
                }
                // overclocking and the power limit (NVIDIA and AMD): the notice first, when this card has no valid consent
                if (f.Id == "gpu.oc" && sw.IsChecked == true && OperatingSystem.IsWindows() && backend is WindowsBoostBackend oc)
                {
                    sw.IsEnabled = false;
                    bool agreed = await GpuCards.AskConsentAsync(oc, sw, status, f.Title);
                    sw.IsEnabled = true;
                    if (!agreed)
                    {
                        sw.Tag = "loading"; sw.IsChecked = false; sw.Tag = null;
                        return;
                    }
                }
                sw.IsEnabled = false;
                status.Text = $"{f.Title}: 처리하는 중…";
                string r = sw.IsChecked == true ? await backend.ApplyAsync(f.Id) : await backend.RevertAsync(f.Id);
                status.Text = $"{f.Title}: {r}";
                await Init(sw, backend, f.Id);   // a declined prompt or a failure leaves it off
                sw.IsEnabled = true;
            };
            var desc = f.Description;
            if (f.RequiresAdmin) desc = (desc.Length > 0 ? desc + " · " : "") + "관리자 권한 필요";
            if (f.NeedsReboot) desc += " · 재부팅 후 적용";
            bool ready = backend.Connected;
            var row = Ui.Row(f.Title, desc, ready ? sw : Ui.Pending(), first);
            if (f.Needs is { } plan && row.Child is Grid g && g.Children[0] is StackPanel sp && sp.Children[0] is TextBlock tb)
            {
                sp.Children.RemoveAt(0);
                var line = new StackPanel { Orientation = Orientation.Horizontal };
                line.Children.Add(tb);
                line.Children.Add(Ui.Badge(License.PlanOf(plan)));
                sp.Children.Insert(0, line);
            }
            if (!ready && row.Child is Grid pending) pending.Children[0].Opacity = 0.55;
            list.Children.Add(row);
            rows[f.Id] = (row, sw);
            first = false;
            if (ready)
            {
                _ = Init(sw, backend, f.Id);
                toggles.Add((sw, f.Id));
            }
        }
        if (Platform.IsMac && category == BoostCategory.GameBoost)
        {
            // toggles on the left half, status + heavy apps from MacSystemPanel below/right
            var card = Ui.Card(list);
            var half = new Grid { ColumnDefinitions = new ColumnDefinitions("*,20,*") };
            half.Children.Add(card);
            root.Children.Add(half);
            root.Children.Add(new MacSystemPanel { Margin = new Thickness(0, 20, 0, 0) });
        }
        else root.Children.Add(Ui.Card(list));
        if (OperatingSystem.IsWindows() && backend is WindowsBoostBackend win)
        {
            foreach (var c in BoostExtras.For(category, win, status)) root.Children.Add(c);
            if (category == BoostCategory.Gpu && backend.Connected) GpuCards.GuardSwitches(win, rows, status);   // what this card cannot do: shown off
            win.Changed += () => Dispatcher.UIThread.Post(() =>
            {
                foreach (var (sw, id) in toggles) if (sw.IsEnabled) _ = Init(sw, backend, id);
            });
        }
        if (Platform.IsWindows && category == BoostCategory.Ram) root.Children.Add(new VirtualMemoryCard());
        Content = new ScrollViewer { Content = root };
    }

    private static async System.Threading.Tasks.Task Init(ToggleSwitch sw, IBoostBackend b, string id)
    {
        var applied = await b.IsAppliedAsync(id);
        sw.Tag = "loading";
        sw.IsChecked = applied;
        sw.Tag = null;
    }
}

// ------------------------------------------------------------- benchmark
public sealed class BenchmarkPage : UserControl
{
    public BenchmarkPage()
    {
        var root = new DockPanel();
        var h = Ui.Header("벤치마크 · 기록", "프레임 생성 세션이 끝날 때마다 평균 원본/출력 FPS, 추가 지연, 늦은 프레임 수를 기록해요. 기록은 이 PC에만 저장돼요.");
        DockPanel.SetDock(h, Dock.Top);
        root.Children.Add(h);
        var list = new ListBox { ItemsSource = FrameGenViewModel.Sessions, Background = Avalonia.Media.Brushes.Transparent };
        var tip = Ui.Text("같은 게임, 같은 장면에서 끄기 / 2배 / 자동을 차례로 돌려 비교하세요. 게임 FPS 제한을 걸면 비교가 정확해져요.", "muted", wrap: true);
        tip.Margin = new Thickness(0, 0, 0, 12);
        // nothing recorded yet: say so instead of an empty box
        var empty = Ui.Text("아직 기록이 없어요. 프레임 생성을 켰다가 끄면 그 세션의 평균이 여기에 남아요.", "muted", wrap: true);
        void Empty() => empty.IsVisible = FrameGenViewModel.Sessions.Count == 0;
        Empty();
        FrameGenViewModel.Sessions.CollectionChanged += (_, _) => Dispatcher.UIThread.Post(Empty);
        var p = new DockPanel();
        DockPanel.SetDock(tip, Dock.Top);
        DockPanel.SetDock(empty, Dock.Top);
        p.Children.Add(tip);
        p.Children.Add(empty);
        p.Children.Add(list);
        root.Children.Add(Ui.Card(p));
        Content = root;
    }
}

// ------------------------------------------------------------- backup
public sealed class BackupPage : UserControl
{
    public BackupPage(IBoostBackend backend)
    {
        var root = new StackPanel();
        root.Children.Add(Ui.Header("백업 · 되돌리기", Platform.IsMac
            ? "SystemBoost가 바꾼 설정(저전력 모드, Time Machine, Spotlight)을 한 번에 원래대로 돌려요. 앱을 지우기 전에 꼭 눌러 주세요. 지운 뒤에는 SystemBoost가 되돌릴 수 없어요."
            : backend.Connected
                ? "SystemBoost가 바꾼 설정(레지스트리, 전원 계획, 드라이버 프로필)을 한 번에 원래대로 돌려요. 앱을 지우기 전에도 눌러 주세요. 가상 메모리는 'RAM 확보' 화면의 '원래대로'로 되돌려요."
                : "부스트 항목이 준비 중이라 아직 되돌릴 설정이 없어요. 가상 메모리는 'RAM 확보' 화면의 '원래대로'로 되돌려요."));
        var result = Ui.Text("", "muted", wrap: true);
        var btn = Ui.Button(backend.Connected ? "전체 되돌리기" : "준비 중", "primary");
        btn.IsEnabled = backend.Connected;
        btn.HorizontalAlignment = HorizontalAlignment.Left;
        btn.Click += async (_, _) => result.Text = await backend.RevertAllAsync();
        var p = new StackPanel { Spacing = 12 };
        if (OperatingSystem.IsWindows() && backend is WindowsBoostBackend win)
        {
            var changed = Ui.Text("", "label", wrap: true);
            // the uninstaller runs without administrator rights: it asks once, and what is refused there stays
            var admin = Ui.Text("", "label", wrap: true);
            admin.Foreground = new Avalonia.Media.SolidColorBrush(Avalonia.Media.Color.Parse("#FF7A1A"));
            void Refresh()
            {
                var items = win.ChangedItems();
                changed.Text = items.Count == 0 ? "지금 바뀐 항목이 없어요." : "지금 바뀐 항목: " + string.Join(", ", items);
                var left = win.AdminItemsLeft();
                admin.IsVisible = left.Count > 0;
                admin.Text = $"삭제 전에 '전체 되돌리기'를 눌러 주세요. 관리자 권한으로 바꾼 설정은 앱을 지울 때 한 번 묻고 되돌리는데, 그때 '아니요'를 누르면 그대로 남아요: {string.Join(", ", left)}";
            }
            Refresh();
            win.Changed += () => Dispatcher.UIThread.Post(Refresh);
            p.Children.Add(changed);
            p.Children.Add(admin);
        }
        p.Children.Add(btn);
        p.Children.Add(result);
        root.Children.Add(Ui.Card(p));
        Content = root;
    }
}

// ------------------------------------------------------------- settings
public sealed class SettingsPage : UserControl
{
    public SettingsPage(IBoostBackend backend)
    {
        var root = new StackPanel();
        root.Children.Add(Ui.Header("설정", "버전과 구성 요소 상태"));
        var list = new StackPanel();
        list.Children.Add(Ui.Row("버전", "", Ui.Text(Updater.CurrentVersion, "label"), first: true));
        list.Children.Add(Ui.Row("운영체제", "", Ui.Text(Platform.Name, "label")));
        list.Children.Add(Ui.Row("프레임 생성 엔진", Platform.EnginePath, Ui.Text(Platform.EngineAvailable ? "설치됨" : "없음", "label")));
        if (OperatingSystem.IsWindows() && backend is WindowsBoostBackend)
            list.Children.Add(Ui.Row("부스트 기능", "RAM·GPU·CPU·시스템 최적화 (sb_helper.exe)", new HelperStatusView()));
        bool portable = Platform.Portable;
        list.Children.Add(Ui.Row("설치 형태", portable ? "설정과 기록을 이 폴더에 저장해요" : "설정과 기록을 사용자 폴더에 저장해요",
                                 Ui.Text(portable ? "포터블" : "설치판", "label")));
        root.Children.Add(Ui.Card(list));
        root.Children.Add(Ui.Card(UpdateCard()));
        root.Children.Add(Ui.Card(ShortcutCard()));
        root.Children.Add(Ui.Card(UsageCard()));
        root.Children.Add(Ui.Card(LegalCard()));
        Content = new ScrollViewer { Content = root };
    }

    private static Control ShortcutCard()
    {
        var p = new StackPanel { Spacing = 10 };
        p.Children.Add(Ui.Text("바탕화면 바로 가기", "h2"));
        var status = Ui.Text("", "muted", wrap: true);
        var add = Ui.Button("바탕화면에 바로 가기 추가", "primary");
        var remove = Ui.Button("바로 가기 지우기", "ghost");
        add.HorizontalAlignment = remove.HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Left;
        void Refresh(string? error = null)
        {
            bool ours = DesktopShortcut.Ours, other = !ours && DesktopShortcut.Exists;
            add.IsVisible = !ours && !other;
            remove.IsVisible = ours;
            status.Text = error ?? (ours ? "바탕화면에 이 앱의 바로 가기가 있어요." : other ? DesktopShortcut.OtherCopy : "바탕화면에 바로 가기가 없어요.");
        }
        add.Click += (_, _) => Refresh(DesktopShortcut.Create());
        remove.Click += (_, _) => Refresh(DesktopShortcut.Remove());
        Refresh();
        p.Children.Add(status);
        p.Children.Add(add);
        p.Children.Add(remove);
        if (Platform.Portable) p.Children.Add(Ui.Text("포터블은 폴더를 옮기면 바로 가기를 지우고 다시 만들어야 해요.", "muted", wrap: true));
        return p;
    }

    private static Control UsageCard()
    {
        var p = new StackPanel { Spacing = 10 };
        p.Children.Add(Ui.Text("사용 통계", "h2"));
        var on = new CheckBox { Content = "사용 통계 보내기", IsChecked = Telemetry.Enabled };
        on.IsCheckedChanged += (_, _) => Telemetry.Enabled = on.IsChecked == true;
        p.Children.Add(on);
        bool lists = Services.GameCompat.CompatSync.CanVerify(Services.GameCompat.CompatKey.PublicKeySpki), flags = !string.IsNullOrWhiteSpace(Services.Update.FlagsKey.PublicKeySpki);
        if (lists || flags)   // what every copy asks the server for, statistics or not
            p.Children.Add(Ui.Text($"사용 통계와 별개로, 앱은 켤 때와 하루에 한 번쯤 판매자 서버에서 {(lists && flags ? "게임 호환성 목록과 기능 스위치(문제가 생긴 기능을 끄는 파일)" : lists ? "게임 호환성 목록" : "기능 스위치(문제가 생긴 기능을 끄는 파일)")}를 받아요. " +
                                   "이때 IP 주소와 앱 버전이 서버(Cloudflare)에 보여요. 키, 게임 이름, PC 사양은 보내지 않아요.", "muted", wrap: true));
        p.Children.Add(Ui.Text("앱이 켜져 있는 동안 무작위 설치 번호, 앱 버전, 운영체제, 플랜, 프레임 생성 배수, 원클릭 게임 부스트 사용 여부를 판매자 서버로 보내요. " +
                               "서버는 접속한 국가를 함께 기록하고 IP 주소는 저장하지 않아요. 키, 메일, 게임 이름, 하드웨어 정보는 보내지 않아요. 처음에는 꺼져 있고, 끄면 이 PC의 설치 번호도 지워요.", "muted", wrap: true));
        return p;
    }

    // Who made it and how (LICENSE.txt says the same; no copyright is claimed); the full texts ship next to the app.
    private static Control LegalCard()
    {
        var p = new StackPanel { Spacing = 10 };
        p.Children.Add(Ui.Text("저작권과 오픈소스 고지", "h2"));
        p.Children.Add(Ui.Text("만든 사람: Riye (라예)", "label", wrap: true));
        p.Children.Add(Ui.Text("SystemBoost에는 오픈소스 구성 요소가 들어 있어요. 각 구성 요소의 저작권은 해당 권리자에게 있고, 각자의 라이선스를 따라요.", "muted", wrap: true));
        p.Children.Add(Ui.Text(
            "Avalonia (MIT) · ANGLE (BSD-3-Clause) · SkiaSharp, HarfBuzzSharp (MIT) · MicroCom.Runtime (MIT) · " +
            "NuGet.Versioning (Apache-2.0) · Tmds.DBus.Protocol (MIT) · Velopack (MIT) · .NET 10 (MIT) · NVAPI (MIT) · " +
            "C++/WinRT (MIT) · Microsoft C/C++ runtime · " +
            "Velopack Rust crates (MIT, Apache-2.0, ISC, BSD-3-Clause, Zlib, Unicode-3.0, CDLA-Permissive-2.0) · " +
            "QR Code generator, Project Nayuki (MIT) · Roboto Light font in Avalonia (Apache-2.0)", "muted", wrap: true));
        if (AmdBuild.DriverFeatures)   // only a build with ADLX has these parts
            p.Children.Add(Ui.Text("라데온 드라이버 기능이 들어 있는 판에는 AMD ADLX SDK로 만든 부분이 있어요. 이 부분은 오픈소스가 아니고 AMD의 라이선스를 따라요. 조건은 사용권 계약 제12조의2에 있어요.", "muted", wrap: true));
        // The marks by owner, then the other names the app shows (THIRD_PARTY_NOTICES.txt has the same line).
        p.Children.Add(Ui.Text("NVIDIA, DLSS는 NVIDIA Corporation의, AMD, Radeon은 Advanced Micro Devices, Inc.의, Intel은 Intel Corporation의, Windows는 Microsoft Corporation의 상표예요. 그 밖에 나오는 회사명과 제품명(GeForce, Anti-Lag, Radeon Chill, Xbox, Discord 등)도 각 소유자의 상표이고, 호환 대상이나 판매자가 쓰는 서비스를 가리키려고만 써요. SystemBoost는 이 회사들과 제휴하거나 승인받지 않았어요.", "muted", wrap: true));
        if (Platform.IsMac)
            p.Children.Add(Ui.Text("윈도우 게임 기능은 Wine (LGPL-2.1-or-later), DXVK-macOS (zlib), MoltenVK (Apache-2.0)를 처음 쓸 때 내려받아요. Wine 소스: https://gitlab.winehq.org/wine/wine", "muted", wrap: true));
        var status = Ui.Text("전문 파일을 찾을 수 없어요. 앱을 다시 설치해 주세요.", "muted", wrap: true);
        status.IsVisible = false;
        var open = Ui.Button("라이선스 전문 보기", "ghost");
        open.Click += async (_, _) =>
        {
            var path = Path.Combine(AppContext.BaseDirectory, "THIRD_PARTY_NOTICES.txt");
            if (!File.Exists(path)) { status.IsVisible = true; return; }
            if (TopLevel.GetTopLevel(open) is Window owner) await new NoticesDialog(path).ShowDialog(owner);
        };
        var eula = Ui.Button("사용권 계약 보기", "ghost");
        eula.Click += async (_, _) =>
        {
            if (TopLevel.GetTopLevel(eula) is Window owner) await new EulaDialog(consent: false).ShowDialog(owner);
        };
        var privacyStatus = Ui.Text("", "muted", wrap: true);
        privacyStatus.IsVisible = false;
        var buttons = new WrapPanel { Orientation = Avalonia.Layout.Orientation.Horizontal };
        foreach (var b in new[] { eula, Ui.PrivacyButton(privacyStatus), open })
        {
            b.Margin = new Thickness(0, 0, 10, 6);
            buttons.Children.Add(b);
        }
        p.Children.Add(buttons);
        p.Children.Add(status);
        p.Children.Add(privacyStatus);
        return p;
    }

    // automatic updates (installer / portable / macOS builds; Steam updates itself)
    private static Control UpdateCard()
    {
        var p = new StackPanel { Spacing = 10 };
        p.Children.Add(Ui.Text("업데이트", "h2"));
        if (!Updater.Supported)
        {
            p.Children.Add(Ui.Text("이 버전은 자동 업데이트를 쓰지 않아요. 새 버전은 다운로드 페이지에서 받아 주세요.", "muted", wrap: true));
            return p;
        }
        var auto = new CheckBox { Content = "새 버전을 자동으로 확인하고 미리 받아 두기", IsChecked = Updater.AutoCheck };
        auto.IsCheckedChanged += (_, _) => Updater.AutoCheck = auto.IsChecked == true;
        p.Children.Add(auto);
        var status = Ui.Text("", "label", wrap: true);
        var notes = Ui.Text("", "muted", wrap: true);
        var row = new StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal, Spacing = 10 };
        var check = Ui.Button("지금 확인", "ghost");
        check.Click += async (_, _) => await Updater.CheckAndDownloadAsync(userAsked: true);
        var restart = Ui.Button("다시 시작해서 업데이트", "primary");
        restart.Click += (_, _) =>
        {
            if (Avalonia.Application.Current?.ApplicationLifetime is Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime d
                && d.MainWindow is MainWindow w) w.Shutdown(applyUpdateOnExit: false);
            Updater.ApplyAndRestart();
        };
        row.Children.Add(check);
        row.Children.Add(restart);
        p.Children.Add(status);
        p.Children.Add(row);
        p.Children.Add(notes);
        p.Children.Add(ChannelPanel());
        var rollback = RollbackPanel();
        p.Children.Add(rollback.panel);
        void Refresh()
        {
            rollback.refresh();
            status.Text = Updater.State switch
            {
                UpdateState.Checking => "새 버전을 확인하는 중…",
                UpdateState.UpToDate => $"최신 버전이에요 ({Updater.CurrentVersion}) · {Updater.LastCheck:HH:mm} 확인",
                UpdateState.Downloading => $"새 버전 {Updater.NewVersion} 받는 중… {Updater.Progress}%",
                UpdateState.Ready when Updater.NewIsDowngrade => $"{Updater.NewVersion}(으)로 바꿀 준비가 됐어요. 다시 시작하거나 앱을 끌 때 적용돼요.",
                UpdateState.Ready => $"새 버전 {Updater.NewVersion}이 준비됐어요. 다시 시작하거나 앱을 끌 때 적용돼요.",
                UpdateState.Failed => Updater.Error ?? "업데이트를 확인하지 못했어요",
                _ => $"현재 버전 {Updater.CurrentVersion}",
            };
            check.IsEnabled = Updater.State is not (UpdateState.Checking or UpdateState.Downloading);
            restart.IsVisible = Updater.State == UpdateState.Ready;
            notes.Text = string.IsNullOrWhiteSpace(Updater.ReleaseNotes) ? "" : "바뀐 점\n" + Updater.ReleaseNotes.Trim();
            notes.IsVisible = notes.Text.Length > 0;
        }
        Updater.Changed += Refresh;
        Services.Update.RemoteSwitches.Changed += () => Avalonia.Threading.Dispatcher.UIThread.Post(Refresh);
        Refresh();
        return p;
    }

    // 업데이트 채널: 안정판 (default, what every earlier version read), 베타, 개발판 (Services/Update/Pure/UpdateChannels.cs)
    private static Control ChannelPanel()
    {
        var p = new StackPanel { Spacing = 6, Margin = new Thickness(0, 6, 0, 0) };
        var chans = new[] { Services.Update.UpdateChannel.Stable, Services.Update.UpdateChannel.Beta, Services.Update.UpdateChannel.Dev };
        var box = new ComboBox { ItemsSource = chans.Select(c => Services.Update.UpdateChannels.Label(c) + (c == Services.Update.UpdateChannel.Stable ? " (기본)" : "")).ToArray(), Width = 160 };
        box.SelectedIndex = Array.IndexOf(chans, Updater.Channel);
        var explain = Ui.Text("", "muted", wrap: true);
        var now = Ui.Button("지금 되돌리기", "ghost");
        p.Children.Add(Ui.Row("업데이트 채널", "베타와 개발판은 안정판보다 먼저 나오는 시험판이에요", box, first: true));
        p.Children.Add(explain);
        p.Children.Add(now);
        void Show()
        {
            var to = chans[Math.Max(0, box.SelectedIndex)];
            var plan = Services.Update.UpdateChannels.PlanSwitch(Updater.CurrentVersion, to);
            explain.Text = plan.Explain;
            now.IsVisible = plan.CanDowngradeNow;
        }
        box.SelectionChanged += (_, _) =>
        {
            if (box.SelectedIndex < 0) return;
            Updater.SetChannel(chans[box.SelectedIndex], downgradeNow: false);
            Show();
        };
        now.Click += async (_, _) =>
        {
            Updater.SetChannel(chans[Math.Max(0, box.SelectedIndex)], downgradeNow: true);
            now.IsVisible = false;
            explain.Text = "그 채널의 최신 버전을 받는 중이에요. 준비되면 위에 알려 드려요.";
            await Updater.CheckAndDownloadAsync(userAsked: true);
        };
        Show();
        return p;
    }

    // 이전 버전으로 되돌리기: the version kept before the last update, a version the seller switched off (remote switch
    // with rollbackTo), or the one that ran before. Settings and records stay.
    private static (Control panel, Action refresh) RollbackPanel()
    {
        var p = new StackPanel { Spacing = 6, Margin = new Thickness(0, 6, 0, 0) };
        var info = Ui.Text("", "muted", wrap: true);
        var go = Ui.Button("", "ghost");
        var confirm = Ui.Button("되돌리고 다시 시작", "primary");
        var skip = Ui.Button("건너뛴 버전 다시 받기", "ghost");
        confirm.IsVisible = false;
        var row = new WrapPanel { Orientation = Avalonia.Layout.Orientation.Horizontal };
        foreach (var b in new[] { go, confirm, skip }) { b.Margin = new Thickness(0, 0, 10, 6); row.Children.Add(b); }
        p.Children.Add(info);
        p.Children.Add(row);
        string? target = null;
        void Refresh()
        {
            target = Updater.RollbackTarget();
            var view = Services.Update.RemoteSwitches.View;
            var lines = new List<string>();
            if (view.AppBlocked != null) lines.Add("판매자 안내: " + view.AppBlocked);
            foreach (var (f, m) in view.Off)
                if (f != Services.Update.RemoteFeature.App) lines.Add($"{Services.Update.RemoteFeature.Label(f)} 꺼짐: {m}");
            var prefs = Updater.Prefs;
            if (prefs.SkipVersion != null) lines.Add($"{prefs.SkipVersion}(으)로는 자동으로 다시 업데이트하지 않아요" + (prefs.SkipReason is { } r ? $" ({r})" : "") + ".");
            if (target != null) lines.Add($"문제가 있으면 이전 버전 {target}(으)로 되돌릴 수 있어요. 설정과 기록은 그대로 남아요. " + Updater.RollbackEffect(target));
            info.Text = string.Join("\n", lines);
            info.IsVisible = lines.Count > 0;
            go.Content = target == null ? "" : $"{target}(으)로 되돌리기";
            go.IsVisible = target != null && Updater.Supported;
            skip.IsVisible = prefs.SkipVersion != null;
        }
        go.Click += (_, _) => { confirm.IsVisible = true; };
        confirm.Click += async (_, _) =>
        {
            if (target == null) return;
            confirm.IsEnabled = go.IsEnabled = false;
            info.Text = $"{target}을(를) 준비하는 중이에요…";
            if (Avalonia.Application.Current?.ApplicationLifetime is Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime d
                && d.MainWindow is MainWindow w)
            {
                var err = await Updater.RollbackAsync(target, "설정에서 되돌리기", pct => Avalonia.Threading.Dispatcher.UIThread.Post(() => info.Text = $"{target} 받는 중… {pct}%"),
                                                      beforeRestart: () => w.Shutdown(applyUpdateOnExit: false));
                if (err != null) { info.Text = err; confirm.IsEnabled = go.IsEnabled = true; }
            }
        };
        skip.Click += (_, _) => { Updater.ClearSkip(); Refresh(); };
        Refresh();
        return (p, Refresh);
    }
}
