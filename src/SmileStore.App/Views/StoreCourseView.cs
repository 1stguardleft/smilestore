using SmileStore.App.Controls;
using SmileStore.App.Forms;
using SmileStore.Core.Course;
using SmileStore.Core.Firebird;
using SmileStore.Core.Storage;

namespace SmileStore.App.Views;

/// <summary>
/// 발주서 작성 화면 (메뉴명 2026-12-13 변경, 예전 "매장·코스 / 발주서") (requirement 8장, plan 6.4). [코스] [품목] 탭.
/// 매장 정보는 이 PC의 판매박사 DB에서 읽고(읽기만), 필요하면 메인 PC에서 최신 DB를 가져온다.
/// 코스·품목·표시 이름은 고칠 때마다 바로 프로그램 DB에 저장한다.
/// </summary>
public sealed class StoreCourseView : UserControl
{
    private readonly AppHost _host;
    private readonly CourseRepository _repo;

    private readonly Label _sourceInfo = new() { AutoSize = true, Font = AppStyle.Font(9.5f), ForeColor = AppStyle.TextSecondary, Anchor = AnchorStyles.Right, Margin = new Padding(0, 0, 12, 0) };
    private readonly AntdUI.Button _pull = AppStyle.SecondaryButton("판매박사 자료 다시 읽기");
    private readonly Panel _body = new() { Dock = DockStyle.Fill, Margin = new Padding(0) };
    // 탭 줄 : AntdUI.Segmented 밑줄 모양 (2026-12-17, 예전 UnderlineTab)
    private readonly AntdUI.Segmented _tabs = new();
    private static readonly string[] TabKeys = ["print", "course", "item"];
    private string _tab = "print";

    private CourseCatalog? _catalog;
    private CoursePanel? _coursePanel;
    private ItemPanel? _itemPanel;
    private OrderPrintPanel? _printPanel;
    private OrderFillPanel? _fillPanel;
    private TableLayoutPanel _root = null!;
    private const int HeadHeight = 84;
    private bool _loading;

    public StoreCourseView(AppHost host)
    {
        _host = host;
        _repo = new CourseRepository(host.Db);
        BackColor = AppStyle.PageBg;
        Build();
        Load += async (_, _) => await LoadSourceAsync(pullFirst: false);
    }

