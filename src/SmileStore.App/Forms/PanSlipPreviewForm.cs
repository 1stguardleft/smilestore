using SmileStore.Core.Course;

namespace SmileStore.App.Forms;

/// <summary>
/// 미리 보기 창에서 할 수 있는 일 (부르는 쪽이 정함). Target = 넣을 판매박사 DB 설명(서버 주소:경로).
/// CanInsert가 false면 미리 보기만(DisabledReason을 보여 줌). Inserted = 이 날짜·코스에 이 프로그램으로 넣어 지금 판매박사에 있는 전표 수,
/// Gone = 이 프로그램으로 넣었지만 판매박사에서 지워진 것을 이번에 확인한 전표 수.
/// [넣은 전표 지우기]는 뺐음(2026-12-13 사용자 요청 : 전표 정리는 판매박사에서 직접).
/// </summary>
internal sealed record PanSlipActions(
    bool CanInsert, string? DisabledReason, string Target, int Inserted, decimal InsertedTotal, int Gone,
    Func<IWin32Window, IProgress<string>, Task<string?>> InsertAsync,
    SmileStore.Core.Logging.AppLog Log,
    Action Cancelled,
    Action<IWin32Window> OpenHistory);

/// <summary>
/// 판매박사 전표 미리 보기·넣기 (requirement 8.7) : 발주서 출고·반품으로 만들 판매 전표를 보여 주고, 허용된 경우 판매박사에 넣는다.
/// 위 = 전표 목록(매장 × 입고/반품), 아래 = 고른 전표의 품목 줄 · 판매박사에 쓸 칸 · 확인할 것.
/// 넣기는 설정에서 서버 접속 + '전표 넣기'를 켰을 때만(2026-12-13 2단계, 시험용 복사본으로 검증 중).
/// </summary>
internal sealed class PanSlipPreviewForm : Form
{
    private readonly PanSlipPlan _plan;
    private readonly PanSlipActions _actions;
    private readonly DataGridView _slips = NewGrid();
    private readonly DataGridView _lines = NewGrid();
    private readonly DataGridView _cols = NewGrid();
    private readonly DataGridView _notes = NewGrid();
    private bool _busy;
    private AntdUI.Button? _insertBtn;
    private bool _insertAllowed;

