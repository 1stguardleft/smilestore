using SmileStore.App.Printing;
using SmileStore.Core.Course;
using SmileStore.Core.Excel;
using SmileStore.Core.IO;
using SmileStore.Core.Storage;

namespace SmileStore.App.Views;

/// <summary>
/// 발주서 출력 (requirement 8.5) : 배송 날짜 → 그 요일 코스 목록 → [바로 인쇄](미리보기) / [엑셀 파일로 저장](코스마다 1개).
/// </summary>
internal sealed class OrderPrintPanel : UserControl
{
    private readonly AppHost _host;
    private readonly CourseRepository _repo;
    private readonly CourseCatalog _catalog;

    private readonly DateTimePicker _date = new() { Format = DateTimePickerFormat.Custom, CustomFormat = "yyyy-MM-dd", Width = 150, Font = AppStyle.Font(12f) };
    private readonly Label _dateText = new() { AutoSize = true, Font = AppStyle.Font(20f, true), ForeColor = AppStyle.TextPrimary, Anchor = AnchorStyles.Left, Margin = new Padding(16, 0, 0, 0) };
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
        var courses = _repo.GetAllCourses();
        _date.Value = CourseChecker.NextDeliveryDate(DateOnly.FromDateTime(DateTime.Today), courses).ToDateTime(TimeOnly.MinValue);
        _date.ValueChanged += (_, _) => Reload();
        Reload();
    }

    private DateOnly Date => DateOnly.FromDateTime(_date.Value.Date);

    private void Build()
    {
        var root = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 3, Margin = new Padding(0), Padding = new Padding(0, 8, 0, 0) };
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 64));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 820));
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 280));

        // 배송 날짜
        var dateRow = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.LeftToRight, WrapContents = false, Margin = new Padding(0) };
        var cap = new Label { Text = "배송 날짜", AutoSize = true, Font = AppStyle.Font(11f, true), ForeColor = AppStyle.TextSecondary, Margin = new Padding(0, 18, 12, 0) };
        _date.Margin = new Padding(0, 13, 0, 0);
        _dateText.Margin = new Padding(16, 10, 0, 0);
        dateRow.Controls.Add(cap);
        dateRow.Controls.Add(_date);
        dateRow.Controls.Add(_dateText);
        root.Controls.Add(dateRow, 0, 0);
        root.SetColumnSpan(dateRow, 2);

        root.Controls.Add(_notice, 0, 1);
        root.SetColumnSpan(_notice, 2);

        // 코스 목록
        AppStyle.StyleGrid(_grid);
        _grid.AllowUserToAddRows = false;
        _grid.AllowUserToDeleteRows = false;
        _grid.AllowUserToResizeRows = false;
        _grid.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
        _grid.MultiSelect = false;
        _grid.Columns.Add(new DataGridViewCheckBoxColumn { HeaderText = "출력", Width = 70, SortMode = DataGridViewColumnSortMode.NotSortable });
        _grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "코스", Width = 260, ReadOnly = true, SortMode = DataGridViewColumnSortMode.NotSortable });
        _grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "매장 수", Width = 100, ReadOnly = true, SortMode = DataGridViewColumnSortMode.NotSortable, DefaultCellStyle = { Alignment = DataGridViewContentAlignment.MiddleCenter } });
        _grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "쪽 수", Width = 80, ReadOnly = true, SortMode = DataGridViewColumnSortMode.NotSortable, DefaultCellStyle = { Alignment = DataGridViewContentAlignment.MiddleCenter } });
        _grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "확인할 점", ReadOnly = true, AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill, SortMode = DataGridViewColumnSortMode.NotSortable });
        _grid.CurrentCellDirtyStateChanged += (_, _) =>
        {
            if (_grid.IsCurrentCellDirty && _grid.CurrentCell is DataGridViewCheckBoxCell) _grid.CommitEdit(DataGridViewDataErrorContexts.Commit);
        };
        var card = new Card { Dock = DockStyle.Fill, Padding = new Padding(16, 10, 8, 8), Margin = new Padding(0, 8, 0, 0) };
        _grid.Dock = DockStyle.Fill;
        card.Controls.Add(_grid);
        card.Controls.Add(_itemsInfo);
        card.Controls.Add(_listTitle);
        root.Controls.Add(card, 0, 2);

        // 버튼
        var buttons = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, Padding = new Padding(20, 52, 0, 0), Margin = new Padding(0) };
        var print = AppStyle.PineButton("🖨  바로 인쇄 (미리보기)");
        print.Width = 250; print.Height = 54; print.Margin = new Padding(0, 0, 0, 12);
        print.Click += (_, _) => Ui.RunSafe(this, _host.Log, "발주서 인쇄", Print);
        var excel = AppStyle.SecondaryButton("엑셀 파일로 저장");
        excel.Width = 250; excel.Height = 44; excel.Margin = new Padding(0, 0, 0, 8);
        excel.Click += (_, _) => Ui.RunSafe(this, _host.Log, "발주서 엑셀 저장", SaveExcel);
        var folder = AppStyle.SecondaryButton("저장 폴더 열기");
        folder.Width = 250; folder.Height = 44; folder.Margin = new Padding(0, 0, 0, 8);
        folder.Click += (_, _) => Ui.RunSafe(this, _host.Log, "발주서 폴더 열기", OpenFolder);
        buttons.Controls.Add(print);
        buttons.Controls.Add(excel);
        buttons.Controls.Add(folder);
        buttons.Controls.Add(_result);
        root.Controls.Add(buttons, 1, 2);

        Controls.Add(root);
    }

    /// <summary>날짜·코스·품목을 다시 읽는다 (다른 탭에서 고친 뒤 돌아왔을 때도 부른다).</summary>
    public void Reload()
    {
        var d = Date;
        _dateText.Text = $"{d.Month}월 {d.Day}일 {DayText.Short(d.DayOfWeek)}요일";
        var all = _repo.GetAllCourses();
        _dayCourses = all.Where(c => c.Day == d.DayOfWeek && c.StoreIds.Count > 0).ToList();
        _items = _repo.GetItems();
        int used = _items.Count(i => i.InUse);

        var notices = CourseChecker.Check(_catalog, all);
        var problemByCourse = notices.Where(n => n.Kind != CourseNoticeKind.코스없음)
            .SelectMany(n => n.Courses.Select(c => (c.Driver, c.Day)))
            .GroupBy(x => x).ToDictionary(g => g.Key, g => g.Count());

        _grid.Rows.Clear();
        foreach (var c in _dayCourses)
        {
            int pages = (c.StoreIds.Count + OrderSheetLayout.StoresPerPage - 1) / OrderSheetLayout.StoresPerPage;
            var problem = problemByCourse.TryGetValue((c.Driver, c.Day), out var n) ? $"확인할 매장 {n}곳 (코스 탭에서 확인)" : "";
            int r = _grid.Rows.Add(true, $"{c.Driver} {DayText.Short(c.Day)}요일 코스", $"{c.StoreIds.Count}곳", pages, problem);
            if (problem.Length > 0) _grid.Rows[r].Cells[4].Style.ForeColor = AppStyle.CheckRedText;
        }
        _listTitle.Text = _dayCourses.Count == 0
            ? $"{DayText.Short(d.DayOfWeek)}요일 코스가 없어요 (코스 탭에서 만들 수 있어요)"
            : $"{DayText.Short(d.DayOfWeek)}요일 코스 {_dayCourses.Count}개";
        _itemsInfo.Text = used == 0
            ? "발주서 품목이 없어요. [발주서 품목] 탭에서 먼저 만들어 주세요."
            : $"품목 {used}개가 찍혀요 : {string.Join(", ", _items.Where(i => i.InUse).Select(i => i.Name))}";
        _itemsInfo.ForeColor = used == 0 ? AppStyle.CheckRedText : AppStyle.TextSecondary;

        // 코스에 없는 세븐 매장 등은 위쪽에 알려 둔다(인쇄는 막지 않음)
        _notice.Controls.Clear();
        if (notices.Count == 0) { _notice.Height = 0; }
        else
        {
            var bar = new Card { Dock = DockStyle.Fill, FillColor = AppStyle.AttnBg, EdgeColor = AppStyle.AttnBorder, Padding = new Padding(18, 6, 10, 6), Margin = new Padding(0) };
            bar.Controls.Add(new Label
            {
                Text = "코스를 확인할 매장이 있어요 :  " + CourseChecker.Summary(notices) + "  →  [코스] 탭에서 확인할 수 있어요",
                Dock = DockStyle.Fill, Font = AppStyle.Font(10f, true), ForeColor = AppStyle.Attn, TextAlign = ContentAlignment.MiddleLeft,
            });
            _notice.Height = 52;
            _notice.Padding = new Padding(0, 2, 0, 2);
            _notice.Controls.Add(bar);
        }
        _result.Text = "";
    }

    /// <summary>체크한 코스의 발주서. 고른 코스가 없거나 품목이 없으면 안내하고 null.</summary>
    private List<OrderSheet>? SelectedSheets()
    {
        var picked = _grid.Rows.Cast<DataGridViewRow>()
            .Where(r => r.Cells[ColCheck].Value is true)
            .Select(r => _dayCourses[r.Index]).ToList();
        if (picked.Count == 0)
        {
            Ui.Info(this, _dayCourses.Count == 0 ? "이 날짜 요일에는 코스가 없어요. 날짜를 확인해 주세요." : "출력할 코스에 체크해 주세요.");
            return null;
        }
        if (!_items.Any(i => i.InUse))
        {
            Ui.Warn(this, "발주서 품목이 없어요.\n[발주서 품목] 탭에서 품목을 먼저 만들어 주세요.");
            return null;
        }
        return picked.Select(c => _catalog.BuildSheet(c, Date, _items)).ToList();
    }

    private void Print()
    {
        var sheets = SelectedSheets();
        if (sheets is null) return;
        _host.Log.Info($"발주서 인쇄 미리보기: {Date:yyyy-MM-dd} 코스 {sheets.Count}개 ({string.Join(", ", sheets.Select(s => s.Driver))})");
        try
        {
            OrderSheetPrinter.ShowPreview(FindForm(), sheets);
        }
        catch (InvalidOperationException ex)
        {
            _host.Log.Warn($"발주서 인쇄 안 됨: {ex.Message}");
            Ui.Warn(this, ex.Message);
        }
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
