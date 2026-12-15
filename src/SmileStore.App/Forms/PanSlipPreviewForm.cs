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
/// 위 = 안내·요약, 가운데 = 전표 목록(매장 × 입고/반품), 아래 = 고른 전표의 품목 · 확인할 것(있을 때만).
/// 2026-12-15 : 동작 확인을 마쳐 검증용 내용(예상 번호·전표 이름·미수·판매박사에 쓸 칸 탭·숫자 카드)은 화면에서 뺌. 예상 번호·미수는 미리 보기·넣기 로그에 남음.
/// 넣기는 설정에서 서버 접속 + '전표 넣기'를 켰을 때만(2026-12-13 2단계, 시험용 복사본으로 검증 중).
/// </summary>
internal sealed class PanSlipPreviewForm : Form
{
    private readonly PanSlipPlan _plan;
    private readonly PanSlipActions _actions;
    private readonly DataGridView _slips = NewGrid();
    private readonly DataGridView _lines = NewGrid();
    private readonly DataGridView _notes = NewGrid();
    private bool _busy;
    private Label? _linesTitle;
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

        // 위 : 제목 · 자료 기준(작은 글씨) · 꼭 알아야 할 안내만 · 한 줄 요약 (2026-12-15 화면 정리 : 검증용 칸·카드는 뺌)
        var top = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false };
        top.Controls.Add(new Label
        {
            AutoSize = true, Font = AppStyle.Font(15f, true), ForeColor = AppStyle.TextPrimary, Margin = new Padding(0, 0, 0, 2),
            Text = $"{plan.Date:M월 d일} ({DayText.Short(plan.Date.DayOfWeek)}) · {courseName} · 판매박사 전표",
        });
        top.Controls.Add(new Label
        {
            // 자료 기준·넣을 곳은 꼭 읽어야 하므로 보통 크기 굵은 글씨, 길면 줄 바꿈 (UI 점검 2026-12-15)
            AutoSize = true, MaximumSize = new Size(ClientSize.Width - Padding.Horizontal - 10, 0),
            Font = AppStyle.Font(10.5f, true), ForeColor = AppStyle.TextSecondary, Margin = new Padding(1, 0, 0, 8),
            Text = $"계산 기준 : {dbText}" + (actions.CanInsert ? $"\n넣을 곳 : {actions.Target}" : ""),
        });
        if (!actions.CanInsert)
            top.Controls.Add(Notice("미리 보기만 할 수 있어요." + (actions.DisabledReason is { } why ? $" {why}" : ""), AppStyle.Attn, AppStyle.AttnBadgeBg));
        if (actions.Inserted > 0)
            top.Controls.Add(Notice($"이미 넣은 전표 {actions.Inserted}장({actions.InsertedTotal:N0}원)이 판매박사에 있어요. 그 매장은 다시 넣지 않아요. " +
                                    "다시 넣으려면 판매박사에서 지운 뒤 이 창을 다시 열어 주세요.", AppStyle.OkGreenText, AppStyle.OkGreenBg));
        if (actions.Gone > 0)
            top.Controls.Add(Notice($"넣었던 전표 {actions.Gone}장이 판매박사에서 지워진 것을 확인했어요. 그 매장은 다시 넣을 수 있어요.", AppStyle.Attn, AppStyle.AttnBadgeBg));

        var summary = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0, 4, 0, 10) };
        summary.Controls.Add(Chip($"입고 {ins.Count}장 · {ins.Sum(s => s.Total):N0}원", AppStyle.Accent, AppStyle.AccentSoft));
        summary.Controls.Add(Chip($"반품 {ret.Count}장 · {ret.Sum(s => s.Total):N0}원", AppStyle.CheckRedText, AppStyle.CheckRedBg));
        if (blocked > 0) summary.Controls.Add(Chip($"넣지 않음 {blocked}장", AppStyle.Attn, AppStyle.AttnBadgeBg));
        if (plan.Notes.Count > 0) summary.Controls.Add(Chip($"확인할 것 {plan.Notes.Count}건", AppStyle.Attn, AppStyle.AttnBadgeBg));
        top.Controls.Add(summary);

        // 가운데 위 : 전표 목록 (코스 순서 = 넣는 순서)
        Columns(_slips, ("매장", 30), ("구분", 8), ("품목", 7), ("수량", 7), ("금액", 13), ("상태", 35));
        foreach (int c in new[] { 2, 3, 4 }) _slips.Columns[c].DefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleRight;
        foreach (var s in plan.Slips)
        {
            int r = _slips.Rows.Add(s.StoreName, s.Kind.ToString(), s.Lines.Count, s.TotalQty, s.Total.ToString("N0"), s.Blocker ?? "넣을 전표");
            var row = _slips.Rows[r];
            row.Tag = s;
            var kind = row.Cells[1].Style;
            (kind.BackColor, kind.ForeColor) = s.Kind == PanSlipKind.입고 ? (AppStyle.AccentSoft, AppStyle.Accent) : (AppStyle.CheckRedBg, AppStyle.CheckRedText);
            kind.SelectionBackColor = kind.BackColor; kind.SelectionForeColor = kind.ForeColor;
            if (s.Blocked) { row.DefaultCellStyle.ForeColor = AppStyle.Faint; row.Cells[5].Style.ForeColor = AppStyle.Attn; }
        }
        _slips.SelectionChanged += (_, _) => ShowSlip();

        // 가운데 아래 : 고른 전표의 품목 (+ 확인할 것이 있으면 오른쪽에)
        Columns(_lines, ("상품", 46), ("수량", 14), ("단가", 18), ("금액", 22));
        foreach (int c in new[] { 1, 2, 3 }) _lines.Columns[c].DefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleRight;
        Columns(_notes, ("매장", 30), ("품목", 25), ("내용", 45));
        foreach (var x in plan.Notes) _notes.Rows.Add(x.Store, x.Item, x.Message);

        var split = new SplitContainer { Dock = DockStyle.Fill, Orientation = Orientation.Horizontal, SplitterWidth = 8 };
        split.Panel1.Controls.Add(_slips);
        split.Panel1.Controls.Add(Heading($"전표 {plan.Slips.Count}장 · 위에서부터 넣어요 · 줄을 고르면 아래에 품목이 보여요"));
        _slips.BringToFront();
        _linesTitle = Heading("품목");
        var linesBox = new Panel { Dock = DockStyle.Fill };
        linesBox.Controls.Add(_lines);
        linesBox.Controls.Add(_linesTitle);
        _lines.BringToFront();
        if (plan.Notes.Count == 0) split.Panel2.Controls.Add(linesBox);
        else
        {
            var side = new SplitContainer { Dock = DockStyle.Fill, Orientation = Orientation.Vertical, SplitterWidth = 8 };
            side.Panel1.Controls.Add(linesBox);
            side.Panel2.Controls.Add(_notes);
            side.Panel2.Controls.Add(Heading($"확인할 것 {plan.Notes.Count}건 (빠지는 품목 등)", AppStyle.Attn));
            _notes.BringToFront();
            split.Panel2.Controls.Add(side);
            Shown += (_, _) => side.SplitterDistance = Math.Max(200, side.Width * 55 / 100);
        }

        var bar = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 60, FlowDirection = FlowDirection.RightToLeft, Padding = new Padding(0, 10, 0, 0) };
        var close = AppStyle.SecondaryButton("닫기"); close.Width = 110; close.Height = 44; close.DialogResult = DialogResult.OK;
        int count = toInsert.Count;
        var insert = AppStyle.PineButton(actions.CanInsert && count > 0
            ? $"판매박사에 넣기 ({count}장, {toInsert.Sum(s => s.Total):N0}원)"
            : actions.CanInsert ? "넣을 전표 없음" : "판매박사에 넣기 (꺼져 있음)");
        insert.Height = 44; AppStyle.FitWidth(insert, 48);
        insert.Enabled = _insertAllowed = actions.CanInsert && count > 0;
        _insertBtn = insert;
        insert.Margin = new Padding(0, 0, 10, 0);
        insert.Click += async (_, _) => await RunAsync(insert, () => InsertAsync(insert));
        var history = AppStyle.SecondaryButton("전송 이력 보기");
        history.Height = 44; AppStyle.FitWidth(history, 48); history.Margin = new Padding(0, 0, 10, 0);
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
            split.SplitterDistance = Math.Max(160, split.Height * 55 / 100);
            if (_slips.Rows.Count > 0) { _slips.Rows[0].Selected = true; ShowSlip(); }
        };
    }

    /// <summary>[판매박사에 넣기] : 한 번 더 묻고 넣는다.</summary>
    private Task<string?> InsertAsync(AntdUI.Button button)
    {
        var list = _plan.ToInsert.ToList();
        int ins = list.Count(s => s.Kind == PanSlipKind.입고), ret = list.Count - ins;
        // 판매박사 DB를 바꾸는 일 : 빨간 버튼 확인 창, 처음 포커스는 [취소] (UI 점검 2026-12-15)
        if (!Ui.ConfirmDanger(this, "판매박사에 전표 넣기",
                $"판매박사에 전표 {list.Count}장({list.Sum(s => s.Total):N0}원)을 넣을까요?\n" +
                "넣은 전표는 판매박사 화면에서 직접 지워야 해요.\n\n" +
                $"· 날짜 {_plan.Date:M월 d일} · 입고 {ins}장 · 반품 {ret}장\n" +
                $"· 넣을 곳 : {_actions.Target}\n\n" +
                "넣기 직전에 판매박사를 다시 읽어 미리 보기와 같을 때만 넣어요.\n" +
                "넣는 동안 판매박사에서 전표를 입력하지 마세요.", "판매박사에 넣기"))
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
            Ui.Error(this, "판매박사 전표를 넣는 중 문제가 생겼어요.\n판매박사에서 전표가 들어갔는지 먼저 확인해 주세요. 계속되면 개발자에게 알려 주세요 (문제 기록에 남겨 두었어요).");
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
        if (_slips.SelectedRows.Count == 0 || _slips.SelectedRows[0].Tag is not PanPlannedSlip s) { _linesTitle!.Text = "품목"; return; }
        _linesTitle!.Text = $"품목 · {s.StoreName} {s.Kind}" + (s.Blocked ? $" (넣지 않음 : {s.Blocker})" : "");
        foreach (var l in s.Lines)
            _lines.Rows.Add(l.ProductName, l.Qty, l.Price.ToString("N0"), l.Amount.ToString("N0"));
        int r = _lines.Rows.Add("합계", s.TotalQty, "", s.Total.ToString("N0"));
        _lines.Rows[r].DefaultCellStyle.Font = AppStyle.Font(10f, true);
        _lines.ClearSelection();
    }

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

    private static Label Heading(string text, Color? fore = null) => new()
    {
        Dock = DockStyle.Top, Height = 28, Font = AppStyle.Font(11f, true), ForeColor = fore ?? AppStyle.TextPrimary, Text = text,
    };

    /// <summary>꼭 알아야 할 안내 한 줄(색 띠).</summary>
    private Label Notice(string text, Color fore, Color back) => new()
    {
        AutoSize = true, MaximumSize = new Size(ClientSize.Width - Padding.Horizontal - 10, 0), Font = AppStyle.Font(10.5f, true), ForeColor = fore, BackColor = back,
        Padding = new Padding(10, 6, 10, 6), Margin = new Padding(0, 0, 0, 6), Text = text,
    };

    /// <summary>요약 한 칸(작은 색 띠).</summary>
    private static Label Chip(string text, Color fore, Color back) => new()
    {
        AutoSize = true, Font = AppStyle.Font(11f, true), ForeColor = fore, BackColor = back,
        Padding = new Padding(12, 6, 12, 6), Margin = new Padding(0, 0, 8, 0), Text = text,
    };
}
