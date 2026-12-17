using SmileStore.App.Controls;
using SmileStore.App.Views;
using SmileStore.Core.DailyClose;

namespace SmileStore.App.Forms;

// 판매박사 DB 가져오기는 별도 메뉴 없이 일정산 실행 때 자동으로 한다(DailyCloseView.EnsureLatestDb).
public enum NavKey { Home, DailyClose, DailyCloseLookup, ProductBarcode, Settings, Log, StoreCourse, MonthClose, StatsDashboard, StatsStoreRank, StatsStoreFlow, StoreAddress, StatsDriverCourse, Payroll, Expense }

/// <summary>
/// 셸 화면: 흰 사이드바(전체 메뉴) + 우측 콘텐츠 + 하단 모드 배너.
/// 메뉴는 매일 쓰는 순서대로, 가끔 쓰는 상품 바코드·설정·문제 기록은 아래 "관리"에 둔다(UI 점검 2026-12-15).
/// 예전 "준비 중(발주량 · 카드정산)" 줄과 준비 중 화면은 누를 수 없어 없앰(추후 기능은 requirement 문서로 관리).
/// </summary>
public sealed class MainForm : Form
{
    private readonly AppHost _host;
    private readonly Panel _content = new() { Dock = DockStyle.Fill, BackColor = AppStyle.PageBg, Padding = new Padding(32, 24, 32, 20) };
    private readonly Dictionary<NavKey, NavItem> _navItems = new();
    private readonly Dictionary<NavKey, UserControl> _views = new();

    // 메뉴 접기(2026-12-11) : 접으면 아이콘만 남는 좁은 줄. 접었는지는 설정에 기억해 다음에도 그대로
    private const string KeySidebarCollapsed = "sidebar_collapsed";
    private const int SideWide = 240, SideNarrow = 76;
    private readonly List<Control> _wideOnly = new();
    private readonly AntTip _navTip = new() { Align = AntdUI.TAlign.Right, InitialDelay = 400 };   // AntdUI 풍선 (2026-12-17)
    private Panel _side = null!;
    private Control _brand = null!;
    private NavItem _fold = null!;
    private bool _collapsed;
    private Action? _placeBrand;   // 로고·이름 자리 맞추기(접기·펴기)

    // 묶음 접기(2026-12-17 사용자 요청) : 업무·사무·통계·관리 이름을 누르면 그 묶음 메뉴를 접고 편다.
    // 접은 묶음 이름은 설정에 기억(쉼표로 나열). 메뉴 전체를 좁게 접었을 때는 묶음 이름이 없으므로 모든 메뉴를 보인다.
    private const string KeyClosedGroups = "sidebar_closed_groups";
    private sealed class NavGroup(string name, NavSection header, NavItem[] items)
    {
        public string Name { get; } = name;
        public NavSection Header { get; } = header;
        public NavItem[] Items { get; } = items;
        public bool Open { get; set; } = true;
    }
    private readonly List<NavGroup> _groups = new();
    private NavGroup _manageGroup = null!;
    private Panel _bottom = null!;
    private FlowLayoutPanel _list = null!;

    private sealed record MenuDef(NavKey Key, int Icon, string Caption);

    // 맨 위는 홈만. 아래 "업무" 묶음은 하루 업무 순서 : 발주서 작성을 맨 위로(2026-12-16 사용자 요청), 그다음 일정산 수행, 바로 아래 일정산 조회(2026-12-06 사용자 요청)
    private static readonly MenuDef[] Primary =
    [
        new(NavKey.Home, 0xE80F, "홈"),
    ];

