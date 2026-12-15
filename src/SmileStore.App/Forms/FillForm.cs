namespace SmileStore.App.Forms;

/// <summary>재고 채우기 결과 (파트너포탈 재고 → 발주서 재고 칸).</summary>
internal sealed record StockFillSummary(
    int Stores,
    int Filled,
    int Zero,
    int Kept,
    IReadOnlyList<(string Store, string Item, decimal Value)> Odd,
    IReadOnlyList<string> FailedStores,
    IReadOnlyList<string> NoCodeStores,
    IReadOnlyList<(string Item, string Reason)> Skipped,
    IReadOnlyList<(string Store, string Item, decimal Basic)> BasicZeroed,
    IReadOnlyList<string> PersonalStores);   // 개인편의점 : 파트너포탈 재고가 없어 조회하지 않음 (2026-12-15)

/// <summary>진행 단계 : 글, 끝난 수, 전체 수(0이면 막대가 움직이기만 함).</summary>
internal readonly record struct StockFillStep(string Text, int Done, int Total);

/// <summary>카드·표 줄의 색.</summary>
internal enum FillTone { Normal, Accent, Red, Attn, Muted }

/// <summary>숫자 카드 1개.</summary>
internal sealed record FillCard(string Title, int Value, FillTone Tone, string? Sub = null);

/// <summary>이상 있는 건 한 줄 : 구분 · 매장 · 품목 · 내용 · 할 일. Order = 구분 정렬 순서.</summary>
internal sealed record FillIssue(string Kind, string Store, string Item, string Detail, string Todo, FillTone Tone, int Order);

/// <summary>채우기 결과 화면 : 제목, 한 줄 설명, 숫자 카드, 이상 있는 건 표.</summary>
internal sealed record FillReport(string Title, bool Ok, string Subtitle, IReadOnlyList<FillCard> Cards, IReadOnlyList<FillIssue> Issues);

/// <summary>창 글자 : 창 제목, 진행 중 제목, 진행 중 아래 안내, 실패했을 때 제목.</summary>
internal sealed record FillTexts(string Window, string Running, string Footnote, string Failed);

/// <summary>
/// 발주서 [재고 채우기]·[출고 채우기] 공통 창 (2026-12-11 재고, 2026-12-13 출고도 같은 모양) :
/// 화면 가운데에 뜨고, 진행 중에는 단계·막대를, 끝나면 숫자 카드와 이상 있는 건 표(구분·매장·품목·내용·할 일)를 크게 보여 준다.
/// 일(work)은 창이 뜬 뒤 시작하고, 끝날 때까지 창을 닫을 수 없다.
/// </summary>
internal sealed class FillForm : Form
{
    private readonly Func<IProgress<StockFillStep>, Task<FillReport>> _work;
    private readonly FillTexts _texts;
    private readonly Panel _body = new() { Dock = DockStyle.Fill, BackColor = Color.White };
    private readonly Label _title = new() { Dock = DockStyle.Top, Height = 44, Font = AppStyle.Font(15f, true), ForeColor = AppStyle.TextPrimary };
    private readonly Label _step = new() { Dock = DockStyle.Top, Height = 34, Font = AppStyle.Font(11.5f), ForeColor = AppStyle.TextSecondary };
    private readonly ProgressBar _bar = new() { Dock = DockStyle.Top, Height = 14, Style = ProgressBarStyle.Marquee, MarqueeAnimationSpeed = 30 };
    private readonly AntdUI.Button _close = AppStyle.PineButton("닫기");
    private bool _running;

    public FillForm(FillTexts texts, Func<IProgress<StockFillStep>, Task<FillReport>> work)
    {
        _work = work;
        _texts = texts;
        Text = Ui.Title + " - " + texts.Window;
        if (AppStyle.AppIcon is { } icon) Icon = icon;
        StartPosition = FormStartPosition.CenterParent;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false; MinimizeBox = false;
        ShowInTaskbar = false;
        BackColor = Color.White;
        Font = AppStyle.Body();
        ClientSize = new Size(640, 250);
        Padding = new Padding(28, 22, 28, 18);

        _title.Text = texts.Running;
        _step.Text = "준비 중...";
        _body.Controls.Add(new Label { Dock = DockStyle.Top, Height = 16 });
        _body.Controls.Add(_bar);
        _body.Controls.Add(new Label { Dock = DockStyle.Top, Height = 8 });
        _body.Controls.Add(_step);
        _body.Controls.Add(_title);
        _body.Controls.Add(new Label
        {
            Dock = DockStyle.Bottom, Height = 30, Font = AppStyle.Font(9.5f), ForeColor = AppStyle.Faint,
            Text = texts.Footnote,
        });

        var bar = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 62, FlowDirection = FlowDirection.RightToLeft, Padding = new Padding(0, 8, 0, 0) };
        _close.Width = 120; _close.Height = 44; _close.DialogResult = DialogResult.OK; _close.Visible = false;
        bar.Controls.Add(_close);
        AcceptButton = _close;

