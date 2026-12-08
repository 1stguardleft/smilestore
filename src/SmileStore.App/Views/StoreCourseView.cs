using SmileStore.App.Forms;
using SmileStore.Core.Course;
using SmileStore.Core.Firebird;
using SmileStore.Core.Storage;

namespace SmileStore.App.Views;

/// <summary>
/// 매장·코스 / 발주서 화면 (requirement 8장, plan 6.4). [코스] [품목] 탭.
/// 매장 정보는 이 PC의 판매박사 DB에서 읽고(읽기만), 필요하면 메인 PC에서 최신 DB를 가져온다.
/// 코스·품목·표시 이름은 고칠 때마다 바로 프로그램 DB에 저장한다.
/// </summary>
public sealed class StoreCourseView : UserControl
{
    private readonly AppHost _host;
    private readonly CourseRepository _repo;

    private readonly Label _sourceInfo = new() { AutoSize = true, Font = AppStyle.Font(9.5f), ForeColor = AppStyle.TextSecondary, Anchor = AnchorStyles.Right, Margin = new Padding(0, 0, 12, 0) };
    private readonly Button _pull = AppStyle.SecondaryButton("메인 PC에서 최신 자료 가져오기");
    private readonly Panel _body = new() { Dock = DockStyle.Fill, Margin = new Padding(0) };
    private readonly Dictionary<string, Button> _tabs = new();
    private string _tab = "print";

    private CourseCatalog? _catalog;
    private CoursePanel? _coursePanel;
    private ItemPanel? _itemPanel;
    private OrderPrintPanel? _printPanel;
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
        var root = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3, BackColor = AppStyle.PageBg };
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 56));   // 제목 + 자료 상태
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 50));   // 탭
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));   // 내용

        var head = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 3, RowCount = 1, Margin = new Padding(0) };
        head.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        head.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        head.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        head.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        var title = new Label { Text = "발주서 · 매장·코스", Font = AppStyle.PageTitle(), ForeColor = AppStyle.TextPrimary, AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(0) };
        _pull.Height = 38; AppStyle.FitWidth(_pull, 40); _pull.Anchor = AnchorStyles.Right; _pull.Margin = new Padding(0);
        _pull.Click += async (_, _) => await LoadSourceAsync(pullFirst: true);
        head.Controls.Add(title, 0, 0);
        head.Controls.Add(_sourceInfo, 1, 0);
        head.Controls.Add(_pull, 2, 0);

        var tabs = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.LeftToRight, WrapContents = false, Margin = new Padding(0), Padding = new Padding(0, 4, 0, 0) };
        foreach (var (key, text) in new[] { ("print", "발주서 출력"), ("course", "코스 (기사 × 요일)"), ("item", "발주서 품목") })
        {
            var b = AppStyle.SecondaryButton(text);
            b.Height = 38; AppStyle.FitWidth(b, 44, 120); b.Margin = new Padding(0, 0, 8, 0);
            b.Click += (_, _) => ShowTab(key);
            _tabs[key] = b;
            tabs.Controls.Add(b);
        }

        root.Controls.Add(head, 0, 0);
        root.Controls.Add(tabs, 0, 1);
        root.Controls.Add(_body, 0, 2);
        foreach (Control c in root.Controls) c.Margin = new Padding(0);
        Controls.Add(root);
        UpdateTabs();
    }

    private void UpdateTabs()
    {
        foreach (var (k, b) in _tabs) AppStyle.SetToggle(b, k == _tab);
    }

    private void ShowTab(string key)
    {
        _tab = key;
        UpdateTabs();
        if (_catalog is null) return;   // 자료를 읽는 중이거나 못 읽음 → 안내 화면 그대로
        Control panel = key switch
        {
            "item" => _itemPanel ??= new ItemPanel(_host, _repo, _catalog),
            "print" => _printPanel ??= new OrderPrintPanel(_host, _repo, _catalog),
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
    private async Task LoadSourceAsync(bool pullFirst)
    {
        if (_loading) return;
        _loading = true;
        _pull.Enabled = false;
        try
        {
            if (pullFirst)
            {
                if (_host.IsDevelopment)
                {
                    Ui.Info(this, "개발 모드에서는 메인 PC에서 가져오지 않고 db 폴더 파일을 다시 읽습니다.");
                }
                else
                {
                    _host.Log.Info("매장·코스: 메인 PC 최신 DB 가져오기");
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
            _catalog = new CourseCatalog(source, _repo.GetDisplayNames());
            _coursePanel?.Dispose(); _coursePanel = null;
            _itemPanel?.Dispose(); _itemPanel = null;
            _printPanel?.Dispose(); _printPanel = null;
            _sourceInfo.Text = $"판매박사 자료 : {SourceTimeText()} · 세븐 매장 {source.Stores.Count(s => s.IsSeven)}곳";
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
    private string SourceTimeText()
    {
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
