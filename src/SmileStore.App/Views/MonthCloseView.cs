using System.Globalization;
using SmileStore.App.Forms;
using SmileStore.Core.Portal;

namespace SmileStore.App.Views;

/// <summary>
/// 월정산 수행 (2026-12-11 1단계) : 파트너포탈 직납 마감 내역(PPOD0160)을 정산월로 조회만 해서 보여 준다.
/// 일반상품은 파트너 합계 1행, 주류·의약품은 점포 계약 단위 행. 포탈 자료는 바꾸지 않는다.
/// </summary>
public sealed class MonthCloseView : UserControl
{
    private readonly AppHost _host;
    private DateOnly _month;   // 그달 1일
    private readonly Label _monthText = new() { AutoSize = true, Font = AppStyle.Font(20f, true), ForeColor = AppStyle.TextPrimary };
    private readonly AntdUI.Button _fetch = AppStyle.PineButton("마감 내역 가져오기 (파트너포탈)");
    private readonly Panel _body = new() { Dock = DockStyle.Fill, AutoScroll = true, Margin = new Padding(0) };
    private readonly AntdUI.Button _next = AppStyle.SecondaryButton("");   // 이번 달이면 누를 수 없게 (UI 점검 2026-12-15)

    // 이번 실행에서 받은 결과 (달 → 일반·주류). 다시 그 달로 오면 바로 보여 준다.
    private readonly Dictionary<DateOnly, (CloseList General, CloseList Liquor, DateTime At)> _cache = new();
    private (CloseList General, CloseList Liquor, DateTime At)? _shown;   // 지금 보이는 결과 (창 크기가 바뀌면 다시 그림)
    private int _shownWidth;

    public MonthCloseView(AppHost host)
    {
        _host = host;
        BackColor = AppStyle.PageBg;
        var today = DateOnly.FromDateTime(DateTime.Today);
        _month = new DateOnly(today.Year, today.Month, 1).AddMonths(-1);   // 기본 = 지난달(마감된 달)
        Build();
        ShowMonth();
        _host.Portal.Warmup();   // 화면을 열면 뒤에서 미리 로그인해 [가져오기]가 빨라짐
    }

