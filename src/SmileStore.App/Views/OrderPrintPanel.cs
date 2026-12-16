using SmileStore.App.Controls;
using SmileStore.App.Printing;
using SmileStore.Core.Course;
using SmileStore.Core.Excel;
using SmileStore.Core.IO;
using SmileStore.Core.Storage;

namespace SmileStore.App.Views;

/// <summary>
/// 발주서 출력 (requirement 8.5·8.6) : 배송 날짜 → 그 요일 코스 목록 → [발주서 작성하기](재고·반품·출고 채우고 인쇄) / [엑셀로 저장](코스마다 1개, 채운 값 포함).
/// </summary>
internal sealed class OrderPrintPanel : UserControl
{
    private readonly AppHost _host;
    private readonly CourseRepository _repo;
    private readonly CourseCatalog _catalog;

    private readonly DateBox _date = new(12f) { Size = new Size(160, 40) };
    private readonly Label _dateText = new() { AutoSize = true, Font = AppStyle.Font(21f, true), ForeColor = AppStyle.TextPrimary, Anchor = AnchorStyles.Left, Margin = new Padding(16, 0, 0, 0) };
    private readonly Panel _notice = new() { Dock = DockStyle.Fill, Margin = new Padding(0) };
    private readonly Label _listTitle = new() { Dock = DockStyle.Top, Height = 34, Font = AppStyle.Section(), ForeColor = AppStyle.TextPrimary, TextAlign = ContentAlignment.MiddleLeft };
    private readonly Label _itemsInfo = new() { Dock = DockStyle.Top, Height = 26, Font = AppStyle.Small(), ForeColor = AppStyle.TextSecondary };
    private readonly DataGridView _grid = new();
    private readonly Label _result = new() { AutoSize = true, Font = AppStyle.Font(10f), ForeColor = AppStyle.OkGreenText, Margin = new Padding(0, 14, 0, 0) };

    private List<CourseEntry> _dayCourses = [];
    private IReadOnlyList<OrderItem> _items = [];
    private const int ColCheck = 0;

    public OrderPrintPanel(AppHost host, CourseRepository repo, CourseCatalog catalog)
    {
        _host = host;
        _repo = repo;
        _catalog = catalog;
        BackColor = AppStyle.PageBg;
        Build();
        _host.Portal.Warmup();   // 발주서 작성의 재고 채우기용 파트너포탈 로그인을 뒤에서 미리 해 둠
        // 처음 날짜는 오늘 (2026-12-15 사용자 요청, 전에는 코스가 있는 다음 배송일)
        _date.Value = DateTime.Today;
        _date.ValueChanged += (_, _) => Reload();
        Reload();
    }

    private DateOnly Date => DateOnly.FromDateTime(_date.Value.Date);