        Controls.Add(_body);
        Controls.Add(bar);
        FormClosing += (_, e) => { if (_running) e.Cancel = true; };   // 끝날 때까지 닫지 않음
        Shown += async (_, _) => await RunAsync();
    }

    private async Task RunAsync()
    {
        _running = true;
        ControlBox = false;
        var progress = new Progress<StockFillStep>(s =>
        {
            _step.Text = s.Text;
            if (s.Total > 0)
            {
                _bar.Style = ProgressBarStyle.Continuous;
                _bar.Maximum = s.Total;
                _bar.Value = Math.Clamp(s.Done, 0, s.Total);
            }
        });
        try
        {
            var result = await _work(progress);
            _running = false;
            ShowResult(result);
        }
        catch (Exception ex)
        {
            _running = false;
            ShowError(ex.Message);
        }
        finally
        {
            _running = false;
            ControlBox = true;
            _close.Visible = true;
            _close.Focus();
        }
    }

    private void ShowError(string message)
    {
        _body.Controls.Clear();
        var text = new Label { Dock = DockStyle.Fill, Text = message, Font = AppStyle.Font(11f), ForeColor = AppStyle.TextPrimary };
        _body.Controls.Add(text);
        _body.Controls.Add(new Label { Dock = DockStyle.Top, Height = 46, Text = _texts.Failed, Font = AppStyle.Font(15f, true), ForeColor = AppStyle.CheckRedText });
        // 안내 글 줄 수에 맞춰 창 높이를 정하고, 크기도 바꿀 수 있게 (긴 안내가 잘리지 않게, UI 점검 2026-12-15)
        int w = 640;
        int textH = TextRenderer.MeasureText(message, text.Font, new Size(w - Padding.Horizontal - 8, 0), TextFormatFlags.WordBreak).Height;
        FormBorderStyle = FormBorderStyle.Sizable;
        MinimumSize = Size.Empty;
        ClientSize = new Size(w, Math.Min(Screen.FromControl(this).WorkingArea.Height - 80, Padding.Vertical + 46 + textH + 24 + 62));
        MinimumSize = Size;
    }

    private static (Color Fill, Color Fore) Colors(FillTone t) => t switch
    {
        FillTone.Accent => (AppStyle.AccentSoft, AppStyle.Accent),
        FillTone.Red => (AppStyle.CheckRedBg, AppStyle.CheckRedText),
        FillTone.Attn => (AppStyle.AttnBadgeBg, AppStyle.Attn),
        FillTone.Muted => (Subtle, AppStyle.TextSecondary),
        _ => (Subtle, AppStyle.TextPrimary),
    };

    private void ShowResult(FillReport r)
    {
        _body.Controls.Clear();
        var issues = r.Issues;

        // 결과는 크게, 창 크기도 바꿀 수 있게 (2026-12-13 사용자 요청 : 이상 건을 표로)
        FormBorderStyle = FormBorderStyle.Sizable;
        MaximizeBox = true;
        MinimumSize = new Size(820, 560);
        var area = Screen.FromControl(this).WorkingArea;
        ClientSize = new Size(Math.Min(1080, area.Width - 80), Math.Min(issues.Count > 0 ? 720 : 400, area.Height - 80));
        CenterToParent();

        var top = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false, Margin = new Padding(0) };
        top.Controls.Add(new Label
        {
            AutoSize = true, Margin = new Padding(0, 0, 0, 4), Font = AppStyle.Font(15f, true),
            Text = r.Title, ForeColor = r.Ok ? AppStyle.TextPrimary : AppStyle.CheckRedText,
        });
        top.Controls.Add(new Label
        {
            AutoSize = true, MaximumSize = new Size(ClientSize.Width - 80, 0), Margin = new Padding(0, 0, 0, 12),
            Font = AppStyle.Font(10.5f), ForeColor = AppStyle.TextSecondary, Text = r.Subtitle,
        });
        // 창이 좁으면 카드가 다음 줄로 넘어가게
        var cards = new FlowLayoutPanel { AutoSize = true, WrapContents = true, MaximumSize = new Size(ClientSize.Width - Padding.Horizontal, 0), Margin = new Padding(0, 0, 0, 14) };
        foreach (var c in r.Cards)
        {
            var (fill, fore) = Colors(c.Tone);
            cards.Controls.Add(Card(c.Title, c.Value, fill, fore, c.Sub));
        }
        var (ifill, ifore) = Colors(issues.Count > 0 ? FillTone.Attn : FillTone.Normal);
        cards.Controls.Add(Card("이상 있는 건", issues.Count, ifill, ifore, "아래 표"));
        top.Controls.Add(cards);

        if (issues.Count == 0)
        {
            top.Controls.Add(new Label { AutoSize = true, Text = "이상 있는 건이 없어요.", Font = AppStyle.Font(11f), ForeColor = AppStyle.OkGreenText });
            _body.Controls.Add(top);
            return;
        }

        var grid = new DataGridView();
        AppStyle.StyleGrid(grid);
        grid.Dock = DockStyle.Fill;
        grid.ReadOnly = true;
        grid.AllowUserToAddRows = false;
        grid.AllowUserToDeleteRows = false;
        grid.AllowUserToResizeRows = false;
        grid.RowHeadersVisible = false;
        grid.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
        grid.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill;
        grid.DefaultCellStyle.WrapMode = DataGridViewTriState.True;
        grid.AutoSizeRowsMode = DataGridViewAutoSizeRowsMode.AllCells;
        (string Title, float Weight, int Min)[] cols =
        [
            ("구분", 13, 120), ("매장", 18, 130), ("품목", 15, 110), ("내용", 27, 180), ("할 일", 27, 180),
        ];
        foreach (var (title, w, min) in cols)
            grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = title, FillWeight = w, MinimumWidth = min, SortMode = DataGridViewColumnSortMode.Automatic });
        grid.Columns[0].DefaultCellStyle.Font = AppStyle.Font(9.5f, true);
        foreach (var i in issues.OrderBy(x => x.Order).ThenBy(x => x.Store, StringComparer.CurrentCulture).ThenBy(x => x.Item, StringComparer.CurrentCulture))
        {
            int row = grid.Rows.Add(i.Kind, i.Store, i.Item, i.Detail, i.Todo);
            var (fill, fore) = Colors(i.Tone);
            var kind = grid.Rows[row].Cells[0].Style;
            kind.BackColor = fill; kind.ForeColor = fore;
            kind.SelectionBackColor = fill; kind.SelectionForeColor = fore;
        }
        grid.ClearSelection();

        var head = new Label
        {
            Dock = DockStyle.Top, Height = 30, Font = AppStyle.Font(11f, true), ForeColor = AppStyle.TextPrimary,
            Text = $"이상 있는 건 {issues.Count}개  ·  제목을 누르면 정렬돼요",
        };
        _body.Controls.Add(grid);
        _body.Controls.Add(head);
        _body.Controls.Add(top);
    }

    private static readonly Color Subtle = Color.FromArgb(0xF6, 0xF7, 0xF9);

    private static Control Card(string title, int value, Color fill, Color fore, string? sub = null)
    {
        // 너비·글씨를 넉넉히 ("배송 수량 그대로" 같은 긴 제목, 두 줄 설명도 잘리지 않게, UI 점검 2026-12-15)
        var p = new Panel { Width = 160, Height = 126, BackColor = fill, Margin = new Padding(0, 0, 10, 10), Padding = new Padding(12, 10, 8, 8) };
        // Fill을 먼저 넣어야 위·아래 칸을 뺀 나머지를 차지한다
        p.Controls.Add(new Label { Dock = DockStyle.Fill, Text = value.ToString("#,0"), Font = AppStyle.Font(22f, true), ForeColor = fore, BackColor = fill, TextAlign = ContentAlignment.MiddleLeft });
        if (sub is not null)
            p.Controls.Add(new Label { Dock = DockStyle.Bottom, Height = 36, Text = sub, Font = AppStyle.Font(9.5f), ForeColor = AppStyle.TextSecondary, BackColor = fill });
        p.Controls.Add(new Label { Dock = DockStyle.Top, Height = 22, Text = title, Font = AppStyle.Font(10f, true), ForeColor = AppStyle.TextSecondary, BackColor = fill });
        return p;
    }
}

