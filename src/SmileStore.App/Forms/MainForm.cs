using SmileStore.App.Controls;
using SmileStore.App.Views;
using SmileStore.Core.DailyClose;

namespace SmileStore.App.Forms;

// 판매박사 DB 가져오기는 별도 메뉴 없이 일정산 실행 때 자동으로 한다(DailyCloseView.EnsureLatestDb).
public enum NavKey { Home, DailyClose, DailyCloseLookup, ProductBarcode, Settings, Log, StoreCourse, OrderQty, MonthClose, CardClose }

/// <summary>
/// 셸 화면: 다크 사이드바(전체 메뉴) + 우측 콘텐츠 + 하단 모드 배너.
/// 1차 기능은 동작하고, 추후 모듈은 누르면 "준비 중" 화면을 보여 준다.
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
    private readonly ToolTip _navTip = new();
    private Panel _side = null!;
    private Control _brand = null!;
    private NavItem _fold = null!;
    private bool _collapsed;

    private sealed record MenuDef(NavKey Key, int Icon, string Caption, bool ComingSoon, string Desc = "");

    private static readonly MenuDef[] Primary =
    [
        new(NavKey.Home, 0xE80F, "홈", false),
        new(NavKey.DailyClose, 0xE9D5, "일정산 수행", false),
        new(NavKey.DailyCloseLookup, 0xE721, "일정산 조회", false),   // 저장된 날짜별 결과(SQLite)를 결과 화면 모양으로 보기
        new(NavKey.MonthClose, 0xE787, "월정산 수행", false,           // 2026-12-11 1단계 : 파트너포탈 직납 마감 내역 조회(PPOD0160)
            "월 단위 정산 : 1단계로 파트너포탈 직납 마감 내역을 보여 줘요."),
        new(NavKey.ProductBarcode, 0xE8EC, "상품 바코드", false),    // 세븐 포탈 입고 입력용 판매박사 상품 ↔ 세븐 바코드 (requirement 5.8)
        new(NavKey.StoreCourse, 0xE719, "발주서 작성", false), // 2차 (requirement 8장)
    ];

    // 설정은 메뉴 맨 아래(추후 기능 다음)에 둔다
    private static readonly MenuDef SettingsMenu = new(NavKey.Settings, 0xE713, "설정", false);

    // 로그 보기: 문제가 생기면 사무원이 화면을 사진 찍어 개발자에게 전달하는 용도(설정 바로 아래)
    private static readonly MenuDef LogMenu = new(NavKey.Log, 0xE8A5, "로그", false);

    private static readonly MenuDef[] Future =
    [
        new(NavKey.OrderQty, 0xE710, "발주량 입력 / 추천", true,
            "매장×품목 발주량을 입력하고, 지난 배송을 바탕으로 추천값을 제안합니다."),
        new(NavKey.CardClose, 0xE8C7, "카드정산", true,
            "카드사별 대사와 차이를 확인합니다. 업무 정의 확정 후 제공됩니다."),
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

        var list = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.TopDown,
            WrapContents = false,
            BackColor = AppStyle.Sidebar,
            Padding = new Padding(0, 8, 0, 10),
            AutoScroll = true,
        };

        // 지금 쓰는 메뉴만 위에 두고, 추후 기능은 '준비 중' 한 줄로만 알린다(누를 수 없음)
        foreach (var d in Primary) list.Controls.Add(MakeNav(d));
        list.Controls.Add(SectionLabel("준비 중"));
        var future = new Label
        {
            Text = string.Join(" · ", Future.Select(f => f.Caption.Split(' ')[0])),
            AutoSize = false, Width = 239, Height = 26,
            Font = AppStyle.Font(10f), ForeColor = AppStyle.SidebarSection,
            Padding = new Padding(26, 0, 0, 0), Margin = new Padding(0),
            TextAlign = ContentAlignment.MiddleLeft,
        };
        _wideOnly.Add(future);
        list.Controls.Add(future);

        // 관리(설정·로그)와 메뉴 접기는 맨 아래에 붙인다
        var bottom = new FlowLayoutPanel
        {
            Dock = DockStyle.Bottom, Height = 30 + 12 + 44 * 3 + 8 + 12,
            FlowDirection = FlowDirection.TopDown, WrapContents = false,
            BackColor = AppStyle.Sidebar, Padding = new Padding(0, 0, 0, 12),
        };
        bottom.Controls.Add(SectionLabel("관리"));
        bottom.Controls.Add(MakeNav(SettingsMenu));
        bottom.Controls.Add(MakeNav(LogMenu));
        _fold = new NavItem { Width = 239, Height = 44, Margin = new Padding(0, 8, 0, 0) };
        _fold.Activated += (_, _) => SetSidebarCollapsed(!_collapsed, save: true);
        bottom.Controls.Add(_fold);

        side.Controls.Add(list);
        side.Controls.Add(bottom);
        side.Controls.Add(_brand = BuildBrand());
        side.Controls.Add(new Panel { Dock = DockStyle.Right, Width = 1, BackColor = AppStyle.SidebarBorder }); // 콘텐츠와 경계선

        bool collapsed = false;
        try { collapsed = _host.Settings.Get(KeySidebarCollapsed) == "1"; }
        catch (Exception ex) { _host.Log.Warn($"메뉴 접기 설정 읽기 실패: {ex.Message}"); }
        SetSidebarCollapsed(collapsed, save: false);
        return side;
    }

    /// <summary>메뉴를 접거나 편다. 접으면 아이콘만 남고, 이름은 마우스를 올리면 보인다.</summary>
    private void SetSidebarCollapsed(bool collapsed, bool save)
    {
        _collapsed = collapsed;
        int w = collapsed ? SideNarrow : SideWide;
        _side.SuspendLayout();
        _side.Width = w;
        foreach (var item in _navItems.Values.Append(_fold))
        {
            item.Width = w - 1;
            item.Compact = collapsed;
            _navTip.SetToolTip(item, collapsed ? item.Caption : null);
        }
        foreach (var c in _wideOnly) c.Visible = !collapsed;
        _fold.Glyph = Ico(collapsed ? 0xE76C : 0xE76B);
        _fold.Caption = "메뉴 접기";
        _navTip.SetToolTip(_fold, collapsed ? "메뉴 펼치기" : null);
        _fold.Invalidate();
        _brand.Invalidate();
        _side.ResumeLayout();
        if (!save) return;
        _host.Log.Info(collapsed ? "메뉴 접기" : "메뉴 펼치기");
        try { _host.Settings.Set(KeySidebarCollapsed, collapsed ? "1" : "0"); }
        catch (Exception ex) { _host.Log.Warn($"메뉴 접기 설정 저장 실패: {ex.Message}"); }
    }

    private Control BuildBrand()
    {
        // 웃는 얼굴 아이콘(프로그램 아이콘과 같은 그림) + 이름(세로 가운데)
        var brand = new Panel { Dock = DockStyle.Top, Height = 78, BackColor = AppStyle.Sidebar };
        Bitmap? logoImage = null;
        try { if (AppStyle.AppIcon is { } ic) using (var big = new Icon(ic, 64, 64)) logoImage = big.ToBitmap(); }
        catch { /* 아이콘을 못 읽으면 아래에서 원만 그린다 */ }
        brand.Disposed += (_, _) => logoImage?.Dispose();
        brand.Paint += (_, e) =>
        {
            var g = e.Graphics;
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
            var logo = _collapsed ? new Rectangle((brand.Width - 1 - 38) / 2, 20, 38, 38) : new Rectangle(20, 20, 38, 38);
            if (logoImage is not null) g.DrawImage(logoImage, logo);
            else using (var b = new SolidBrush(AppStyle.Pine)) g.FillEllipse(b, logo);
            if (_collapsed) return;
            TextRenderer.DrawText(g, "스마일상회", AppStyle.Font(13.5f, true), new Rectangle(68, 0, brand.Width - 72, brand.Height),
                AppStyle.TextPrimary, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine);
        };
        return brand;
    }

    private Label SectionLabel(string text)
    {
        var l = NewSectionLabel(text);
        _wideOnly.Add(l);
        return l;
    }

    private static Label NewSectionLabel(string text) => new()
    {
        Text = text,
        Font = AppStyle.Font(9f, true),
        ForeColor = AppStyle.SidebarSection,
        AutoSize = false,
        Width = 239,
        Height = 30,
        TextAlign = ContentAlignment.BottomLeft,
        Padding = new Padding(26, 0, 0, 4),
        Margin = new Padding(0, 12, 0, 2),
    };

    private NavItem MakeNav(MenuDef d)
    {
        var item = new NavItem
        {
            Glyph = Ico(d.Icon),
            Caption = d.Caption,
            ComingSoon = d.ComingSoon,
            Width = 239,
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
        _host.Log.Info($"화면 이동: {key}"); // 문제 생기기 전 사용자가 어떤 순서로 움직였는지 추적용
        if (!_views.TryGetValue(key, out var view))
        {
            try
            {
                view = CreateView(key);
            }
            catch (Exception ex)
            {
                _host.Log.Error($"화면 열기 실패: {key}", ex);
                Ui.Error(this, $"화면을 여는 중 문제가 발생했습니다.\n\n{ex.Message}");
                return;
            }
            view.Dock = DockStyle.Fill;
            _views[key] = view;
        }

        if (view is HomeView home) home.Refresh();
        if (view is LogView log && log.IsHandleCreated) log.Reload(); // 다시 열 때 최신 기록 반영
        if (reload && view is DailyCloseLookupView lookup) lookup.Reload();   // 그사이 일정산을 했을 수 있음

        _content.SuspendLayout();
        _content.Controls.Clear();
        _content.Controls.Add(view);
        _content.ResumeLayout();

        foreach (var (k, item) in _navItems)
            item.Selected = k == key;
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
        _ => ComingSoon(key),
    };

    /// <summary>결과 화면의 [지금 자료로 다시 맞춰 보기] : 일정산 수행 화면으로 가서 그 기준 출고일로 다시 실행한다(끝나면 결과 화면으로 돌아옴).</summary>
    public void RerunDailyClose(DateOnly baseDate)
    {
        _host.Log.Info($"결과 화면에서 다시 맞춰 보기: 기준 출고일 {baseDate:yyyy-MM-dd}");
        NavigateTo(NavKey.DailyClose);
        if (_views.TryGetValue(NavKey.DailyClose, out var v) && v is DailyCloseView dc)
            BeginInvoke(() => dc.RunAgain(baseDate));   // 화면이 그려진 뒤 실행
    }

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

    private static ComingSoonView ComingSoon(NavKey key)
    {
        var d = Primary.Concat(Future).First(f => f.Key == key);
        return new ComingSoonView(Ico(d.Icon), d.Caption, d.Desc);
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