    private void Build()
    {
        // 확인할 매장 안내 → [왼쪽 : 날짜 + 코스 목록 | 오른쪽 : 고른 발주서 + 인쇄·저장 + 발주서 모양] (UI 정리안 2026-12-11)
        var root = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 2, Margin = new Padding(0) };
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 330));

        root.Controls.Add(_notice, 0, 0);
        // 배치 중에 높이를 바꾸면 다시 배치되지 않아 처음 열 때 띠 아래가 비었다 → 배치가 끝난 뒤에 맞춘다 (2026-12-15)
        bool queued = false;
        _notice.Resize += (_, _) =>
        {
            if (!IsHandleCreated) { _fitNotice?.Invoke(); return; }
            if (queued) return;
            queued = true;
            BeginInvoke(() => { queued = false; _fitNotice?.Invoke(); });
        };
        root.SetColumnSpan(_notice, 2);

        // ---- 왼쪽 카드 ----
        var dateRow = new TableLayoutPanel { Dock = DockStyle.Top, Height = 76, ColumnCount = 2, RowCount = 1, Margin = new Padding(0) };
        dateRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        dateRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        dateRow.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        var dateLeft = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false, Anchor = AnchorStyles.Left, Margin = new Padding(0) };
        dateLeft.Controls.Add(new Label { Text = "배송 날짜 (기본은 오늘)", AutoSize = true, Font = AppStyle.Font(10f), ForeColor = AppStyle.TextSecondary, Margin = new Padding(0) });
        _dateText.Margin = new Padding(0);
        dateLeft.Controls.Add(_dateText);
        dateRow.Controls.Add(dateLeft, 0, 0);
        var nav = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.LeftToRight, WrapContents = false, Anchor = AnchorStyles.Right, Margin = new Padding(0) };
        var prev = AppStyle.SecondaryButton(((char)0xE76B).ToString()); prev.Width = 44; prev.Height = 38; prev.Font = AppStyle.IconFont(10f); prev.Margin = new Padding(0, 0, 8, 0);
        var next = AppStyle.SecondaryButton(((char)0xE76C).ToString()); next.Width = 44; next.Height = 38; next.Font = AppStyle.IconFont(10f); next.Margin = new Padding(8, 0, 0, 0);
        prev.Click += (_, _) => _date.Value = _date.Value.AddDays(-1);
        next.Click += (_, _) => _date.Value = _date.Value.AddDays(1);
        _date.Margin = new Padding(0);
        nav.Controls.Add(prev); nav.Controls.Add(_date); nav.Controls.Add(next);
        dateRow.Controls.Add(nav, 1, 0);

        var listRow = new TableLayoutPanel { Dock = DockStyle.Top, Height = 44, ColumnCount = 2, RowCount = 1, Margin = new Padding(0) };
        listRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        listRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        listRow.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        _listTitle.Dock = DockStyle.Fill;
        listRow.Controls.Add(_listTitle, 0, 0);
        _toggleAll.Anchor = AnchorStyles.Right; _toggleAll.Height = 36; _toggleAll.Margin = new Padding(0);
        _toggleAll.Click += (_, _) =>
        {
            bool all = _grid.Rows.Cast<DataGridViewRow>().All(r => r.Cells[ColCheck].Value is true);
            foreach (DataGridViewRow r in _grid.Rows) r.Cells[ColCheck].Value = !all;
            UpdatePicked();
        };
        listRow.Controls.Add(_toggleAll, 1, 0);

        AppStyle.StyleGrid(_grid);
        _grid.AllowUserToAddRows = false;
        _grid.AllowUserToDeleteRows = false;
        _grid.AllowUserToResizeRows = false;
        _grid.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
        _grid.MultiSelect = false;
        _grid.ShowCellToolTips = false;   // 표 기본 풍선 글이 안 사라지는 일이 많아 끔 (2026-12-16 사용자 요청)
        _grid.RowTemplate.Height = 48;
        // 칸 정렬 (2026-12-15) : 코스 이름은 제목·글 모두 왼쪽, 숫자 칸(매장 수·쪽 수)은 제목·글 모두 오른쪽으로 맞춤
        _grid.Columns.Add(new DataGridViewCheckBoxColumn { HeaderText = "출력", Width = 80, SortMode = DataGridViewColumnSortMode.NotSortable,
            HeaderCell = { Style = { Alignment = DataGridViewContentAlignment.MiddleCenter } } });
        _grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "코스", AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill, ReadOnly = true, SortMode = DataGridViewColumnSortMode.NotSortable,
            DefaultCellStyle = { Font = AppStyle.Font(11f, true) }, HeaderCell = { Style = { Alignment = DataGridViewContentAlignment.MiddleLeft } } });
        _grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "매장 수", Width = 140, ReadOnly = true, SortMode = DataGridViewColumnSortMode.NotSortable,
            DefaultCellStyle = { Alignment = DataGridViewContentAlignment.MiddleRight }, HeaderCell = { Style = { Alignment = DataGridViewContentAlignment.MiddleRight } } });
        _grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "쪽 수", Width = 140, ReadOnly = true, SortMode = DataGridViewColumnSortMode.NotSortable,
            DefaultCellStyle = { Alignment = DataGridViewContentAlignment.MiddleRight, Padding = new Padding(8, 0, 24, 0) },
            HeaderCell = { Style = { Alignment = DataGridViewContentAlignment.MiddleRight, Padding = new Padding(8, 0, 24, 0) } } });
        // 작성 여부 (2026-12-16 사용자 요청) : 작성함(출고 있는 매장 수) / 모두 0 / 작성 안 함
        _grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "작성", Width = 260, ReadOnly = true, SortMode = DataGridViewColumnSortMode.NotSortable,
            DefaultCellStyle = { Font = AppStyle.Font(10.5f, true), Padding = new Padding(16, 0, 8, 0) },
            HeaderCell = { Style = { Alignment = DataGridViewContentAlignment.MiddleLeft, Padding = new Padding(16, 0, 8, 0) } } });
        // '확인할 점' 칸은 뺌 (2026-12-15 사용자 결정) : 같은 내용을 위쪽 노란 띠에 코스 이름과 함께 보여 줌
        _grid.CurrentCellDirtyStateChanged += (_, _) =>
        {
            if (_grid.IsCurrentCellDirty && _grid.CurrentCell is DataGridViewCheckBoxCell) _grid.CommitEdit(DataGridViewDataErrorContexts.Commit);
        };
        _grid.CellValueChanged += (_, e) => { if (e.ColumnIndex == ColCheck) UpdatePicked(); };
        // 줄 아무 곳이나 누르면 체크가 바뀌게(작은 체크 칸만 누르지 않아도 됨)
        _grid.CellClick += (_, e) =>
        {
            if (e.RowIndex < 0 || e.ColumnIndex == ColCheck) return;
            var c = _grid.Rows[e.RowIndex].Cells[ColCheck];
            c.Value = c.Value is not true;
        };

        var card = new Card { Dock = DockStyle.Fill, Padding = new Padding(22, 14, 14, 10), Margin = new Padding(0, 0, 16, 0) };
        _grid.Dock = DockStyle.Fill;
        _itemsInfo.Dock = DockStyle.Bottom;
        _itemsInfo.TextAlign = ContentAlignment.MiddleLeft;
        _itemsInfo.AutoEllipsis = true;
        card.Controls.Add(_grid);
        card.Controls.Add(listRow);
        card.Controls.Add(new Panel { Dock = DockStyle.Top, Height = 1, BackColor = AppStyle.Divider });
        card.Controls.Add(dateRow);
        card.Controls.Add(_itemsInfo);
        root.Controls.Add(card, 0, 1);

        // ---- 오른쪽 : 고른 발주서 + 인쇄·저장 ----
        var side = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, Margin = new Padding(0) };
        var actions = new Card { Width = 330, Height = 356, Padding = new Padding(22, 18, 22, 14), Margin = new Padding(0, 0, 0, 16) };
        var flow = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, Margin = new Padding(0) };
        int inner = 330 - 44;
        flow.Controls.Add(new Label { Text = "고른 발주서", AutoSize = true, Font = AppStyle.Font(9.5f, true), ForeColor = AppStyle.TextSecondary, Margin = new Padding(0, 0, 0, 4) });
        _picked.Margin = new Padding(0, 0, 0, 14);
        flow.Controls.Add(_picked);
        var print = AppStyle.PineButton("발주서 작성하기  →");
        print.Width = inner; print.Height = 54; print.Font = AppStyle.Font(12.5f, true); print.Margin = new Padding(0, 0, 0, 6);
        print.Click += (_, _) => Ui.RunSafe(this, _host.Log, "발주서 작성 열기", OpenFill);
        var printHint = new Label { Text = "발주서 양식 화면에서 재고·반품·출고를 채운 뒤 인쇄해요", AutoSize = true, MaximumSize = new Size(inner, 0), Font = AppStyle.Font(10f), ForeColor = AppStyle.TextSecondary, Margin = new Padding(0, 0, 0, 12) };
        var excel = AppStyle.SecondaryButton("엑셀로 저장");
        excel.Width = inner; excel.Height = AppStyle.BtnNormal; excel.Margin = new Padding(0, 0, 0, 6);
        excel.Click += (_, _) => Ui.RunSafe(this, _host.Log, "발주서 엑셀 저장", SaveExcel);
        // 글자 링크 대신 진짜 버튼(Tab으로도 갈 수 있게, UI 점검 2026-12-15)
        var folder = AppStyle.SecondaryButton("저장 폴더 열기");
        folder.Width = inner; folder.Height = AppStyle.BtnNormal; folder.Margin = new Padding(0);
        folder.Click += (_, _) => Ui.RunSafe(this, _host.Log, "발주서 폴더 열기", OpenFolder);
        flow.Controls.Add(print);
        flow.Controls.Add(printHint);
        flow.Controls.Add(excel);
        flow.Controls.Add(folder);
        _result.Margin = new Padding(0, 4, 0, 0);
        flow.Controls.Add(_result);
        actions.Controls.Add(flow);
        side.Controls.Add(actions);
        side.Controls.Add(BuildSheetShape());
        root.Controls.Add(side, 1, 1);

        Controls.Add(root);
    }

    private readonly Label _picked = new() { AutoSize = true, Font = AppStyle.Font(16f, true), ForeColor = AppStyle.TextPrimary };
    private readonly AntdUI.Button _toggleAll = AppStyle.SecondaryButton("모두 고르기");
    /// <summary>위쪽 노란 안내 높이를 글 줄 수에 맞추는 일(안내가 없으면 null).</summary>
    private Action? _fitNotice;

    /// <summary>체크한 코스 수와 쪽 수를 오른쪽에 보여 준다.</summary>
    private void UpdatePicked()
    {
        int n = 0, pages = 0;
        foreach (DataGridViewRow r in _grid.Rows)
        {
            if (r.Cells[ColCheck].Value is not true) continue;
            n++;
            pages += (_dayCourses[r.Index].StoreIds.Count + OrderSheetLayout.StoresPerPage - 1) / OrderSheetLayout.StoresPerPage;
        }
        _picked.Text = $"코스 {n}개 · {pages}쪽";
        bool all = _grid.Rows.Count > 0 && n == _grid.Rows.Count;
        _toggleAll.Text = all ? "모두 풀기" : "모두 고르기";
        AppStyle.FitWidth(_toggleAll, 40, 100);
        _toggleAll.Visible = _grid.Rows.Count > 0;
    }

    /// <summary>A4 발주서 모양(매장 6개 × 블록 3개) 그림.</summary>
    private static Control BuildSheetShape()
    {
        var card = new Card { Width = 330, Height = 330, Padding = new Padding(22, 14, 22, 12), Margin = new Padding(0) };
        var cap = new Label { Text = $"발주서 모양 (A4 1쪽 · 최대 {OrderSheetLayout.StoresPerPage}매장)", Dock = DockStyle.Top, Height = 26, Font = AppStyle.Font(9.5f, true), ForeColor = AppStyle.TextSecondary };
        var hint = new Label { Text = "작성 화면에서 채운 재고·반품·출고가 찍혀요", Dock = DockStyle.Bottom, Height = 24, TextAlign = ContentAlignment.MiddleCenter, Font = AppStyle.Font(9.5f), ForeColor = AppStyle.TextSecondary };
        var pic = new Panel { Dock = DockStyle.Fill, BackColor = AppStyle.CardBg };
        pic.Paint += (_, e) =>
        {
            var g = e.Graphics;
            int h = pic.Height - 8, w = (int)(h * 210f / 297f);
            var page = new Rectangle((pic.Width - w) / 2, 4, w, h);
            using var edge = new Pen(AppStyle.InputBorder);
            using var cell = new Pen(Color.FromArgb(0xC9, 0xCE, 0xD6));
            g.FillRectangle(Brushes.White, page);
            g.DrawRectangle(edge, page);
            using (var b = new SolidBrush(AppStyle.TextPrimary)) g.FillRectangle(b, page.X + 10, page.Y + 10, (int)(w * 0.55), 7);
            var area = new Rectangle(page.X + 10, page.Y + 24, w - 20, h - 34);
            float cw = (area.Width - 6) / 3f, ch = (area.Height - 15) / 6f;
            for (int c = 0; c < 3; c++)
                for (int r = 0; r < 6; r++)
                    g.DrawRectangle(cell, area.X + c * (cw + 3), area.Y + r * (ch + 3), cw, ch);
        };
        card.Controls.Add(pic);
        card.Controls.Add(hint);
        card.Controls.Add(cap);
        return card;
    }

    /// <summary>날짜·코스·품목을 다시 읽는다 (다른 탭에서 고친 뒤 돌아왔을 때도 부른다).</summary>
    public void Reload()
    {
        var d = Date;
        _dateText.Text = $"{d.Month}월 {d.Day}일 {DayText.Short(d.DayOfWeek)}요일";
        var all = _repo.GetAllCourses();
        // 긴급 발주로 이 날짜에만 더한 매장을 코스 매장 뒤에 붙인다 (2026-12-16)
        var extras = new OrderEntryRepository(_host.Db).GetExtraStores(d);
        var plain = all.Where(c => c.Day == d.DayOfWeek && c.StoreIds.Count > 0).ToList();
        _dayCourses = OrderExtra.Apply(plain, extras);
        _items = _repo.GetItems();
        int used = _items.Count(i => i.InUse);

        var notices = CourseChecker.Check(_catalog, all);
        var problemByCourse = notices.Where(n => n.Kind != CourseNoticeKind.코스없음)
            .SelectMany(n => n.Courses.Select(c => (c.DriverId, c.Day)))
            .GroupBy(x => x).ToDictionary(g => g.Key, g => g.Count());

        _grid.Rows.Clear();
        var entries = new OrderEntryRepository(_host.Db);
        var usedNames = _items.Where(i => i.InUse).Select(i => i.Name).ToList();
        for (int i = 0; i < _dayCourses.Count; i++)
        {
            var c = _dayCourses[i];
            int pages = (c.StoreIds.Count + OrderSheetLayout.StoresPerPage - 1) / OrderSheetLayout.StoresPerPage;
            int added = c.StoreIds.Count - plain[i].StoreIds.Count;
            var pr = OrderFillProgress.Of(entries.Get(d, c.DriverId), c.StoreIds, usedNames);
            var (text, color) = pr.State switch
            {
                OrderFillState.Written => ($"✓ 작성함 · 출고 {pr.OutStores}/{pr.Stores}곳", AppStyle.OkGreenText),
                OrderFillState.AllZero => ("⚠ 모두 0 (출고 없음)", AppStyle.Attn),
                _ => ("✕ 작성 안 함", AppStyle.CheckRedText),
            };
            int r = _grid.Rows.Add(true, $"{c.Driver} {DayText.Short(c.Day)}요일 코스", added > 0 ? $"{c.StoreIds.Count}곳 (긴급 +{added})" : $"{c.StoreIds.Count}곳", $"{pages}쪽", text);
            _grid.Rows[r].Cells[4].Style.ForeColor = color;
            _grid.Rows[r].Cells[4].Style.SelectionForeColor = color;
        }
        _listTitle.Text = _dayCourses.Count == 0
            ? $"{DayText.Short(d.DayOfWeek)}요일 코스가 없어요 (코스 탭에서 만들 수 있어요)"
            : $"{DayText.Short(d.DayOfWeek)}요일 코스 {_dayCourses.Count}개";
        _itemsInfo.Text = used == 0
            ? "발주서 품목이 없어요. [발주서 품목] 탭에서 먼저 만들어 주세요."
            : $"품목 {used}개가 찍혀요 : {string.Join(", ", _items.Where(i => i.InUse).Select(i => i.Name))}";
        _itemsInfo.ForeColor = used == 0 ? AppStyle.CheckRedText : AppStyle.TextSecondary;

        // 코스에 없는 매장 등은 위쪽에 알려 둔다(인쇄는 막지 않음)
        _notice.Controls.Clear();
        _fitNotice = null;
        if (notices.Count == 0) { _notice.Height = 0; }
        else
        {
            var bar = new Card { Dock = DockStyle.Fill, FillColor = AppStyle.AttnBg, EdgeColor = AppStyle.AttnBorder, Padding = new Padding(18, 6, 10, 6), Margin = new Padding(0) };
            // 이 날짜 코스 중 확인할 매장이 있는 코스 이름도 함께 (예전 표의 '확인할 점' 칸 대신)
            var dayProblems = _dayCourses
                .Where(c => problemByCourse.ContainsKey((c.DriverId, c.Day)))
                .Select(c => $"{c.Driver} {DayText.Short(c.Day)}요일 코스 {problemByCourse[(c.DriverId, c.Day)]}곳").ToList();
            var text = "코스를 확인할 매장이 있어요 :  " + CourseChecker.Summary(notices) +
                       (dayProblems.Count > 0 ? "  (이 날짜 : " + string.Join(", ", dayProblems) + ")" : "") +
                       "  →  [코스 (기사 × 요일)] 탭에서 확인할 수 있어요";
            var label = new Label { Text = text, Dock = DockStyle.Fill, Font = AppStyle.Font(10f, true), ForeColor = AppStyle.Attn, TextAlign = ContentAlignment.MiddleLeft };
            bar.Controls.Add(label);
            _notice.Padding = new Padding(0, 0, 0, 12);
            _notice.Controls.Add(bar);
            // 글이 길면 줄을 바꾸고 그만큼 띠를 높인다 (예전에는 한 줄 고정이라 뒤가 잘렸음, UI 점검 2026-12-15)
            _fitNotice = () =>
            {
                int w = Math.Max(200, _notice.Width - bar.Padding.Horizontal - 8);
                int textH = TextRenderer.MeasureText(text, label.Font, new Size(w, 0), TextFormatFlags.WordBreak).Height;
                int h = Math.Max(62, textH + bar.Padding.Vertical + 16 + _notice.Padding.Vertical);
                if (_notice.Height != h) { _notice.Height = h; _notice.Parent?.PerformLayout(); }
            };
            _fitNotice();
        }
        _result.Text = "";
        UpdatePicked();
    }

    /// <summary>체크한 코스. 고른 코스가 없거나 품목이 없으면 안내하고 null.</summary>
    private List<CourseEntry>? PickedCourses()
    {
        var picked = _grid.Rows.Cast<DataGridViewRow>()
            .Where(r => r.Cells[ColCheck].Value is true)
            .Select(r => _dayCourses[r.Index]).ToList();
        if (picked.Count == 0)
        {
            Ui.Info(this, _dayCourses.Count == 0 ? "이 날짜 요일에는 코스가 없어요. 날짜를 확인해 주세요." : "발주서를 만들 코스에 체크해 주세요.");
            return null;
        }
        if (!_items.Any(i => i.InUse))
        {
            Ui.Warn(this, "발주서 품목이 없어요.\n[발주서 품목] 탭에서 품목을 먼저 만들어 주세요.");
            return null;
        }
        return picked;
    }

    /// <summary>체크한 코스의 발주서 (발주서 작성 화면에서 채워 둔 값 포함).</summary>
    private List<OrderSheet>? SelectedSheets()
    {
        var picked = PickedCourses();
        if (picked is null) return null;
        var entries = new OrderEntryRepository(_host.Db);
        return picked.Select(c => _catalog.BuildSheet(c, Date, _items, entries.Get(Date, c.DriverId))).ToList();
    }

    /// <summary>[발주서 작성하기]를 눌렀을 때 : 날짜와 고른 코스.</summary>
    public event Action<DateOnly, IReadOnlyList<CourseEntry>>? FillRequested;

    private void OpenFill()
    {
        var picked = PickedCourses();
        if (picked is null) return;
        _host.Log.Info($"발주서 작성 열기: {Date:yyyy-MM-dd} 코스 {picked.Count}개 ({string.Join(", ", picked.Select(c => c.Driver))})");
        FillRequested?.Invoke(Date, picked);
    }

    private void SaveExcel()
    {
        var sheets = SelectedSheets();
        if (sheets is null) return;
        var paths = sheets.Select(s => (Sheet: s, Path: OrderSheetExcelWriter.PathFor(_host.DataRootDir, s))).ToList();
        var locked = paths.FirstOrDefault(p => FileGuard.IsLocked(p.Path));
        if (locked.Path is not null)
        {
            Ui.Warn(this, FileGuard.OpenFileMessage(locked.Path));
            return;
        }
        foreach (var (sheet, path) in paths)
        {
            OrderSheetExcelWriter.Save(sheet, path);
            _host.Log.Info($"발주서 엑셀 저장: {path} (매장 {sheet.Stores.Count}곳, 품목 {sheet.Items.Count}개)");
        }
        _result.Text = $"✓ 엑셀 {paths.Count}개 저장 ({DateTime.Now:HH:mm})";
        if (Ui.Confirm(this, $"발주서 엑셀 {paths.Count}개를 저장했어요.\n\n저장한 폴더를 열까요?"))
            Ui.OpenFolder(Path.GetDirectoryName(paths[0].Path)!);
    }

    private void OpenFolder()
    {
        var dir = Path.Combine(_host.DataRootDir, "발주서", Date.ToString("yyyy-MM-dd"));
        if (!Directory.Exists(dir))
        {
            var root = Path.Combine(_host.DataRootDir, "발주서");
            if (!Directory.Exists(root)) { Ui.Info(this, "아직 저장한 발주서 엑셀이 없어요."); return; }
            dir = root;
        }
        Ui.OpenFolder(dir);
    }
}