    // 업무 (2026-12-17 사용자 요청) : 홈 아래 매일 하는 일 4개를 묶음 이름 "업무" 아래에 둔다
    private static readonly MenuDef[] Work =
    [
        new(NavKey.StoreCourse, 0xE719, "발주서 작성"),        // 2차 (requirement 8장)
        new(NavKey.DailyClose, 0xE9D5, "일정산 수행"),
        new(NavKey.DailyCloseLookup, 0xE721, "일정산 조회"),   // 저장된 날짜별 결과(SQLite)를 결과 화면 모양으로 보기
        new(NavKey.MonthClose, 0xE787, "월정산 수행"),          // 2026-12-11 사용자 요청 이름, 1단계 : 파트너포탈 직납 마감 내역 조회(PPOD0160)
    ];

    // 통계 (2026-12-16 사용자 요청) : 관리처럼 묶음 이름 아래에 둔다. 판매박사 전표를 읽기만 하는 화면들, 첫 화면은 종합 대시보드
    private static readonly MenuDef[] Stats =
    [
        new(NavKey.StatsDashboard, 0xE9D2, "종합 대시보드"),
        new(NavKey.StatsStoreRank, 0xE8CB, "매장 순위"),
        new(NavKey.StatsStoreFlow, 0xE8AB, "매장 흐름"),
        new(NavKey.StatsDriverCourse, 0xE806, "기사·코스"),
    ];

    // 사무 (2026-12-17 사용자 요청) : 통계와 같은 묶음 단계, 자리는 통계 위. 급여 관리·비용 관리는 아직 준비 중 화면
    private static readonly MenuDef[] Office =
    [
        new(NavKey.Payroll, 0xE8C7, "급여 관리"),
        new(NavKey.Expense, 0xE8EF, "비용 관리"),   // 2026-12-17 사용자 요청, 준비 중 화면
    ];

    // 관리 : 가끔 쓰는 것. 상품 바코드(포탈 입고 넣기용, requirement 5.8) · 설정 · 문제 기록(예전 "로그")
    private static readonly MenuDef[] Manage =
    [
        new(NavKey.ProductBarcode, 0xE8EC, "상품 바코드"),
        new(NavKey.StoreAddress, 0xE707, "매장 주소"),   // 2026-12-16 : 세븐 홈페이지 주소로 맞추기 + 직접 고치기 (requirement 8.2)
        new(NavKey.Settings, 0xE713, "설정"),
        new(NavKey.Log, 0xE8A5, "문제 기록"),   // 문제가 생기면 사무원이 화면을 사진 찍어 개발자에게 전달하는 용도
    ];

    public MainForm(AppHost host)
    {
        _host = host;
        Text = "스마일상회";
        if (AppStyle.AppIcon is { } icon) Icon = icon;
        StartPosition = FormStartPosition.CenterScreen;
        ClientSize = new Size(1160, 740);
        MinimumSize = new Size(1000, 660);
        WindowState = FormWindowState.Maximized; // 시작 시 전체 화면(최대화)
        Font = AppStyle.Body();
        BackColor = AppStyle.PageBg;

        Controls.Add(_content);
        Controls.Add(BuildSidebar());
        Controls.Add(BuildBanner());

        Load += (_, _) => NavigateTo(NavKey.Home);

        // 파트너포탈 로그인을 프로그램이 뜰 때부터 뒤에서 해 두고 쓰는 동안 유지 (2026-12-13 사용자 요청)
        // 개발 모드도 같음(포탈은 실제 포탈). 조작(마우스·키보드)을 알려 자리를 비운 동안에는 유지하지 않게 함
        Application.AddMessageFilter(new ActivityFilter(_host.Portal));
        Shown += (_, _) => _host.Portal.StartKeepWarm(TimeSpan.FromSeconds(3));
    }

    /// <summary>마우스 누름·키 누름을 PortalSession에 알린다(메시지는 그대로 통과).</summary>
    private sealed class ActivityFilter(Portal.PortalSession portal) : IMessageFilter
    {
        private const int WM_KEYDOWN = 0x0100, WM_LBUTTONDOWN = 0x0201, WM_RBUTTONDOWN = 0x0204, WM_MOUSEWHEEL = 0x020A;