/// <summary>재고 채우기 결과 → 결과 화면.</summary>
internal static class StockFillReport
{
    public static readonly FillTexts Texts = new("재고 채우기", "파트너포탈에서 재고를 가져오는 중이에요",
        "포탈은 조회만 해요. 30초쯤 걸릴 수 있어요.", "재고를 가져오지 못했어요");

    public static FillReport From(StockFillSummary s)
    {
        bool ok = s.Stores > 0;
        int check = s.Odd.Count;
        var issues = new List<FillIssue>();
        foreach (var o in s.Odd)
            issues.Add(o.Value < 0
                ? new("확인 필요", o.Store, o.Item,
                      $"이번 달 판매가 들어온 수량보다 {-o.Value:0.##}개 많아요 (계산 재고 {o.Value:0.##}). 이번 달 입고가 포탈에 빠졌을 수 있어요",
                      "재고를 0으로 채우고 노랗게 표시했어요(출고도 0 재고로 계산). 일정산 결과에서 이 매장 '세븐 입고 이력 미존재'를 확인해 주세요",
                      FillTone.Red, 0)
                : new("확인 필요", o.Store, o.Item, $"포탈 재고 값이 이상해요 ({o.Value:0.##})",
                      "재고 칸을 비우고 노랗게 표시했어요. 매장에 확인해 직접 적어 주세요", FillTone.Red, 0));
        foreach (var o in s.BasicZeroed)
            issues.Add(new("기초 0으로 계산", o.Store, o.Item, $"지난달 기초재고 {o.Basic:0.##} → 0으로 보고 계산", "점주에게 재고조정을 요청해 주세요", FillTone.Attn, 1));
        foreach (var st in s.FailedStores)
            issues.Add(new("못 받은 매장", st, "(전체)", "포탈에서 재고를 받지 못했어요", "잠시 뒤 [재고 채우기]를 다시 눌러 주세요", FillTone.Attn, 2));
        foreach (var st in s.NoCodeStores)
            issues.Add(new("점포코드 없음", st, "(전체)", "판매박사 거래처 상호에 세븐 점포코드가 없어요", "재고를 직접 적어 주세요", FillTone.Attn, 3));
        foreach (var st in s.PersonalStores)
            issues.Add(new("개인편의점", st, "(전체)", "개인편의점은 파트너포탈 재고가 없어요", "재고를 직접 적어 주세요", FillTone.Muted, 3));
        foreach (var (item, reason) in s.Skipped)
            issues.Add(new("못 채운 품목", "(모든 매장)", item, reason, SkipTodo(reason), FillTone.Muted, 4));

        return new FillReport(
            !ok ? "재고를 가져오지 못했어요" : check > 0 ? "재고를 채웠어요 · 확인할 칸이 있어요" : "✓ 재고를 채웠어요",
            ok, $"매장 {s.Stores}곳 · 오늘 기준 포탈 기말재고",
            [
                new("채운 칸", s.Filled, FillTone.Accent),
                new("0으로 넣음", s.Zero, FillTone.Normal, "이번 달 기록 없음"),
                new("그대로 둠", s.Kept, FillTone.Normal, "직접 적은 칸"),
                new("확인 필요", check, check > 0 ? FillTone.Red : FillTone.Normal, "0으로 채운 노란 칸"),
            ],
            issues);
    }

    private static string SkipTodo(string reason) => ShortReason(reason) switch
    {
        "바코드 없음" => "판매박사 상품의 품목코드 칸에 세븐 바코드를 넣어 주세요",
        "판매박사 상품 연결 없음" => "[발주서 품목] 탭에서 판매박사 상품을 연결해 주세요",
        "같은 포탈 상품을 다른 품목이 씀" => "최근 팔린 품목에만 재고를 넣었어요",
        "포탈 상품 목록에 없음" => "바코드가 맞는지 확인해 주세요",
        _ => "",
    };

    private static string ShortReason(string reason) =>
        reason.StartsWith("다른 품목과 같은 포탈 상품") ? "같은 포탈 상품을 다른 품목이 씀"
        : reason.Contains("바코드") ? "바코드 없음"
        : reason.Contains("연결") ? "판매박사 상품 연결 없음"
        : reason.Contains("포탈 상품 목록") ? "포탈 상품 목록에 없음"
        : reason;
}
