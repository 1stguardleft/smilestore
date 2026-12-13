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
    private readonly AntdUI.Button _pull = AppStyle.SecondaryButton("메인 PC에서 최신 자료 가져오기");
    private readonly Panel _body = new() { Dock = DockStyle.Fill, Margin = new Padding(0) };
    private readonly Dictionary<string, UnderlineTab> _tabs = new();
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
        var titleBox = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false, Anchor = AnchorStyles.Left, Margin = new Padding(0) };
        titleBox.Controls.Add(new Label { Text = "세븐일레븐 매장의 배송 코스와 발주서를 관리해요", AutoSize = true, Font = AppStyle.Font(10f), ForeColor = AppStyle.TextSecondary, Margin = new Padding(0, 0, 0, 2) });
        titleBox.Controls.Add(new Label { Text = "발주서 작성", AutoSize = true, Font = AppStyle.PageTitle(), ForeColor = AppStyle.TextPrimary, Margin = new Padding(0) });
        _pull.Height = 42; AppStyle.FitWidth(_pull, 44); _pull.Anchor = AnchorStyles.Right; _pull.Margin = new Padding(0, 0, 0, 4);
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
        var tabs = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.LeftToRight, WrapContents = false, Margin = new Padding(0) };
        tabs.Paint += (_, e) => { using var p = new Pen(AppStyle.CardBorder); e.Graphics.DrawLine(p, 0, tabs.Height - 1, tabs.Width, tabs.Height - 1); };
        tabs.Resize += (_, _) => tabs.Invalidate();
        foreach (var (key, text) in new[] { ("print", "발주서 출력"), ("course", "코스 (기사 × 요일)"), ("item", "발주서 품목") })
        {
            var t = new UnderlineTab(text) { Margin = new Padding(0, 0, 4, 0) };
            t.Click += (_, _) => ShowTab(key);
            _tabs[key] = t;
            tabs.Controls.Add(t);
        }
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
        foreach (var (k, t) in _tabs) t.Selected = k == _tab;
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
            if (pullFirst)
            {
                if (_host.UsesPanmaeServer)
                {
                    _host.Log.Info("발주서 작성: 판매박사 서버에서 바로 다시 읽음(가져오기 없음)");
                }
                else if (_host.IsDevelopment)
                {
                    Ui.Info(this, "개발 모드에서는 메인 PC에서 가져오지 않고 db 폴더 파일을 다시 읽습니다.");
                }
                else
                {
                    _host.Log.Info("발주서 작성: 메인 PC 최신 DB 가져오기");
                    using var f = new DbPullForm(_host);
                    f.ShowDialog(this);
                    if (!f.Succeeded)
                    {
                        Ui.Warn(this, "메인 PC에서 판매박사 DB를 가져오지 못했습니다.\n\n" + f.ErrorMessage +
                                      "\n\n지금 이 PC에 있는 자료로 계속 볼 수 있어요.");
                        if (_catalog is not null) return;
                    }
                }
            }

            ShowMessage("판매박사 자료를 읽는 중이에요...", null);
            var options = _host.CreatePanmaeOptions();
            var today = DateOnly.FromDateTime(DateTime.Today);
            var source = await Task.Run(() => new CourseSourceReader(options, _host.Log).Read(today));
            SyncDrivers(source);
            _catalog = new CourseCatalog(source, _repo.GetDisplayNames());
            _coursePanel?.Dispose(); _coursePanel = null;
            _itemPanel?.Dispose(); _itemPanel = null;
            _printPanel?.Dispose(); _printPanel = null;
            _sourceInfo.Text = $"판매박사 자료 · {SourceTimeText()} · 세븐 매장 {source.Stores.Count(s => s.IsSeven)}곳";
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
            var msg = $"판매박사 자료를 읽는 중 문제가 발생했습니다.\n\n{ex.Message}\n\n문제가 계속되면 개발자에게 logs 폴더의 기록을 전달해 주세요.";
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
    /// 지금 읽은 판매박사 자료가 언제 것인지 : 마지막으로 메인 PC에서 가져온 시각.
    /// (DB 파일 수정 시각은 DB를 열기만 해도 바뀌어 기준으로 쓸 수 없다)
    /// </summary>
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

    private string SourceTimeText()
    {
        if (_host.PanmaeServerText is { } server) return server;
        if (_host.IsDevelopment) return "개발 모드 db 폴더 파일";
        try
        {
            var last = new DbPullLogRepository(_host.Db).GetRecent(50)
                .FirstOrDefault(e => e.Result == DbPullLogRepository.ResultSuccess);
            return last is null ? "메인 PC에서 가져온 기록 없음" : $"{last.PulledAt:M월 d일 HH:mm}에 메인 PC에서 가져옴";
        }
        catch (Exception ex)
        {
            _host.Log.Warn($"가져오기 이력 읽기 실패: {ex.Message}");
            return "가져온 시각 모름";
        }
    }

    /// <summary>내용 자리에 안내 문구(와 다시 시도 버튼)를 보여 준다.</summary>
    private void ShowMessage(string text, string? retry)
    {
        CloseFill();
        var card = new Card { Width = 620, Height = retry is null ? 120 : 220, Padding = new Padding(24) };
        var label = new Label { Text = text, Dock = DockStyle.Fill, Font = AppStyle.Font(11f), ForeColor = AppStyle.TextPrimary, TextAlign = ContentAlignment.MiddleCenter };
        card.Controls.Add(label);
        if (retry is not null)
        {
            var b = AppStyle.PineButton(retry);
            b.Dock = DockStyle.Bottom;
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