    public PanSlipPreviewForm(PanSlipPlan plan, string courseName, string dbText, PanSlipActions actions)
    {
        _plan = plan;
        _actions = actions;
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
            AutoSize = true, Font = AppStyle.Font(10.5f, true), Padding = new Padding(10, 6, 10, 6), Margin = new Padding(0, 4, 0, 6),
            ForeColor = actions.CanInsert ? AppStyle.CheckRedText : AppStyle.Attn,
            BackColor = actions.CanInsert ? AppStyle.CheckRedBg : AppStyle.AttnBadgeBg,
            Text = actions.CanInsert
                ? $"넣을 곳 : {actions.Target}\n넣는 동안 판매박사에서 전표를 입력하지 마세요."
                : "미리 보기만 해요. 판매박사 DB에는 아무것도 넣지 않아요." + (actions.DisabledReason is { } why ? $"\n{why}" : ""),
        });
        if (actions.Inserted > 0)
            top.Controls.Add(new Label
            {
                AutoSize = true, Font = AppStyle.Font(10.5f, true), ForeColor = AppStyle.OkGreenText, BackColor = AppStyle.OkGreenBg,
                Padding = new Padding(10, 6, 10, 6), Margin = new Padding(0, 0, 0, 6),
                Text = $"이 날짜·코스는 이 프로그램으로 넣은 전표 {actions.Inserted}장({actions.InsertedTotal:N0}원)이 판매박사에 있어요. 그 매장은 다시 넣지 않아요.\n" +
                       "다시 넣으려면 판매박사에서 그 전표를 지운 뒤 이 창을 다시 열어 주세요.",
            });
        if (actions.Gone > 0)
            top.Controls.Add(new Label
            {
                AutoSize = true, Font = AppStyle.Font(10.5f, true), ForeColor = AppStyle.Attn, BackColor = AppStyle.AttnBadgeBg,
                Padding = new Padding(10, 6, 10, 6), Margin = new Padding(0, 0, 0, 6),
                Text = $"이 프로그램으로 넣었던 전표 {actions.Gone}장이 판매박사에서 지워진 것을 확인했어요. 그 매장은 다시 넣을 수 있어요.",
            });
        top.Controls.Add(new Label
        {
            AutoSize = true, Font = AppStyle.Font(9.5f), ForeColor = AppStyle.TextSecondary, Margin = new Padding(0, 0, 0, 10),
            Text = $"계산 기준 : {dbText} · 번호·미수 잔액은 이 자료 기준 예상값이에요 (넣을 때 다시 읽어 같은지 확인)",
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
        int count = toInsert.Count;
        var insert = AppStyle.PineButton(actions.CanInsert && count > 0
            ? $"판매박사에 넣기 ({count}장, {toInsert.Sum(s => s.Total):N0}원)"
            : actions.CanInsert ? "넣을 전표 없음" : "판매박사에 넣기 (꺼져 있음)");
        insert.Height = 44; AppStyle.FitWidth(insert, 40);
        insert.Enabled = _insertAllowed = actions.CanInsert && count > 0;
        _insertBtn = insert;
        insert.Margin = new Padding(0, 0, 10, 0);
        insert.Click += async (_, _) => await RunAsync(insert, () => InsertAsync(insert));
        var history = AppStyle.SecondaryButton("전송 이력 보기");
        history.Height = 44; AppStyle.FitWidth(history, 40); history.Margin = new Padding(0, 0, 10, 0);
        history.Click += (_, _) => _actions.OpenHistory(this);
        bar.Controls.Add(close);
        bar.Controls.Add(insert);
        bar.Controls.Add(history);
        CancelButton = close;
        FormClosing += (_, e) => { if (_busy) e.Cancel = true; };   // 넣는 중에는 닫지 않음

        Controls.Add(split);
        Controls.Add(top);
        Controls.Add(bar);
        Shown += (_, _) =>
        {
            split.SplitterDistance = Math.Max(160, split.Height / 2);
            if (_slips.Rows.Count > 0) { _slips.Rows[0].Selected = true; ShowSlip(); }
        };
    }

    /// <summary>[판매박사에 넣기] : 한 번 더 묻고 넣는다.</summary>
    private Task<string?> InsertAsync(AntdUI.Button button)
    {
        var list = _plan.ToInsert.ToList();
        int ins = list.Count(s => s.Kind == PanSlipKind.입고), ret = list.Count - ins;
        if (!Ui.Confirm(this,
                $"판매박사에 전표 {list.Count}장을 넣을까요?\n\n" +
                $"· 날짜 {_plan.Date:yyyy-MM-dd} · 입고 {ins}장 · 반품 {ret}장 · 합계 {list.Sum(s => s.Total):N0}원\n" +
                $"· 넣을 곳 : {_actions.Target}\n\n" +
                "넣기 직전에 판매박사를 다시 읽어 미리 보기와 같을 때만 넣어요.\n" +
                "넣는 동안 판매박사에서 전표를 입력하지 마세요."))
        {
            _actions.Log.Info($"판매박사 전표 넣기 확인 창 : 사용자가 넣지 않음 ({_plan.Date:yyyy-MM-dd} {list.Count}장)");
            _actions.Cancelled();
            return Task.FromResult<string?>(null);
        }
        _actions.Log.Info($"판매박사 전표 넣기 확인 창 : 사용자가 넣기로 함 ({_plan.Date:yyyy-MM-dd} 입고 {ins} · 반품 {ret} · {list.Sum(s => s.Total):N0}원 → {_actions.Target})");
        var progress = new Progress<string>(s => button.Text = s);
        return _actions.InsertAsync(this, progress);
    }

    /// <summary>넣기·지우기 실행 : 버튼을 막고, 끝나면 결과를 보여 주고 창을 닫는다(다시 열면 새 상태로 보임).</summary>
    private async Task RunAsync(AntdUI.Button button, Func<Task<string?>> work)
    {
        if (_busy) return;
        _busy = true;
        var old = button.Text;
        foreach (Control c in button.Parent!.Controls) c.Enabled = false;
        UseWaitCursor = true;
        try
        {
            var done = await work();
            if (done is null) return;   // 취소
            UseWaitCursor = false;
            Ui.Info(this, done);
            _busy = false;
            DialogResult = DialogResult.OK;
            Close();
        }
        catch (Exception ex)
        {
            UseWaitCursor = false;
            _actions.Log.Error("판매박사 전표 미리 보기 창 작업", ex);
            Ui.Error(this, $"판매박사 전표 작업 중 문제가 발생했습니다.\n\n{ex.Message}\n\n문제가 계속되면 개발자에게 logs 폴더의 기록을 전달해 주세요.");
        }
        finally
        {
            _busy = false;
            UseWaitCursor = false;
            if (!IsDisposed)
            {
                button.Text = old;
                foreach (Control c in button.Parent!.Controls) c.Enabled = true;
                if (_insertBtn is not null) _insertBtn.Enabled = _insertAllowed;
            }
        }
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