        public bool PreFilterMessage(ref Message m)
        {
            if (m.Msg is WM_KEYDOWN or WM_LBUTTONDOWN or WM_RBUTTONDOWN or WM_MOUSEWHEEL) portal.NoteActivity();
            return false;
        }
    }

    private Control BuildSidebar()
    {
        var side = _side = new Panel { Dock = DockStyle.Left, Width = SideWide, BackColor = AppStyle.Sidebar };

        var list = _list = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.TopDown,
            WrapContents = false,
            BackColor = AppStyle.Sidebar,
            Padding = new Padding(0, 8, 0, 10),
            AutoScroll = true,
        };

        // 메뉴가 화면보다 길어 세로 스크롤바가 생기면 그만큼 줄 폭을 줄여 가로 스크롤바가 생기지 않게 (2026-12-17)
        list.ClientSizeChanged += (_, _) => FitListWidth();
        foreach (var d in Primary) list.Controls.Add(MakeNav(d));
        AddGroup(list, "업무", Work);
        AddGroup(list, "사무", Office);   // 사무를 통계 위에 (2026-12-17 사용자 요청)
        AddGroup(list, "통계", Stats);

        // 관리(상품 바코드·설정·문제 기록)와 메뉴 접기는 맨 아래에 붙인다
        var bottom = _bottom = new FlowLayoutPanel
        {
            Dock = DockStyle.Bottom,
            FlowDirection = FlowDirection.TopDown, WrapContents = false,
            BackColor = AppStyle.Sidebar, Padding = new Padding(0, 0, 0, 12),
        };
        _manageGroup = AddGroup(bottom, "관리", Manage);
        _fold = new NavItem { Width = SideWide - 1, Height = 44, Margin = new Padding(0, 8, 0, 0) };
        _fold.Activated += (_, _) => SetSidebarCollapsed(!_collapsed, save: true);
        bottom.Controls.Add(_fold);

        side.Controls.Add(list);
        side.Controls.Add(bottom);
        side.Controls.Add(_brand = BuildBrand());
        side.Controls.Add(new Panel { Dock = DockStyle.Right, Width = 1, BackColor = AppStyle.SidebarBorder }); // 콘텐츠와 경계선

        bool collapsed = false;
        try
        {
            collapsed = _host.Settings.Get(KeySidebarCollapsed) == "1";
            var closed = (_host.Settings.Get(KeyClosedGroups) ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            foreach (var g in _groups) g.Open = !closed.Contains(g.Name);
        }
        catch (Exception ex) { _host.Log.Warn($"메뉴 접기 설정 읽기 실패: {ex.Message}"); }
        SetSidebarCollapsed(collapsed, save: false);
        return side;
    }

    /// <summary>묶음 이름(누르면 접기·펴기) + 그 아래 메뉴들을 붙인다.</summary>
    private NavGroup AddGroup(Control parent, string name, MenuDef[] defs)
    {
        var header = SectionLabel(name);
        var items = defs.Select(MakeNav).ToArray();
        var group = new NavGroup(name, header, items);
        header.Click += (_, _) => SetGroupOpen(group, !group.Open, save: true);
        _navTip.SetToolTip(header, "누르면 이 묶음을 접거나 펴요");
        parent.Controls.Add(header);
        foreach (var item in items) parent.Controls.Add(item);
        _groups.Add(group);
        return group;
    }

    private void SetGroupOpen(NavGroup group, bool open, bool save)
    {
        group.Open = open;
        ApplyGroupVisibility();
        if (!save) return;
        _host.Log.Info($"메뉴 묶음 {(open ? "펴기" : "접기")}: {group.Name}");
        try { _host.Settings.Set(KeyClosedGroups, string.Join(",", _groups.Where(g => !g.Open).Select(g => g.Name))); }
        catch (Exception ex) { _host.Log.Warn($"메뉴 묶음 접기 설정 저장 실패: {ex.Message}"); }
    }

