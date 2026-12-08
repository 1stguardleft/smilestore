using SmileStore.App.Controls;
using SmileStore.App.Views;
using SmileStore.Core.DailyClose;

namespace SmileStore.App.Forms;

// 판매박사 DB 가져오기는 별도 메뉴 없이 일정산 실행 때 자동으로 한다(DailyCloseView.EnsureLatestDb).
public enum NavKey { Home, DailyClose, DailyCloseLookup, Settings, Log, StoreCourse, OrderQty, MonthClose, CardClose }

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

    private sealed record MenuDef(NavKey Key, int Icon, string Caption, bool ComingSoon, string Desc = "");

    private static readonly MenuDef[] Primary =
    [
        new(NavKey.Home, 0xE80F, "홈", false),
        new(NavKey.DailyClose, 0xE9D5, "일정산 수행", false),
        new(NavKey.DailyCloseLookup, 0xE721, "일정산 조회", false),   // 날짜별 결과 엑셀을 결과 화면 모양으로 보기
        new(NavKey.StoreCourse, 0xE719, "매장·코스 / 발주서", false), // 2차 (requirement 8장)
    ];

    // 설정은 메뉴 맨 아래(추후 기능 다음)에 둔다
    private static readonly MenuDef SettingsMenu = new(NavKey.Settings, 0xE713, "설정", false);

    // 로그 보기: 문제가 생기면 사무원이 화면을 사진 찍어 개발자에게 전달하는 용도(설정 바로 아래)
    private static readonly MenuDef LogMenu = new(NavKey.Log, 0xE8A5, "로그", false);

    private static readonly MenuDef[] Future =
    [
        new(NavKey.OrderQty, 0xE710, "발주량 입력 / 추천", true,
            "매장×품목 발주량을 입력하고, 지난 배송을 바탕으로 추천값을 제안합니다."),
        new(NavKey.MonthClose, 0xE787, "월정산", true,
            "월 단위 정산 요약과 결과 엑셀을 제공합니다."),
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
    }

    private Control BuildSidebar()
    {
        var side = new Panel { Dock = DockStyle.Left, Width = 240, BackColor = AppStyle.Sidebar };

        var list = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.TopDown,
            WrapContents = false,
            BackColor = AppStyle.Sidebar,
            Padding = new Padding(0, 4, 0, 10),
            AutoScroll = true,
        };

        list.Controls.Add(SectionLabel("메뉴"));
        foreach (var d in Primary) list.Controls.Add(MakeNav(d));
        list.Controls.Add(SectionLabel("추후 기능"));
        foreach (var d in Future) list.Controls.Add(MakeNav(d));
        list.Controls.Add(SectionLabel("관리"));
        list.Controls.Add(MakeNav(SettingsMenu));
        list.Controls.Add(MakeNav(LogMenu));

        side.Controls.Add(list);
        side.Controls.Add(BuildBrand());
        return side;
    }

    private Control BuildBrand()
    {
        // 웃는 얼굴 아이콘(프로그램 아이콘과 같은 그림) + 이름(세로 가운데)
        var brand = new Panel { Dock = DockStyle.Top, Height = 78, BackColor = AppStyle.SidebarBrand };
        Bitmap? logoImage = null;
        try { if (AppStyle.AppIcon is { } ic) using (var big = new Icon(ic, 64, 64)) logoImage = big.ToBitmap(); }
        catch { /* 아이콘을 못 읽으면 아래에서 원만 그린다 */ }
        brand.Disposed += (_, _) => logoImage?.Dispose();
        brand.Paint += (_, e) =>
        {
            var g = e.Graphics;
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
            var logo = new Rectangle(20, 20, 38, 38);
            if (logoImage is not null) g.DrawImage(logoImage, logo);
            else using (var b = new SolidBrush(AppStyle.Pine)) g.FillEllipse(b, logo);
            TextRenderer.DrawText(g, "스마일상회", AppStyle.Font(13f, true), new Rectangle(68, 0, brand.Width - 72, brand.Height),
                AppStyle.SidebarText, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine);
            using var line = new Pen(Color.FromArgb(0x2A, 0x33, 0x44));
            g.DrawLine(line, 18, brand.Height - 1, brand.Width - 18, brand.Height - 1);
        };
        return brand;
    }

    private Label SectionLabel(string text) => new()
    {
        Text = text,
        Font = AppStyle.Font(8.5f, true),
        ForeColor = AppStyle.SidebarSection,
        AutoSize = false,
        Width = 240,
        Height = 30,
        TextAlign = ContentAlignment.BottomLeft,
        Padding = new Padding(24, 0, 0, 4),
        Margin = new Padding(0, 10, 0, 2),
    };

    private NavItem MakeNav(MenuDef d)
    {
        var item = new NavItem
        {
            Glyph = Ico(d.Icon),
            // 추후 기능은 짧은 이름만(예: 발주량 입력 / 추천 → 발주량), 지금 쓰는 메뉴는 이름 그대로
            Caption = d.ComingSoon ? d.Caption.Split(' ')[0] : d.Caption,
            ComingSoon = d.ComingSoon,
            Width = 240,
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
        NavKey.Settings => new SettingsView(_host),
        NavKey.Log => new LogView(_host),
        NavKey.StoreCourse => new StoreCourseView(_host),
        _ => ComingSoon(key),
    };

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
        var d = Future.First(f => f.Key == key);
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
            banner.Text = "개발 모드 — db 폴더 파일 사용 (메인 PC 연결·가져오기·최신 DB 확인 건너뜀)";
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
