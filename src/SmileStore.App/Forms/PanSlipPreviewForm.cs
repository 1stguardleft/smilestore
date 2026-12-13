using SmileStore.Core.Course;

namespace SmileStore.App.Forms;

/// <summary>
/// 판매박사 전표 미리 보기 (requirement 8.7, 2026-12-13 1단계) : 발주서 출고·반품으로 만들 판매 전표를 보여 준다.
/// 위 = 전표 목록(매장 × 입고/반품), 아래 = 고른 전표의 품목 줄 · 판매박사에 쓸 칸 · 확인할 것.
/// 지금은 미리 보기만 하고 판매박사 DB에는 넣지 않는다([판매박사에 넣기]는 꺼져 있음).
/// </summary>
internal sealed class PanSlipPreviewForm : Form
{
    private readonly PanSlipPlan _plan;
    private readonly DataGridView _slips = NewGrid();
    private readonly DataGridView _lines = NewGrid();
    private readonly DataGridView _cols = NewGrid();
    private readonly DataGridView _notes = NewGrid();

    public PanSlipPreviewForm(PanSlipPlan plan, string courseName, string dbText)
    {
        _plan = plan;
        Text = Ui.Title + " - 판매박사 전표 미리 보기";
        if (AppStyle.AppIcon is { } icon) Icon = icon;
        StartPosition = FormStartPosition.CenterParent;
        ShowInTaskbar = false;
        BackColor = Color.White;
        Font = AppStyle.Body();
        MinimumSize = new Size(900, 600);
        var area = Screen.PrimaryScreen?.WorkingArea ?? new Rectangle(0, 0, 1280, 860);
        ClientSize = new Size(Math.Min(1200, area.Width - 60), Math.Min(800, area.Height - 60));
        Padding = new Padding(24, 18, 24, 14);

        var toInsert = plan.ToInsert.ToList();
        var ins = toInsert.Where(s => s.Kind == PanSlipKind.입고).ToList();
        var ret = toInsert.Where(s => s.Kind == PanSlipKind.반품).ToList();
        int blocked = plan.Slips.Count(s => s.Blocked);

        var top = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false };
        top.Controls.Add(new Label
        {
            AutoSize = true, Font = AppStyle.Font(15f, true), ForeColor = AppStyle.TextPrimary, Margin = new Padding(0, 0, 0, 4),
            Text = $"판매박사 전표 미리 보기 · {plan.Date:yyyy-MM-dd} ({DayText.Short(plan.Date.DayOfWeek)}) · {courseName}",
        });
        top.Controls.Add(new Label
        {
            AutoSize = true, Font = AppStyle.Font(10.5f, true), ForeColor = AppStyle.Attn, BackColor = AppStyle.AttnBadgeBg,
            Padding = new Padding(10, 6, 10, 6), Margin = new Padding(0, 4, 0, 6),
            Text = "미리 보기만 해요. 판매박사 DB에는 아무것도 넣지 않아요 (넣기는 다음 단계).",
        });
        top.Controls.Add(new Label
        {
            AutoSize = true, Font = AppStyle.Font(9.5f), ForeColor = AppStyle.TextSecondary, Margin = new Padding(0, 0, 0, 10),
            Text = $"계산 기준 : {dbText} · 번호·미수 잔액은 이 자료 기준 예상값이에요 (실제로 넣을 때 다시 계산)",
        });
        var cards = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0, 0, 0, 12) };
        cards.Controls.Add(Card("입고 전표", $"{ins.Count}장", $"{ins.Sum(s => s.Total):N0}원", AppStyle.AccentSoft, AppStyle.Accent));
        cards.Controls.Add(Card("반품 전표", $"{ret.Count}장", $"{ret.Sum(s => s.Total):N0}원", AppStyle.CheckRedBg, AppStyle.CheckRedText));
        cards.Controls.Add(Card("넣지 않는 전표", $"{blocked}장", "이미 있는 전표", blocked > 0 ? AppStyle.AttnBadgeBg : Subtle, blocked > 0 ? AppStyle.Attn : AppStyle.TextPrimary));
        cards.Controls.Add(Card("확인할 것", $"{plan.Notes.Count}건", "빠진 품목 등", plan.Notes.Count > 0 ? AppStyle.AttnBadgeBg : Subtle, plan.Notes.Count > 0 ? AppStyle.Attn : AppStyle.TextPrimary));
        top.Controls.Add(cards);

        // 위 : 전표 목록 / 아래 : 탭(품목 줄 · 판매박사에 쓸 칸 · 확인할 것)
        Columns(_slips, ("순서", 6), ("매장", 20), ("구분", 7), ("예상 번호", 9), ("전표 이름", 20), ("품목", 6), ("수량", 6), ("금액", 10), ("미수 (넣기 전 → 뒤)", 18), ("상태", 22));
        foreach (int c in new[] { 3, 5, 6, 7 }) _slips.Columns[c].DefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleRight;
        int n = 0;
        foreach (var s in plan.Slips)
        {
            int r = _slips.Rows.Add(++n, s.StoreName, s.Kind.ToString(), s.ExpectedId == 0 ? "-" : s.ExpectedId.ToString(), s.Name,
                s.Lines.Count, s.TotalQty, s.Total.ToString("N0"), $"{s.BalanceBefore:N0} → {(s.Blocked ? "-" : s.BalanceAfter.ToString("N0"))}",
                s.Blocker ?? "넣을 전표");
            var row = _slips.Rows[r];
            row.Tag = s;
            var kind = row.Cells[2].Style;
            (kind.BackColor, kind.ForeColor) = s.Kind == PanSlipKind.입고 ? (AppStyle.AccentSoft, AppStyle.Accent) : (AppStyle.CheckRedBg, AppStyle.CheckRedText);
            kind.SelectionBackColor = kind.BackColor; kind.SelectionForeColor = kind.ForeColor;
            if (s.Blocked) { row.DefaultCellStyle.ForeColor = AppStyle.Faint; row.Cells[9].Style.ForeColor = AppStyle.Attn; }
        }
        _slips.SelectionChanged += (_, _) => ShowSlip();

        Columns(_lines, ("줄", 5), ("예상 번호", 9), ("판매박사 상품", 22), ("발주서 품목", 14), ("수량", 7), ("단가", 9), ("금액", 10), ("소비자가 (GUGAEK)", 11), ("단위", 6));
        foreach (int c in new[] { 1, 4, 5, 6 }) _lines.Columns[c].DefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleRight;
        Columns(_cols, ("판매박사 칸", 35), ("넣을 값", 65));
        Columns(_notes, ("매장", 25), ("발주서 품목", 20), ("내용", 55));
        foreach (var x in plan.Notes) _notes.Rows.Add(x.Store, x.Item, x.Message);

        var tabs = new TabControl { Dock = DockStyle.Fill, Font = AppStyle.Font(10f) };
        tabs.TabPages.Add(Page("품목 줄", _lines));
        tabs.TabPages.Add(Page("판매박사에 쓸 칸 (전표 머리 · 함께 고칠 값)", _cols));
        tabs.TabPages.Add(Page($"확인할 것 ({plan.Notes.Count})", _notes));

        var split = new SplitContainer { Dock = DockStyle.Fill, Orientation = Orientation.Horizontal, SplitterWidth = 8 };
        split.Panel1.Controls.Add(_slips);
        split.Panel1.Controls.Add(new Label { Dock = DockStyle.Top, Height = 28, Font = AppStyle.Font(11f, true), ForeColor = AppStyle.TextPrimary, Text = $"전표 {plan.Slips.Count}장 (코스 순서 = 넣는 순서) · 줄을 고르면 아래에 자세히 보여요" });
        _slips.BringToFront();
        split.Panel2.Controls.Add(tabs);

        var bar = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 60, FlowDirection = FlowDirection.RightToLeft, Padding = new Padding(0, 10, 0, 0) };
        var close = AppStyle.SecondaryButton("닫기"); close.Width = 110; close.Height = 44; close.DialogResult = DialogResult.OK;
        var insert = AppStyle.PineButton("판매박사에 넣기 (준비 중)"); insert.Height = 44; AppStyle.FitWidth(insert, 40); insert.Enabled = false;
        insert.Margin = new Padding(0, 0, 10, 0);
        bar.Controls.Add(close);
        bar.Controls.Add(insert);
        CancelButton = close;

        Controls.Add(split);
        Controls.Add(top);
        Controls.Add(bar);
        Shown += (_, _) =>
        {
            split.SplitterDistance = Math.Max(160, split.Height / 2);
            if (_slips.Rows.Count > 0) { _slips.Rows[0].Selected = true; ShowSlip(); }
        };
    }

    private void ShowSlip()
    {
        _lines.Rows.Clear();
        _cols.Rows.Clear();
        if (_slips.SelectedRows.Count == 0 || _slips.SelectedRows[0].Tag is not PanPlannedSlip s) return;
        foreach (var l in s.Lines)
            _lines.Rows.Add(l.No, l.ExpectedId == 0 ? "-" : l.ExpectedId.ToString(), l.ProductName, l.OrderItem, l.Qty, l.Price.ToString("N0"),
                l.Amount.ToString("N0"), l.Consumer, l.Unit);
        foreach (var (c, v) in PanSlipPlanner.HeaderColumns(s, _plan.Date)) _cols.Rows.Add("PANMAETOP." + c, v);
        if (!s.Blocked)
            foreach (var (c, v) in PanSlipPlanner.SideEffects(s, DateOnly.FromDateTime(DateTime.Today)))
            {
                int r = _cols.Rows.Add(c, v);
                _cols.Rows[r].DefaultCellStyle.BackColor = AppStyle.AttnBadgeBg;
            }
        _lines.ClearSelection();
        _cols.ClearSelection();
    }

    private static readonly Color Subtle = Color.FromArgb(0xF6, 0xF7, 0xF9);

    private static DataGridView NewGrid()
    {
        var g = new DataGridView();
        AppStyle.StyleGrid(g);
        g.Dock = DockStyle.Fill;
        g.ReadOnly = true;
        g.AllowUserToAddRows = false;
        g.AllowUserToDeleteRows = false;
        g.AllowUserToResizeRows = false;
        g.RowHeadersVisible = false;
        g.MultiSelect = false;
        g.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
        g.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill;
        g.DefaultCellStyle.WrapMode = DataGridViewTriState.True;
        g.AutoSizeRowsMode = DataGridViewAutoSizeRowsMode.AllCells;
        return g;
    }

    private static void Columns(DataGridView g, params (string Title, float Weight)[] cols)
    {
        foreach (var (t, w) in cols)
            g.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = t, FillWeight = w, SortMode = DataGridViewColumnSortMode.NotSortable });
    }

    private static TabPage Page(string title, Control c)
    {
        var p = new TabPage(title) { BackColor = Color.White, Padding = new Padding(4) };
        p.Controls.Add(c);
        return p;
    }

    private static Control Card(string title, string value, string sub, Color fill, Color fore)
    {
        var p = new Panel { Width = 170, Height = 96, BackColor = fill, Margin = new Padding(0, 0, 10, 0), Padding = new Padding(14, 8, 10, 8) };
        p.Controls.Add(new Label { Dock = DockStyle.Fill, Text = value, Font = AppStyle.Font(18f, true), ForeColor = fore, BackColor = fill, TextAlign = ContentAlignment.MiddleLeft });
        p.Controls.Add(new Label { Dock = DockStyle.Bottom, Height = 20, Text = sub, Font = AppStyle.Font(9f), ForeColor = AppStyle.TextSecondary, BackColor = fill });
        p.Controls.Add(new Label { Dock = DockStyle.Top, Height = 20, Text = title, Font = AppStyle.Font(10f, true), ForeColor = AppStyle.TextSecondary, BackColor = fill });
        return p;
    }
}