    /// <summary>위쪽 메뉴 줄 폭을 보이는 칸 폭(세로 스크롤바 뺀 폭)에 맞춘다.</summary>
    private void FitListWidth()
    {
        int w = _list.ClientSize.Width;
        if (w <= 0) return;
        foreach (Control c in _list.Controls)
            if (c.Width != w) c.Width = w;

    }

    private void ResetListScroll()
    {
        if (!_list.HorizontalScroll.Visible) return;
        _list.AutoScroll = false;
        _list.AutoScroll = true;
        _list.PerformLayout();
    }

    /// <summary>묶음이 접혔으면 그 메뉴를 숨긴다(메뉴 전체를 좁게 접었을 때는 모두 보임). 아래 관리 칸 높이도 맞춘다.</summary>
    private void ApplyGroupVisibility()
    {
        _side.SuspendLayout();
        foreach (var g in _groups)
        {
            foreach (var item in g.Items) item.Visible = _collapsed || g.Open;
            g.Header.Open = g.Open;   // 오른쪽 ⌄ / › (AntdUI 글자, 2026-12-17)
        }
        int manageRows = _collapsed || _manageGroup.Open ? Manage.Length : 0;
        int headerH = _collapsed ? 0 : 28 + 6 + 2;
        _bottom.Height = headerH + 44 * manageRows + 44 + 8 + 12;
        _side.ResumeLayout();
    }

    /// <summary>메뉴를 접거나 편다. 접으면 아이콘만 남고, 이름은 마우스를 올리면 보인다.</summary>
    private void SetSidebarCollapsed(bool collapsed, bool save)
    {
        _collapsed = collapsed;
        int w = collapsed ? SideNarrow : SideWide;
        _side.SuspendLayout();
        // 줄 폭을 먼저 줄이고 사이드바 폭을 바꿈(반대 순서면 넓은 줄 때문에 가로 스크롤바가 남음, 2026-12-17)
        foreach (var item in _navItems.Values.Append(_fold))
        {
            item.Width = w - 1;
            item.Compact = collapsed;
            _navTip.SetToolTip(item, collapsed ? item.Caption : null);
        }
        foreach (Control c in _list.Controls) c.Width = w - 1;
        _side.Width = w;
        foreach (var c in _wideOnly) c.Visible = !collapsed;
        ApplyGroupVisibility();
        FitListWidth();
        _fold.Glyph = Ico(collapsed ? 0xE76C : 0xE76B);
        _fold.Caption = "메뉴 접기";
        _navTip.SetToolTip(_fold, collapsed ? "메뉴 펼치기" : null);
        _fold.Invalidate();
        _placeBrand?.Invoke();
        _side.ResumeLayout();
        // 접은 뒤에도 펼친 폭이 스크롤 영역에 남아 가로 스크롤바가 생기면 스크롤을 껐다 켜서 다시 잼 (2026-12-17)
        if (IsHandleCreated) BeginInvoke(ResetListScroll); else ResetListScroll();
        if (!save) return;
        _host.Log.Info(collapsed ? "메뉴 접기" : "메뉴 펼치기");
        try { _host.Settings.Set(KeySidebarCollapsed, collapsed ? "1" : "0"); }
        catch (Exception ex) { _host.Log.Warn($"메뉴 접기 설정 저장 실패: {ex.Message}"); }
    }