    private void Build()
    {
        // 다른 화면과 같은 모양 (2026-12-15) : 제목 + 설명, 오른쪽 위에 이 화면의 할 일(초록 큰 버튼) →
        // 그 아래 흰 카드에 정산월(큰 글씨 + ‹ ›) → 결과 카드들
        var root = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3, BackColor = AppStyle.PageBg };
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 104));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        var head = new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 2, RowCount = 1, Margin = new Padding(0) };
        head.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        head.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        var titleBox = AppStyle.PageHead("월정산 수행", "세븐일레븐 파트너포탈의 직납 마감 내역을 달마다 확인해요 (조회만)");
        titleBox.Anchor = AnchorStyles.Left | AnchorStyles.Top;
        head.Controls.Add(titleBox, 0, 0);
        _fetch.Height = AppStyle.BtnBig; AppStyle.FitWidth(_fetch, 44); _fetch.Anchor = AnchorStyles.Right | AnchorStyles.Top; _fetch.Margin = new Padding(12, 4, 0, 0);
        _fetch.Click += async (_, _) => await FetchAsync();
        head.Controls.Add(_fetch, 1, 0);
        root.Controls.Add(head, 0, 0);

        // 정산월 카드 : 왼쪽 작은 설명 + 큰 달, 오른쪽 ‹ › (일정산 수행의 기준 출고일 카드와 같은 배치)
        var monthCard = new Card { Dock = DockStyle.Fill, Padding = new Padding(22, 12, 22, 12), Margin = new Padding(0, 0, 0, 14) };
        var bar = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, Margin = new Padding(0), BackColor = AppStyle.CardBg };
        bar.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        bar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        bar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        var left = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false, Anchor = AnchorStyles.Left, Margin = new Padding(0), BackColor = AppStyle.CardBg };
        left.Controls.Add(new Label { Text = "정산월 (기본은 지난달)", AutoSize = true, Font = AppStyle.Font(10f), ForeColor = AppStyle.TextSecondary, Margin = new Padding(2, 0, 0, 0) });
        _monthText.Margin = new Padding(0);
        left.Controls.Add(_monthText);
        bar.Controls.Add(left, 0, 0);

        var nav = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.LeftToRight, WrapContents = false, Anchor = AnchorStyles.Right, Margin = new Padding(0), BackColor = AppStyle.CardBg };
        var prev = AppStyle.SecondaryButton(((char)0xE76B).ToString());
        prev.Width = 44; prev.Height = AppStyle.BtnNormal; prev.Font = AppStyle.IconFont(10f); prev.Margin = new Padding(0, 0, 8, 0);
        prev.Click += (_, _) => { _month = _month.AddMonths(-1); ShowMonth(); };
        var next = _next;
        next.Text = ((char)0xE76C).ToString();
        next.Width = 44; next.Height = AppStyle.BtnNormal; next.Font = AppStyle.IconFont(10f); next.Margin = new Padding(0);
        next.Click += (_, _) =>
        {
            var today = DateOnly.FromDateTime(DateTime.Today);
            if (_month.AddMonths(1) > new DateOnly(today.Year, today.Month, 1)) return;   // 이번 달까지만 (버튼도 꺼 둠)
            _month = _month.AddMonths(1);
            ShowMonth();
        };
        nav.Controls.Add(prev);
        nav.Controls.Add(next);
        bar.Controls.Add(nav, 1, 0);
        monthCard.Controls.Add(bar);
        root.Controls.Add(monthCard, 0, 1);

        root.Controls.Add(_body, 0, 2);
        _body.Resize += (_, _) =>
        {
            if (_shown is { } r && Math.Abs(_body.ClientSize.Width - _shownWidth) > 30) ShowResult(r.General, r.Liquor, r.At);
        };
        Controls.Add(root);
    }

    private void ShowMonth()
    {
        _monthText.Text = $"{_month.Year}년 {_month.Month}월";
        var today = DateOnly.FromDateTime(DateTime.Today);
        _next.Enabled = _month < new DateOnly(today.Year, today.Month, 1);   // 이번 달보다 뒤로는 못 감
        if (_cache.TryGetValue(_month, out var c)) ShowResult(c.General, c.Liquor, c.At);
        else ShowEmpty("[마감 내역 가져오기]를 누르면 파트너포탈에서 이 달 마감 내역을 받아 보여 줘요.", AppStyle.TextSecondary);
    }

    private async Task FetchAsync()
    {
        var month = _month;
        _host.Log.Info($"===== 월정산 마감 내역 조회 (파트너포탈 조회만): {month:yyyy-MM} =====");
        _fetch.Enabled = false;
        try
        {
            var (general, liquor) = await BusyForm.RunAsync(FindForm(), "파트너포탈에서 마감 내역을 가져오는 중이에요",
                "포탈은 조회만 해요. 30초쯤 걸릴 수 있어요.", async progress =>
                await _host.Portal.UseAsync(async client =>
                {
                    // 로그인은 앱 전체가 함께 쓰는 포탈 세션(끊겼으면 다시 로그인 후 처음부터)
                    progress.Report("일반상품 마감 내역 받는 중...");
                    var g = await client.Close.RetrieveAllAsync(month.Year, month.Month, CloseTab.General);
                    progress.Report("주류/의약품 마감 내역 받는 중...");
                    var l = await client.Close.RetrieveAllAsync(month.Year, month.Month, CloseTab.Liquor);
                    return (g, l);
                }, new Progress<string>(s => progress.Report($"파트너포탈 · {s}..."))));
            var at = DateTime.Now;
            _cache[month] = (general, liquor, at);
            _host.Log.Info($"월정산 마감 내역: {month:yyyy-MM} 일반상품 {general.Rows.Count}행 " +
                           $"(외상매입금 {general.Rows.Sum(r => r.BuyAmt):#,0}, 총합계 {general.Rows.Sum(r => r.TotalAmt):#,0}), 주류/의약품 {liquor.Rows.Count}행");
            if (_month == month) ShowResult(general, liquor, at);
        }
        catch (SevenDataException ex)
        {
            _host.Log.Warn($"월정산 마감 내역 조회 실패: {ex.Message.Replace('\n', ' ')}");
            if (_month == month) ShowEmpty("마감 내역을 가져오지 못했어요.\n\n" + ex.Message, AppStyle.CheckRedText);
        }
        catch (Exception ex)
        {
            _host.Log.Error("월정산 마감 내역 조회", ex);
            if (_month == month)
                ShowEmpty("마감 내역을 가져오는 중 문제가 생겼어요.\n\n한 번 더 해 보고, 또 생기면 왼쪽 메뉴 [문제 기록] 화면을 사진 찍어 보내 주세요.", AppStyle.CheckRedText);
        }
        finally
        {
            _fetch.Enabled = true;
        }
    }

    // ------------------------------------------------------------------ 그리기

    private void ShowEmpty(string text, Color color)
    {
        _shown = null;
        _body.SuspendLayout();
        ClearBody();
        // 글 길이에 맞춰 카드 높이를 정한다(긴 안내도 잘리지 않게)
        var card = new Card { Dock = DockStyle.Top, Padding = new Padding(28, 24, 28, 20) };
        // 카드 여백 안쪽에 둔다(예전에는 카드 왼쪽 위 모서리에 붙어 있었음, 2026-12-15)
        var label = new Label { AutoSize = true, Text = text, Font = AppStyle.Font(11.5f), ForeColor = color, Margin = new Padding(0), Location = new Point(card.Padding.Left, card.Padding.Top) };
        card.Controls.Add(label);
        void FitEmpty(int outer)
        {
            int w = Math.Max(240, outer - card.Padding.Horizontal - 8);
            if (label.MaximumSize.Width == w) return;
            label.MaximumSize = new Size(w, 0);
            card.Height = Math.Max(120, label.GetPreferredSize(new Size(w, 0)).Height + card.Padding.Vertical + 4);
        }
        FitEmpty(_body.ClientSize.Width);
        card.Resize += (_, _) => FitEmpty(card.Width);
        _body.Controls.Add(card);
        _body.ResumeLayout();
    }

    private void ClearBody()
    {
        foreach (Control c in _body.Controls.Cast<Control>().ToList()) { _body.Controls.Remove(c); c.Dispose(); }
    }

    private void ShowResult(CloseList general, CloseList liquor, DateTime at)
    {
        _body.SuspendLayout();
        ClearBody();
        var flow = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false, Margin = new Padding(0), BackColor = AppStyle.PageBg };
        _shown = (general, liquor, at);
        _shownWidth = _body.ClientSize.Width;
        int width = Math.Clamp(_body.ClientSize.Width - SystemInformation.VerticalScrollBarWidth - 4, 520, 1200);   // 좁은 창에서도 가로 스크롤이 덜 생기게

        flow.Controls.Add(GeneralCard(general, width));
        flow.Controls.Add(LiquorCard(liquor, width));
        flow.Controls.Add(new Label
        {
            AutoSize = true, Margin = new Padding(4, 8, 0, 0), Font = AppStyle.Font(10f), ForeColor = AppStyle.Faint,
            Text = $"파트너포탈 직납 마감 내역 · {at:M/d HH:mm} 받음 · 조회만 했어요",
        });
        _body.Controls.Add(flow);
        _body.ResumeLayout();
    }

    private Control GeneralCard(CloseList list, int width)
    {
        var card = new Card { Width = width, Padding = new Padding(24, 18, 24, 20), Margin = new Padding(0, 0, 0, 14) };
        var flow = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false, Margin = new Padding(0) };
        flow.Controls.Add(new Label { AutoSize = true, Text = "일반상품", Font = AppStyle.Section(), ForeColor = AppStyle.TextPrimary, Margin = new Padding(0, 0, 0, 10) });

        if (list.Rows.Count == 0)
        {
            flow.Controls.Add(new Label { AutoSize = true, Font = AppStyle.Font(11f), ForeColor = AppStyle.TextSecondary, Margin = new Padding(0, 0, 0, 4),
                Text = "이 달 마감 내역이 없어요. 아직 마감 전인 달일 수 있어요." });
            return Fit(card, flow);
        }

        decimal Sum(Func<CloseRow, decimal> f) => list.Rows.Sum(f);
        var r0 = list.Rows[0];

        // 큰 숫자 카드 : 외상매입금(D) · 부가세(E) · 합계금액(F) · 총합계
        var big = new FlowLayoutPanel { AutoSize = true, WrapContents = true, MaximumSize = new Size(width - 48, 0), Margin = new Padding(0, 0, 0, 12) };
        big.Controls.Add(Stat("외상매입금 (D)", Sum(r => r.BuyAmt), null, AppStyle.Subtle, AppStyle.TextPrimary));
        big.Controls.Add(Stat("부가세 (E)", Sum(r => r.VatAmt), null, AppStyle.Subtle, AppStyle.TextPrimary));
        big.Controls.Add(Stat("합계금액 (F = D + E)", Sum(r => r.SumAmt), null, AppStyle.Subtle, AppStyle.TextPrimary));
        big.Controls.Add(Stat("총합계", Sum(r => r.TotalAmt), "포탈 화면의 총합계", AppStyle.AccentSoft, AppStyle.Accent));
        flow.Controls.Add(big);

        if (Sum(r => r.TotalAmt) != Sum(r => r.SumAmt))
            flow.Controls.Add(Note($"총합계가 합계금액과 {Sum(r => r.TotalAmt) - Sum(r => r.SumAmt):+#,0;-#,0}원 달라요. 장려금·물류비 등이 있는 달일 수 있어요. 실제 정산서와 대조해 주세요.",
                AppStyle.AttnBg, AppStyle.Attn, width));

        // 세부 금액 (0이 아닌 것만 진하게)
        var detail = new TableLayoutPanel { AutoSize = true, ColumnCount = 4, Margin = new Padding(0, 4, 0, 6) };
        void Pair(string name, decimal v)
        {
            detail.Controls.Add(new Label { AutoSize = true, Text = name, Font = AppStyle.Font(10.5f), ForeColor = AppStyle.TextSecondary, Margin = new Padding(0, 4, 16, 4) });
            detail.Controls.Add(new Label { AutoSize = true, Text = $"{v:#,0}원", Font = AppStyle.Font(10.5f, v != 0), ForeColor = v != 0 ? AppStyle.TextPrimary : AppStyle.Faint, Margin = new Padding(0, 4, 48, 4) });
        }
        Pair("과세상품 (A)", Sum(r => r.TaxAmt));
        Pair("장려금", Sum(r => r.Bonus));
        Pair("면세상품 (B)", Sum(r => r.FreeAmt));
        Pair("물류비", Sum(r => r.Logistics));
        Pair("영세상품 (C)", Sum(r => r.ZeroAmt));
        Pair("지원금", Sum(r => r.SubsAmt));
        flow.Controls.Add(detail);

        // 거래처 정보 한 줄
        var info = new List<string>();
        if (r0.CustName is not null) info.Add($"{r0.CustName}{(r0.CustCode is null ? "" : $" ({r0.CustCode})")}");
        if (r0.TaxType is not null) info.Add(r0.TaxType);
        if (DateText(r0.EvidenceDate) is { } ev) info.Add($"증빙일 {ev}");
        if (r0.AccountUnit is not null) info.Add($"회계지역 {r0.AccountUnit}");
        if (r0.PayCondition is not null) info.Add($"지급조건 {r0.PayCondition}");
        if (DateText(r0.CloseDate) is { } cd) info.Add($"마감일 {cd}");
        if (list.Rows.Count > 1) info.Add($"{list.Rows.Count}행 합계");
        flow.Controls.Add(new Label { AutoSize = true, MaximumSize = new Size(width - 48, 0), Text = string.Join("   ·   ", info), Font = AppStyle.Font(10f), ForeColor = AppStyle.TextSecondary, Margin = new Padding(0, 6, 0, 0) });

        return Fit(card, flow);
    }

    private Control LiquorCard(CloseList list, int width)
    {
        var card = new Card { Width = width, Padding = new Padding(24, 18, 24, 20), Margin = new Padding(0, 0, 0, 6) };
        var flow = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false, Margin = new Padding(0) };
        flow.Controls.Add(new Label { AutoSize = true, Text = $"주류 / 의약품{(list.Rows.Count > 0 ? $"  ·  {list.Rows.Count}건" : "")}", Font = AppStyle.Section(), ForeColor = AppStyle.TextPrimary, Margin = new Padding(0, 0, 0, 8) });
        if (list.Rows.Count == 0)
        {
            flow.Controls.Add(new Label { AutoSize = true, Text = "이 달 내역이 없어요.", Font = AppStyle.Font(10.5f), ForeColor = AppStyle.TextSecondary });
            return Fit(card, flow);
        }

        var grid = new DataGridView { Width = width - 48, Margin = new Padding(0) };
        AppStyle.StyleGrid(grid);
        grid.ReadOnly = true;
        grid.AllowUserToAddRows = false;
        grid.AllowUserToResizeRows = false;
        grid.RowHeadersVisible = false;
        grid.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
        void Col(string h, int w, bool money = false) => grid.Columns.Add(new DataGridViewTextBoxColumn
        {
            HeaderText = h, Width = w, SortMode = DataGridViewColumnSortMode.NotSortable,
            AutoSizeMode = w == 0 ? DataGridViewAutoSizeColumnMode.Fill : DataGridViewAutoSizeColumnMode.None,
            DefaultCellStyle = money ? new DataGridViewCellStyle { Alignment = DataGridViewContentAlignment.MiddleRight, Format = "#,0" } : new DataGridViewCellStyle(),
        });
        Col("점포", 0); Col("계약번호", 120); Col("계약타입", 110); Col("외상매입금", 130, true); Col("부가세", 110, true); Col("합계금액", 140, true);
        foreach (var r in list.Rows)
            grid.Rows.Add($"{r.StoreName} {(r.StoreCode is null ? "" : $"({r.StoreCode})")}".Trim(), r.ContractNo ?? "", r.ContractType ?? "", r.BuyAmt, r.VatAmt, r.SumAmt);
        grid.Rows.Add("합계", "", "", list.Rows.Sum(r => r.BuyAmt), list.Rows.Sum(r => r.VatAmt), list.Rows.Sum(r => r.SumAmt));
        grid.Rows[^1].DefaultCellStyle.Font = AppStyle.Font(10.5f, true);
        grid.Height = grid.ColumnHeadersHeight + grid.Rows.Cast<DataGridViewRow>().Sum(r => r.Height) + 4;
        grid.ClearSelection();
        flow.Controls.Add(grid);
        return Fit(card, flow);
    }

    /// <summary>카드에 내용을 넣고 높이를 내용에 맞춘다.</summary>
    private static Card Fit(Card card, Control content)
    {
        card.Controls.Add(content);
        card.Height = content.GetPreferredSize(new Size(card.Width - card.Padding.Horizontal, 0)).Height + card.Padding.Vertical;
        return card;
    }

    private static Control Stat(string title, decimal value, string? sub, Color fill, Color fore)
    {
        // 금액이 커도 잘리지 않게 글 폭을 재서 칸을 넓힌다 (UI 점검 2026-12-15)
        var text = $"{value:#,0}원";
        var valueFont = AppStyle.Font(17f, true);
        int need = Math.Max(TextRenderer.MeasureText(text, valueFont).Width, TextRenderer.MeasureText(title, AppStyle.Font(10f, true)).Width);
        var p = new Panel { Width = Math.Max(214, need + 16 + 12 + 8), Height = 108, BackColor = fill, Margin = new Padding(0, 0, 12, 8), Padding = new Padding(16, 12, 12, 10) };
        p.Controls.Add(new Label { Dock = DockStyle.Fill, Text = text, Font = valueFont, ForeColor = fore, BackColor = fill, TextAlign = ContentAlignment.MiddleLeft });
        if (sub is not null)
            p.Controls.Add(new Label { Dock = DockStyle.Bottom, Height = 20, Text = sub, Font = AppStyle.Font(10f), ForeColor = AppStyle.TextSecondary, BackColor = fill });
        p.Controls.Add(new Label { Dock = DockStyle.Top, Height = 22, Text = title, Font = AppStyle.Font(10f, true), ForeColor = AppStyle.TextSecondary, BackColor = fill });
        return p;
    }

    private static Control Note(string text, Color fill, Color fore, int width) => new Label
    {
        AutoSize = true, MaximumSize = new Size(width - 48, 0), Text = text, Font = AppStyle.Font(10f), ForeColor = fore, BackColor = fill,
        Padding = new Padding(12, 8, 12, 8), Margin = new Padding(0, 0, 0, 10),
    };

    private static string? DateText(string? yyyymmdd) =>
        yyyymmdd is { Length: 8 } && DateOnly.TryParseExact(yyyymmdd, "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d)
            ? $"{d.Year}-{d.Month:00}-{d.Day:00}" : null;
}
