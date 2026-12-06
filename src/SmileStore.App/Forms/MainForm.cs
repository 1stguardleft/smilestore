using SmileStore.App.Controls;
using SmileStore.App.Views;
using SmileStore.Core.DailyClose;

namespace SmileStore.App.Forms;

// 판매박사 DB 가져오기는 별도 메뉴 없이 일정산 실행 때 자동으로 한다(DailyCloseView.EnsureLatestDb).
public enum NavKey { Home, DailyClose, Settings, Log, StoreCourse, OrderQty, MonthClose, CardClose }

/// <summary>
/// 셸 화면: 다크 사이드바(전체 메뉴) + 우측 콘텐츠 + 하단 모드 배너.
/// 1차 기능은 동작하고, 추후 모듈은 누르면 "준비 중" 화면을 보여 준다.
/// </summary>
public sealed class MainForm : Form
{
    private readonly AppHost _host;
    private readonly Panel _content = new() { Dock = DockStyle.Fill, BackColor = AppStyle.PageBg, Padding = new Padding(28, 22, 28, 18) };
    private readonly Dictionary<NavKey, NavItem> _navItems = new();
    private readonly Dictionary<NavKey, UserControl> _views = new();

    private sealed record MenuDef(NavKey Key, int Icon, string Caption, bool ComingSoon, string Desc = "");

    private static readonly MenuDef[] Primary =
    [
        new(NavKey.Home, 0xE80F, "홈", false),
        new(NavKey.DailyClose, 0xE9D5, "일정산", false),
    ];

    // 설정은 메뉴 맨 아래(추후 기능 다음)에 둔다
    private static readonly MenuDef SettingsMenu = new(NavKey.Settings, 0xE713, "설정", false);

    // 로그 보기: 문제가 생기면 사무원이 화면을 사진 찍어 개발자에게 전달하는 용도(설정 바로 아래)
    private static readonly MenuDef LogMenu = new(NavKey.Log, 0xE8A5, "로그", false);

    private static readonly MenuDef[] Future =
    [
        new(NavKey.StoreCourse, 0xE719, "매장·코스 / 발주서", true,
            "요일·배송기사별 코스와 매장·품목을 관리하고 발주서를 엑셀로 출력합니다."),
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
        Text = "스마일상회 사무 업무";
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
            Padding = new Padding(0, 10, 0, 10),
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
        var brand = new Panel { Dock = DockStyle.Top, Height = 76, BackColor = AppStyle.SidebarBrand };
        brand.Controls.Add(new Label
        {
            Text = "스마일상회",
            Font = AppStyle.Font(15f, true),
            ForeColor = AppStyle.SidebarText,
            AutoSize = false,
            Dock = DockStyle.Fill,
            TextAlign = ContentAlignment.MiddleCenter,
            Padding = new Padding(0, 10, 0, 0),
        });
        brand.Controls.Add(new Label
        {
            Text = "사무 업무",
            Font = AppStyle.Small(),
            ForeColor = AppStyle.SidebarDim,
            AutoSize = false,
            Dock = DockStyle.Bottom,
            Height = 22,
            TextAlign = ContentAlignment.MiddleCenter,
        });
        return brand;
    }

    private Label SectionLabel(string text) => new()
    {
        Text = text,
        Font = AppStyle.Font(8.5f, true),
        ForeColor = AppStyle.SidebarDim,
        AutoSize = false,
        Width = 240,
        Height = 30,
        TextAlign = ContentAlignment.BottomLeft,
        Padding = new Padding(18, 0, 0, 4),
        Margin = new Padding(0, 6, 0, 2),
    };

    private NavItem MakeNav(MenuDef d)
    {
        var item = new NavItem
        {
            Glyph = Ico(d.Icon),
            Caption = d.Caption,
            ComingSoon = d.ComingSoon,
            Width = 240,
            Height = 46,
            Margin = new Padding(0),
        };
        item.Activated += (_, _) => NavigateTo(d.Key);
        _navItems[d.Key] = item;
        return item;
    }

    public void NavigateTo(NavKey key)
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
        NavKey.Settings => new SettingsView(_host),
        NavKey.Log => new LogView(_host),
        _ => ComingSoon(key),
    };

    /// <summary>일정산 실행 후 결과 화면을 셸 안에 띄운다('일정산으로 돌아가기'로 준비 화면 복귀).</summary>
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
            Height = 30,
            TextAlign = ContentAlignment.MiddleCenter,
            Font = AppStyle.Font(9.5f, true),
        };
        if (_host.IsDevelopment)
        {
            banner.Text = "개발 모드 — db 폴더 파일 사용 (메인 PC 연결·가져오기·최신 DB 확인 건너뜀)";
            banner.BackColor = AppStyle.DevBannerBg;
            banner.ForeColor = AppStyle.DevBannerText;
        }
        else
        {
            banner.Text = "운영 모드";
            banner.BackColor = AppStyle.ProdBannerBg;
            banner.ForeColor = AppStyle.ProdBannerText;
        }
        return banner;
    }
}