    private Control BuildBrand()
    {
        // 웃는 얼굴 아이콘(프로그램 아이콘과 같은 그림, AntdUI.Avatar) + 이름(AntdUI 글자). 직접 그리던 것을 AntdUI로 (2026-12-17)
        var brand = new Panel { Dock = DockStyle.Top, Height = 78, BackColor = AppStyle.Sidebar };
        Bitmap? logoImage = null;
        try { if (AppStyle.AppIcon is { } ic) using (var big = new Icon(ic, 64, 64)) logoImage = big.ToBitmap(); }
        catch { /* 아이콘을 못 읽으면 초록 원 */ }
        brand.Disposed += (_, _) => logoImage?.Dispose();
        var logo = new AntdUI.Avatar
        {
            Size = new Size(38, 38), Round = true, Image = logoImage, BackColor = logoImage is null ? AppStyle.Pine : AppStyle.Sidebar,
        };
        var name = new AntdUI.Label
        {
            Text = "스마일상회", Font = AppStyle.Font(13.5f, true), ForeColor = AppStyle.TextPrimary, BackColor = AppStyle.Sidebar,
            TextAlign = ContentAlignment.MiddleLeft,
        };
        brand.Controls.Add(logo);
        brand.Controls.Add(name);
        void Place()
        {
            logo.Location = _collapsed ? new Point((brand.Width - 1 - 38) / 2, 20) : new Point(20, 20);
            name.Visible = !_collapsed;
            name.SetBounds(74, 0, Math.Max(10, brand.Width - 72), brand.Height);
        }
        brand.Resize += (_, _) => Place();
        _placeBrand = Place;   // 메뉴를 접고 펼 때(SetSidebarCollapsed)
        Place();
        return brand;
    }

    private NavSection SectionLabel(string text)
    {
        // 묶음 이름은 AntdUI 글자 + 오른쪽 ⌄/› (2026-12-17)
        var l = new NavSection(text)
        {
            Width = SideWide - 1,
            Height = 28,
            Margin = new Padding(0, 6, 0, 2),   // 묶음이 넷이라 위 빈칸을 줄임(2026-12-17, 1080 화면에서 다 펴도 스크롤 없게)
        };
        _wideOnly.Add(l);
        return l;
    }

    private NavItem MakeNav(MenuDef d)
    {
        var item = new NavItem
        {
            Glyph = Ico(d.Icon),
            Caption = d.Caption,
            Width = SideWide - 1,
            Height = 44,
            Margin = new Padding(0),
        };
        item.Activated += (_, _) => NavigateTo(d.Key);
        _navItems[d.Key] = item;
        return item;
    }

    public void NavigateTo(NavKey key) => NavigateTo(key, reload: true);

    /// <summary>일정산 조회 화면을 그 날짜로 연다(홈 달력의 '확인 필요'를 눌렀을 때).</summary>
    public void ShowDailyCloseLookup(DateOnly date)
    {
        NavigateTo(NavKey.DailyCloseLookup, reload: false);
        if (_views.TryGetValue(NavKey.DailyCloseLookup, out var v) && v is DailyCloseLookupView lookup)
            lookup.Open(date);
    }

    private void NavigateTo(NavKey key, bool reload)
    {
        _host.Log.Info($"화면 이동: {CaptionOf(key)}"); // 문제 생기기 전 사용자가 어떤 순서로 움직였는지 추적용(한글 메뉴 이름)
        Diagnostics.AppWatch.SetScreen(CaptionOf(key));
        if (!_views.TryGetValue(key, out var view))
        {
            try
            {
                view = CreateView(key);
            }
            catch (Exception ex)
            {
                _host.Log.Error($"화면 열기 실패: {key}", ex);
                Ui.Error(this, $"'{CaptionOf(key)}' 화면을 열지 못했어요.\n\n한 번 더 눌러 보고, 또 안 되면 [문제 기록] 화면을 사진 찍어 보내 주세요.");
                return;
            }
            view.Dock = DockStyle.Fill;
            _views[key] = view;
        }

        if (view is HomeView home) home.Refresh();
        if (view is LogView log && log.IsHandleCreated) log.Reload(); // 다시 열 때 최신 기록 반영
        if (reload && view is DailyCloseLookupView lookup) lookup.Reload();   // 그사이 일정산을 했을 수 있음
        if (reload && view is ProductBarcodeView barcode && barcode.IsHandleCreated) barcode.Reload();   // 그사이 판매박사에 바코드를 넣었을 수 있음

        _content.SuspendLayout();
        _content.Controls.Clear();
        _content.Controls.Add(view);
        _content.ResumeLayout();

        foreach (var (k, item) in _navItems)
            item.Selected = k == key;
        // 접힌 묶음의 화면으로 가면(홈 달력에서 일정산 조회 등) 그 묶음을 펴서 어디인지 보이게
        if (_navItems.TryGetValue(key, out var selected) && _groups.FirstOrDefault(g => g.Items.Contains(selected)) is { Open: false } closedGroup)
            SetGroupOpen(closedGroup, true, save: true);
    }