    private void Build()
    {
        // 제목(+자료 상태·가져오기) → 밑줄 탭 → 내용 (UI 정리안 2026-12-11)
        var root = _root = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3, BackColor = AppStyle.PageBg };
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, HeadHeight));   // 제목 + 자료 상태
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 64));   // 탭
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));   // 내용

        var head = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 3, RowCount = 1, Margin = new Padding(0) };
        head.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        head.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));          // 제목 (줄어들지 않음)
        head.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));     // 빈칸
        head.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));          // 가져오기 버튼 + 그 아래 자료 상태
        // 공통 머리 : 큰 제목 → 그 아래 한 줄 설명 (UI 점검 2026-12-15)
        var titleBox = AppStyle.PageHead("발주서 작성", "세븐일레븐·개인편의점 매장의 배송 코스와 발주서를 관리해요");
        titleBox.Anchor = AnchorStyles.Left; titleBox.Margin = new Padding(0);
        _pull.Height = 42; AppStyle.FitWidth(_pull, 48); _pull.Anchor = AnchorStyles.Right; _pull.Margin = new Padding(0, 0, 0, 4);
        _pull.Click += async (_, _) => await LoadSourceAsync(pullFirst: true);
        head.Controls.Add(titleBox, 0, 0);
        var right = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false, Anchor = AnchorStyles.Right, Margin = new Padding(12, 0, 0, 0) };
        right.Controls.Add(_pull);
        right.Controls.Add(_sourceInfo);
        right.SizeChanged += (_, _) => { _pull.Left = right.ClientSize.Width - _pull.Width; };
        _sourceInfo.Margin = new Padding(0); _sourceInfo.Anchor = AnchorStyles.Right;
        head.Controls.Add(right, 2, 0);

        // 밑줄 탭 + 아래 옅은 구분선
        var tabRow = new Panel { Dock = DockStyle.Fill, Margin = new Padding(0), Padding = new Padding(0, 0, 0, 14) };
        _tabs.Dock = DockStyle.Left;
        _tabs.Width = 520;
        _tabs.Font = AppStyle.Font(11.5f, true);
        _tabs.BarPosition = AntdUI.TAlignMini.Bottom;
        _tabs.BarSize = 3;
        _tabs.BarColor = AppStyle.Pine;
        _tabs.BackColor = AppStyle.PageBg;
        _tabs.ForeColor = AppStyle.SidebarText;
        _tabs.ForeActive = AppStyle.SidebarSelectedText;
        _tabs.ForeHover = AppStyle.TextPrimary;
        _tabs.Radius = 0;
        foreach (var text in new[] { "발주서 출력", "코스 (기사 × 요일)", "발주서 품목" })
            _tabs.Items.Add(new AntdUI.SegmentedItem { Text = text });
        _tabs.SelectIndexChanged += (_, _) => { if (_tabs.SelectIndex is >= 0 and < 3 && TabKeys[_tabs.SelectIndex] != _tab) ShowTab(TabKeys[_tabs.SelectIndex]); };
        var tabs = new Panel { Dock = DockStyle.Fill, Margin = new Padding(0), BackColor = AppStyle.PageBg };
        tabs.Controls.Add(_tabs);
        // 탭 아래 가로줄 : AntdUI 구분선 (2026-12-17)
        tabs.Controls.Add(new AntdUI.Divider { Dock = DockStyle.Bottom, Height = 1, ColorSplit = AppStyle.CardBorder, Thickness = 1f, BackColor = AppStyle.PageBg });
        tabRow.Controls.Add(tabs);

        root.Controls.Add(head, 0, 0);
        root.Controls.Add(tabRow, 0, 1);
        root.Controls.Add(_body, 0, 2);
        foreach (Control c in root.Controls) c.Margin = new Padding(0);
        Controls.Add(root);
        UpdateTabs();
    }

    private void UpdateTabs()
    {
        int i = Array.IndexOf(TabKeys, _tab);
        if (i >= 0 && _tabs.SelectIndex != i) _tabs.SelectIndex = i;
    }

    private void ShowTab(string key)
    {
        CloseFill();
        _tab = key;
        UpdateTabs();
        if (_catalog is null) return;   // 자료를 읽는 중이거나 못 읽음 → 안내 화면 그대로
        Control panel = key switch
        {
            "item" => _itemPanel ??= new ItemPanel(_host, _repo, _catalog),
            "print" => _printPanel ??= NewPrintPanel(_catalog),
            _ => _coursePanel ??= new CoursePanel(_host, _repo, _catalog),
        };
        if (panel == _printPanel) _printPanel.Reload();   // 다른 탭에서 고친 코스·품목 반영
        panel.Dock = DockStyle.Fill;
        _body.SuspendLayout();
        _body.Controls.Clear();
        _body.Controls.Add(panel);
        _body.ResumeLayout();
    }

    /// <summary>판매박사 자료를 읽는다. pullFirst면 먼저 메인 PC에서 최신 DB를 가져온다(개발 모드는 건너뜀).</summary>
    private OrderPrintPanel NewPrintPanel(CourseCatalog catalog)
    {
        var p = new OrderPrintPanel(_host, _repo, catalog);
        p.FillRequested += (date, courses) => ShowFill(catalog, date, courses);
        return p;
    }

    /// <summary>발주서 작성 화면 (requirement 8.6) : 제목·탭 줄을 숨기고 발주서를 넓게 보여 준다.</summary>
    private void ShowFill(CourseCatalog catalog, DateOnly date, IReadOnlyList<CourseEntry> courses)
    {
        CloseFill();
        _fillPanel = new OrderFillPanel(_host, catalog, _repo.GetItems(), date, courses) { Dock = DockStyle.Fill };
        _fillPanel.BackRequested += (_, _) => { CloseFill(); ShowTab("print"); };
        _root.RowStyles[0].Height = 0;
        _root.RowStyles[1].Height = 0;
        _body.SuspendLayout();
        _body.Controls.Clear();
        _body.Controls.Add(_fillPanel);
        _body.ResumeLayout();
    }

    private void CloseFill()
    {
        if (_fillPanel is null) return;
        _body.Controls.Remove(_fillPanel);
        _fillPanel.Dispose();
        _fillPanel = null;
        _root.RowStyles[0].Height = HeadHeight;
        _root.RowStyles[1].Height = 64;
    }

    private async Task LoadSourceAsync(bool pullFirst)
    {
        if (_loading) return;
        _loading = true;
        _pull.Enabled = false;
        try
        {
            // 판매박사 서버에서 바로 읽음 (2026-12-15, requirement 5.3). 접속하지 못하면 비상 방법을 묻는다
            if (pullFirst) _host.Log.Info("발주서 작성: [판매박사 자료 다시 읽기]");
            if (_catalog is null) ShowMessage("판매박사 서버에 접속하는 중이에요...", null);
            var options = await PanmaeGate.AcquireAsync(_host, this, "발주서 작성 자료 읽기");
            if (options is null)
            {
                if (_catalog is null) ShowMessage("판매박사 자료를 읽지 못했어요.", "다시 읽기");
                return;
            }

            ShowMessage("판매박사 자료를 읽는 중이에요...", null);
            var today = DateOnly.FromDateTime(DateTime.Today);
            var source = await Task.Run(() => new CourseSourceReader(options, _host.Log).Read(today));
            SyncDrivers(source);
            _catalog = new CourseCatalog(source, _repo.GetDisplayNames(), _repo.GetContacts());
            _coursePanel?.Dispose(); _coursePanel = null;
            _itemPanel?.Dispose(); _itemPanel = null;
            _printPanel?.Dispose(); _printPanel = null;
            _sourceInfo.Text = $"판매박사 자료 · {SourceTimeText(options)} · 세븐 매장 {source.Stores.Count(s => s.IsSeven)}곳 · 개인편의점 {source.Stores.Count(s => s.IsPersonal)}곳";
            ShowTab(_tab);
        }
        catch (PanmaeReadException ex)
        {
            _host.Log.Warn($"매장·코스 자료 읽기 실패: {ex.Message}");
            if (_catalog is null) ShowMessage(ex.Message, "다시 읽기");
            else Ui.Warn(this, ex.Message);
        }
        catch (Exception ex)
        {
            _host.Log.Error("매장·코스 자료 읽기", ex);
            var msg = "판매박사 자료를 읽는 중 문제가 생겼어요.\n잠시 뒤 [다시 읽기]를 눌러 보세요. 계속되면 개발자에게 알려 주세요 (문제 기록에 남겨 두었어요).";
            if (_catalog is null) ShowMessage(msg, "다시 읽기");
            else Ui.Error(this, msg);
        }
        finally
        {
            _loading = false;
            _pull.Enabled = true;
        }
    }

    /// <summary>
    /// 코스·발주서 작성 자료의 기사를 판매박사 직원번호로 맞춘다(2026-12-13). 예전에 이름으로 저장한 자료는 이때 옮긴다.
    /// 직원 목록에 없는 이름의 자료는 지우지 않고 남겨 두고 알린다(판매박사에 직원으로 등록하면 다음에 옮겨짐).
    /// </summary>
    private void SyncDrivers(CourseSource source)
    {
        var r = _repo.SyncDrivers(source.Drivers);
        if (r.Moved > 0)
            _host.Log.Info($"코스 기사 직원번호로 옮김: {r.Moved}줄 (직원 {string.Join(", ", source.Drivers.Select(d => $"{d.Name}={d.Id}"))})");
        if (r.NotMoved.Count > 0)
        {
            _host.Log.Warn($"코스 기사 직원번호로 못 옮김(직원 목록에 없는 이름): {string.Join(", ", r.NotMoved)}");
            Ui.Warn(this, $"판매박사 직원 목록에 없는 기사 이름이 있어 그 기사의 코스·발주서 자료를 옮기지 못했어요.\n\n{string.Join(", ", r.NotMoved)}\n\n" +
                          "자료는 지우지 않고 남겨 두었어요. 판매박사에 이 이름으로 직원을 등록한 뒤 다시 열면 옮겨져요.");
        }
    }

    /// <summary>지금 읽은 판매박사 자료 설명 : 서버에서 읽은 시각, 비상이면 이 PC 자료 기준 시각.</summary>
    private static string SourceTimeText(PanmaeDbOptions options) =>
        options.IsServer ? $"서버에서 {DateTime.Now:M월 d일 HH:mm}에 읽음"
        : options.Emergency ? $"⚠ 비상 : 이 PC 자료 ({options.DataTime:M월 d일 HH:mm} 기준)"
        : "개발 모드 db 폴더 파일";

    /// <summary>내용 자리에 안내 문구(와 다시 시도 버튼)를 보여 준다.</summary>
    private void ShowMessage(string text, string? retry)
    {
        CloseFill();
        // 높이는 글 줄 수에 맞춘다(긴 안내도 잘리지 않게, UI 점검 2026-12-15)
        var card = new Card { Width = 620, Padding = new Padding(24) };
        var label = new Label { Text = text, Dock = DockStyle.Fill, Font = AppStyle.Font(11f), ForeColor = AppStyle.TextPrimary, TextAlign = ContentAlignment.MiddleCenter };
        int textH = TextRenderer.MeasureText(text, label.Font, new Size(card.Width - card.Padding.Horizontal - 8, 0), TextFormatFlags.WordBreak).Height;
        card.Height = card.Padding.Vertical + Math.Max(48, textH + 24) + (retry is null ? 0 : AppStyle.BtnBig + 12);
        card.Controls.Add(label);
        if (retry is not null)
        {
            var b = AppStyle.PineButton(retry);
            b.Dock = DockStyle.Bottom; b.Height = AppStyle.BtnBig;
            b.Click += async (_, _) => await LoadSourceAsync(pullFirst: false);
            card.Controls.Add(b);
        }
        var host = new Panel { Dock = DockStyle.Fill };
        host.Controls.Add(card);
        host.Layout += (_, _) => card.Location = new Point(Math.Max(0, (host.Width - card.Width) / 2), 40);
        _body.SuspendLayout();
        _body.Controls.Clear();
        _body.Controls.Add(host);
        _body.ResumeLayout();
    }
}