    private UserControl CreateView(NavKey key) => key switch
    {
        NavKey.Home => new HomeView(_host, this),
        NavKey.DailyClose => new DailyCloseView(_host, this),
        NavKey.DailyCloseLookup => new DailyCloseLookupView(_host, this),
        NavKey.ProductBarcode => new ProductBarcodeView(_host),
        NavKey.Settings => new SettingsView(_host),
        NavKey.Log => new LogView(_host),
        NavKey.StoreCourse => new StoreCourseView(_host),
        NavKey.MonthClose => new MonthCloseView(_host),
        NavKey.StatsDashboard => StatsWebView.Dashboard(_host),
        NavKey.StatsStoreRank => StatsWebView.StoreRank(_host),
        NavKey.StatsStoreFlow => StatsWebView.StoreFlow(_host),
        NavKey.StatsDriverCourse => StatsWebView.DriverCourse(_host),
        NavKey.Payroll => new PreparingView("급여 관리", "직원 급여를 관리하는 화면이에요"),
        NavKey.Expense => new PreparingView("비용 관리", "가게에서 쓴 비용을 관리하는 화면이에요"),
        NavKey.StoreAddress => new StoreAddressView(_host),
        _ => throw new ArgumentOutOfRangeException(nameof(key), key, null),
    };

    /// <summary>메뉴 키의 한글 이름(기록·안내용).</summary>
    private static string CaptionOf(NavKey key)
        => Primary.Concat(Work).Concat(Office).Concat(Stats).Concat(Manage).FirstOrDefault(d => d.Key == key)?.Caption ?? key.ToString();

    /// <summary>일정산 실행 후 결과 화면을 셸 안에 띄운다('일정산 수행으로 돌아가기'로 준비 화면 복귀).</summary>
    public void ShowDailyCloseResult(DateOnly date, DailyCloseOutput output)
    {
        _host.Log.Info($"화면 이동: 일정산 결과 ({date:yyyy-MM-dd})");
        var view = new ResultsView(_host, this, date, output) { Dock = DockStyle.Fill };
        _content.SuspendLayout();
        _content.Controls.Clear();
        _content.Controls.Add(view);
        _content.ResumeLayout();
        foreach (var (k, item) in _navItems) item.Selected = k == NavKey.DailyClose;
    }

    /// <summary>코드포인트로 Segoe MDL2 아이콘 글리프 문자열을 만든다.</summary>
    private static string Ico(int codePoint) => char.ConvertFromUtf32(codePoint);

    private Control BuildBanner()
    {
        var banner = new Label
        {
            Dock = DockStyle.Bottom,
            Height = 26,
            TextAlign = ContentAlignment.MiddleCenter,
            Font = AppStyle.Font(9f),
        };
        // 개발 모드일 때만 띠를 보여 준다(운영 모드는 평소 상태라 화면을 차지하지 않게 숨김)
        if (_host.IsDevelopment)
        {
            banner.Text = (_host.UsesDevFile ? "개발 모드 — db 폴더 파일 사용 (메인 PC 연결·가져오기 건너뜀)" : "개발 모드 — 시험 판매박사 서버 접속 중");
            banner.BackColor = AppStyle.DevBannerBg;
            banner.ForeColor = AppStyle.DevBannerText;
        }
        else
        {
            banner.Visible = false;
        }
        return banner;
    }
}
