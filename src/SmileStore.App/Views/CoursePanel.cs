using SmileStore.App.Controls;
using SmileStore.App.Forms;
using SmileStore.Core.Course;
using SmileStore.Core.Storage;

namespace SmileStore.App.Views;

/// <summary>
/// 코스 관리 (requirement 8.3) : 기사·요일을 고르면 그 코스의 매장 순서(위 → 아래 = 배송 순서)를 보여 주고
/// 위/아래 이동·순서 거꾸로·빼기·다른 코스로 옮기기·매장 넣기를 한다. 고칠 때마다 바로 저장.
/// </summary>
internal sealed class CoursePanel : UserControl
{
    private readonly AppHost _host;
    private readonly CourseRepository _repo;
    private readonly CourseCatalog _catalog;

    private List<CourseEntry> _courses = [];
    private PanDriver? _driver;   // 고른 기사 (판매박사 직원번호 기준, 2026-12-13)
    private DayOfWeek _day = DayOfWeek.Monday;
    private List<long> _current = [];

    private readonly FlowLayoutPanel _driverBar = NewBar();
    private readonly FlowLayoutPanel _dayBar = NewBar();
    private readonly Dictionary<DayOfWeek, AntdUI.Button> _dayButtons = new();
    private readonly Panel _notice = new() { Dock = DockStyle.Fill, Margin = new Padding(0) };
    private readonly Label _courseTitle = new() { Dock = DockStyle.Top, Height = 34, Font = AppStyle.Section(), ForeColor = AppStyle.TextPrimary, TextAlign = ContentAlignment.MiddleLeft };
    private readonly Label _courseHint = new() { Dock = DockStyle.Top, Height = 24, Font = AppStyle.Small(), ForeColor = AppStyle.TextSecondary, TextAlign = ContentAlignment.TopLeft,
                                                 Text = "위에서 아래가 배송 순서예요. 발주서 이름 칸을 두 번 누르면 고칠 수 있어요." };
    private readonly DataGridView _grid = new();
    private readonly DataGridView _pool = new();
    private readonly AntdUI.Input _search = AntdKit.Input("매장 이름·점포코드로 찾기");
    private readonly AntdUI.Checkbox _allDrivers = AntdKit.Check("다른 기사 매장도 보기", 9.5f);
    private readonly AntdUI.Button _remake = AppStyle.SecondaryButton("전표로 코스 다시 만들기");
    private readonly Label _saved = new() { AutoSize = true, Font = AppStyle.Small(), ForeColor = AppStyle.OkGreenText, Margin = new Padding(0, 10, 0, 0) };

    private const int ColName = 1;

    public CoursePanel(AppHost host, CourseRepository repo, CourseCatalog catalog)
    {
        _host = host;
        _repo = repo;
        _catalog = catalog;
        BackColor = AppStyle.PageBg;
        Build();
        ReloadCourses();
        _driver = _catalog.Drivers(_courses).FirstOrDefault();
        BuildDriverButtons();
        ShowCourse();
    }

    private static FlowLayoutPanel NewBar() => new()
    {
        Dock = DockStyle.Fill, FlowDirection = FlowDirection.LeftToRight, WrapContents = false,
        Margin = new Padding(0), Padding = new Padding(0, 2, 0, 0),
    };

    // ---------------- 화면 구성 ----------------

    private void Build()
    {
        // 기사·요일 고르기 카드 → 안내 → [코스 매장 | 넣을 매장] (UI 정리안 2026-12-11)
        var root = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3, BackColor = AppStyle.PageBg };
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 120));  // 기사 · 요일
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));       // 안내(코스가 없을 때 / 확인할 매장)
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));   // 코스 / 넣을 매장

        var pick = new Card { Dock = DockStyle.Fill, Padding = new Padding(20, 12, 20, 12), Margin = new Padding(0, 0, 0, 12) };
        var pickRows = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2, Margin = new Padding(0) };
        pickRows.RowStyles.Add(new RowStyle(SizeType.Percent, 50));
        pickRows.RowStyles.Add(new RowStyle(SizeType.Percent, 50));
        pickRows.Controls.Add(Labeled("기사", _driverBar), 0, 0);
        pickRows.Controls.Add(Labeled("요일", _dayBar), 0, 1);
        pick.Controls.Add(pickRows);

        root.Controls.Add(pick, 0, 0);
        root.Controls.Add(_notice, 0, 1);
        root.Controls.Add(BuildMain(), 0, 2);
        foreach (Control c in root.Controls) if (c != pick) c.Margin = new Padding(0);
        Controls.Add(root);

        foreach (var d in DayText.Week)
        {
            var b = AppStyle.SecondaryButton(DayText.Short(d));
            b.Width = 52; b.Height = 38; b.Margin = new Padding(0, 0, 6, 0);
            var day = d;
            b.Click += (_, _) => { _day = day; ShowCourse(); };
            _dayButtons[d] = b;
            _dayBar.Controls.Add(b);
        }
    }

    private static Control Labeled(string caption, Control bar)
    {
        var t = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, Margin = new Padding(0) };
        t.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        t.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 56));
        t.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        t.Controls.Add(new Label { Text = caption, Font = AppStyle.Font(10.5f, true), ForeColor = AppStyle.TextSecondary, Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft }, 0, 0);
        t.Controls.Add(bar, 1, 0);
        return t;
    }

    private const int PoolColAdd = 3;

    private Control BuildMain()
    {
        var t = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, Margin = new Padding(0), Padding = new Padding(0, 4, 0, 0) };
        t.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        t.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 62));
        t.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 38));

        // 왼쪽 : 코스 매장 (제목·저장 표시 → 안내 → 고른 매장 도구줄 → 표)
        SetupGrid(_grid);
        _grid.Columns.Add(Col("순서", 70, readOnly: true, center: true));
        _grid.Columns.Add(Col("발주서 이름", 180, readOnly: false));
        _grid.Columns.Add(Col("판매박사 상호", 220, readOnly: true, fill: true));
        _grid.Columns.Add(Col("연락처", 190, readOnly: true));
        // '확인할 점' 칸은 뺌 (2026-12-15 사용자 결정) : 문제 있는 매장은 이름을 빨갛게, 이유는 마우스를 올리면 풍선 글로
        _grid.ShowCellToolTips = true;
        _grid.CellEndEdit += OnNameEdited;

        var titleRow = new TableLayoutPanel { Dock = DockStyle.Top, Height = 34, ColumnCount = 2, RowCount = 1, Margin = new Padding(0) };
        titleRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        titleRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        titleRow.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        _courseTitle.Dock = DockStyle.Fill;
        titleRow.Controls.Add(_courseTitle, 0, 0);
        _saved.Anchor = AnchorStyles.Right; _saved.Margin = new Padding(8, 0, 0, 0); _saved.Font = AppStyle.Font(9.5f, true);
        titleRow.Controls.Add(_saved, 1, 0);

        var toolbar = new FlowLayoutPanel
        {
            Dock = DockStyle.Top, Height = 52, FlowDirection = FlowDirection.LeftToRight, WrapContents = false,
            Padding = new Padding(10, 8, 0, 0), Margin = new Padding(0), BackColor = Color.FromArgb(0xF7, 0xF8, 0xF9),
        };
        toolbar.Controls.Add(new Label { Text = "고른 매장 :", AutoSize = true, Font = AppStyle.Font(9.5f), ForeColor = AppStyle.TextSecondary, Margin = new Padding(0, 9, 6, 0) });
        AntdUI.Button Tool(string text, Action act, bool danger = false)
        {
            var b = AppStyle.SecondaryButton(text);
            b.Height = 36; AppStyle.FitWidth(b, 40, 64); b.Margin = new Padding(0, 0, 6, 0);
            if (danger) b.ForeColor = AppStyle.CheckRedText;
            b.Click += (_, _) => Ui.RunSafe(this, _host.Log, $"코스 {text.Trim()}", act);
            toolbar.Controls.Add(b);
            return b;
        }
        Tool("▲ 위로", () => MoveSelected(-1));
        Tool("▼ 아래로", () => MoveSelected(+1));
        Tool("⇅ 순서 거꾸로", ReverseOrder);
        Tool("다른 코스로 옮기기", MoveToOtherCourse);
        Tool("코스에서 빼기", RemoveSelected, danger: true);

        var left = new Card { Dock = DockStyle.Fill, Padding = new Padding(16, 10, 8, 8), Margin = new Padding(0, 0, 14, 0) };
        _grid.Dock = DockStyle.Fill;
        left.Controls.Add(_grid);
        left.Controls.Add(new Panel { Dock = DockStyle.Top, Height = 6 });
        left.Controls.Add(toolbar);
        left.Controls.Add(_courseHint);
        left.Controls.Add(titleRow);

        // 오른쪽 : 넣을 매장 (줄마다 [＋ 넣기], 여러 곳은 골라서 아래 버튼)
        SetupGrid(_pool);
        _pool.MultiSelect = true;
        _pool.Columns.Add(Col("매장", 200, readOnly: true, fill: true));
        _pool.Columns.Add(Col("담당 기사", 96, readOnly: true));
        _pool.Columns.Add(Col("들어간 코스", 110, readOnly: true));
        _pool.Columns.Add(new DataGridViewButtonColumn
        {
            HeaderText = "", Text = "＋ 넣기", UseColumnTextForButtonValue = true, Width = 84,
            FlatStyle = FlatStyle.Flat, SortMode = DataGridViewColumnSortMode.NotSortable,
            DefaultCellStyle = { ForeColor = AppStyle.Pine, Font = AppStyle.Font(9.5f, true) },
        });
        _pool.CellContentClick += (_, e) =>
        {
            if (e.RowIndex < 0 || e.ColumnIndex != PoolColAdd) return;
            _pool.ClearSelection();
            _pool.Rows[e.RowIndex].Selected = true;
            Ui.RunSafe(this, _host.Log, "코스에 넣기", AddSelected);
        };
        _pool.CellDoubleClick += (_, e) => { if (e.RowIndex >= 0 && e.ColumnIndex != PoolColAdd) Ui.RunSafe(this, _host.Log, "코스에 넣기", AddSelected); };
        var poolTitle = new Label { Text = "코스에 넣을 매장", Dock = DockStyle.Top, Height = 34, Font = AppStyle.Section(), ForeColor = AppStyle.TextPrimary, TextAlign = ContentAlignment.MiddleLeft };
        var poolHint = new Label { Text = "세븐·개인편의점 매장 중 이 코스에 없는 곳이에요. 코스가 하나도 없는 매장이 위에 나와요.", Dock = DockStyle.Top, Height = 24, Font = AppStyle.Small(), ForeColor = AppStyle.TextSecondary, AutoEllipsis = true };
        var searchBox = _search; searchBox.Dock = DockStyle.Top; searchBox.Margin = new Padding(0);
        _allDrivers.Dock = DockStyle.Top; _allDrivers.Height = 34; _allDrivers.Padding = new Padding(2, 6, 0, 0);
        _search.TextChanged += (_, _) => FillPool();
        _allDrivers.CheckedChanged += (_, _) => FillPool();

        // 1줄 : [고른 매장 코스에 넣기](주 버튼, 너비 전체) / 2줄 : 오른쪽 끝에 작게 [전표로 코스 다시 만들기](모든 코스를 바꾸므로 빨간 글씨, 떨어뜨려 둠, UI 점검 2026-12-15)
        var poolButtons = new TableLayoutPanel { Dock = DockStyle.Bottom, Height = 108, ColumnCount = 1, RowCount = 2, Margin = new Padding(0), Padding = new Padding(0, 10, 8, 0) };
        poolButtons.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        poolButtons.RowStyles.Add(new RowStyle(SizeType.Absolute, 50));
        poolButtons.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        var addPicked = AppStyle.PineButton("고른 매장 코스에 넣기");
        addPicked.Dock = DockStyle.Fill; addPicked.Height = AppStyle.BtnBig; addPicked.Font = AppStyle.Font(11f, true); addPicked.Margin = new Padding(0);
        addPicked.Click += (_, _) => Ui.RunSafe(this, _host.Log, "코스 코스에 넣기", AddSelected);
        _remake.Height = AppStyle.BtnNormal; _remake.Font = AppStyle.Font(10f); AppStyle.FitWidth(_remake, 40);
        _remake.ForeColor = AppStyle.Problem; _remake.ForeHover = AppStyle.Problem; _remake.DefaultBorderColor = AppStyle.CheckRedBorder;
        _remake.Anchor = AnchorStyles.Right | AnchorStyles.Bottom; _remake.Margin = new Padding(0, 8, 0, 0);
        _remake.Click += (_, _) => Ui.RunSafe(this, _host.Log, "코스 다시 만들기", () => MakeFromSlips(confirmReplace: true));
        poolButtons.Controls.Add(addPicked, 0, 0);
        poolButtons.Controls.Add(_remake, 0, 1);

        var right = new Card { Dock = DockStyle.Fill, Padding = new Padding(16, 10, 8, 8), Margin = new Padding(0) };
        _pool.Dock = DockStyle.Fill;
        right.Controls.Add(_pool);
        right.Controls.Add(new Panel { Dock = DockStyle.Top, Height = 4 });
        right.Controls.Add(_allDrivers);
        right.Controls.Add(searchBox);
        right.Controls.Add(poolHint);
        right.Controls.Add(poolTitle);
        right.Controls.Add(poolButtons);

        t.Controls.Add(left, 0, 0);
        t.Controls.Add(right, 1, 0);
        return t;
    }

    private static void SetupGrid(DataGridView g)
    {
        AppStyle.StyleGrid(g);
        g.AllowUserToAddRows = false;
        g.AllowUserToDeleteRows = false;
        g.AllowUserToResizeRows = false;
        g.AllowUserToOrderColumns = false;
        g.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
        g.MultiSelect = false;
        g.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.None;
        g.EditMode = DataGridViewEditMode.EditOnF2;
        g.CellDoubleClick += (_, e) =>
        {
            if (e.RowIndex >= 0 && e.ColumnIndex >= 0 && !g.Columns[e.ColumnIndex].ReadOnly) g.BeginEdit(true);
        };
    }

    private static DataGridViewTextBoxColumn Col(string header, int width, bool readOnly, bool fill = false, bool center = false)
    {
        var c = new DataGridViewTextBoxColumn
        {
            HeaderText = header, Width = width, ReadOnly = readOnly, SortMode = DataGridViewColumnSortMode.NotSortable,
            AutoSizeMode = fill ? DataGridViewAutoSizeColumnMode.Fill : DataGridViewAutoSizeColumnMode.None,
        };
        if (fill) c.MinimumWidth = 120;
        if (center) c.DefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleCenter;
        if (!readOnly) c.DefaultCellStyle.BackColor = AppStyle.MemoYellow;
        return c;
    }

    // ---------------- 표시 ----------------

    private void ReloadCourses() => _courses = _repo.GetAllCourses().ToList();

    private void BuildDriverButtons()
    {
        _driverBar.SuspendLayout();
        _driverBar.Controls.Clear();
        foreach (var d in _catalog.Drivers(_courses))
        {
            var b = AppStyle.SecondaryButton(d.Name);
            b.Height = 36; AppStyle.FitWidth(b, 40, 84); b.Margin = new Padding(0, 0, 6, 0);
            b.Tag = d.Id;
            var driver = d;
            b.Click += (_, _) => { _driver = driver; ShowCourse(); };
            _driverBar.Controls.Add(b);
        }
        _driverBar.ResumeLayout();
    }

    private void ShowCourse()
    {
        foreach (AntdUI.Button b in _driverBar.Controls) AppStyle.SetToggle(b, (long)b.Tag! == _driver?.Id);
        foreach (var (d, b) in _dayButtons)
        {
            int n = _courses.FirstOrDefault(c => c.DriverId == _driver?.Id && c.Day == d)?.StoreIds.Count ?? 0;
            b.Text = n > 0 ? $"{DayText.Short(d)} {n}" : DayText.Short(d);
            b.Width = n > 0 ? 64 : 52;
            AppStyle.SetToggle(b, d == _day);
        }
        UpdateNotice();

        _current = _driver is null ? [] : _repo.GetCourse(_driver.Id, _day).ToList();
        _courseTitle.Text = _driver is null ? "기사를 골라 주세요"
            : $"{_driver.Name} {DayText.Short(_day)}요일 코스 · {_current.Count}곳" +
              (_current.Count > OrderSheetLayout.StoresPerPage ? $" (발주서 {(_current.Count + OrderSheetLayout.StoresPerPage - 1) / OrderSheetLayout.StoresPerPage}쪽)" : "");
        FillGrid();
        FillPool();
    }

    private void FillGrid(int select = -1)
    {
        _grid.Rows.Clear();
        for (int i = 0; i < _current.Count; i++)
        {
            var id = _current[i];
            var s = _catalog.Store(id);
            int r = _grid.Rows.Add(i + 1, _catalog.DisplayName(id), s?.FullName ?? "", _catalog.Contact(id));
            var row = _grid.Rows[r];
            row.Tag = id;
            var problem = Problem(id, s);
            if (problem.Length > 0)
            {
                row.Cells[1].Style.ForeColor = AppStyle.CheckRedText;
                row.Cells[2].Style.ForeColor = AppStyle.CheckRedText;
                foreach (DataGridViewCell cell in row.Cells) cell.ToolTipText = "확인할 점 : " + problem;
            }
        }
        if (_grid.Rows.Count > 0)
        {
            int idx = Math.Clamp(select < 0 ? 0 : select, 0, _grid.Rows.Count - 1);
            _grid.ClearSelection();
            _grid.Rows[idx].Selected = true;
            _grid.CurrentCell = _grid.Rows[idx].Cells[0];
        }
    }

    /// <summary>코스 매장에서 확인할 점 : 세븐이 아니게 됨, 판매박사에 없음, 담당 기사가 다름.</summary>
    private string Problem(long id, PanStore? s)
    {
        if (s is null) return "판매박사에 없음";
        if (!s.IsCourseTarget) return $"코스 대상 아님({s.Vendor})";
        if (s.Driver.Length > 0 && !IsMine(s)) return $"판매박사 담당 {s.Driver}";
        return "";
    }

    /// <summary>판매박사 거래처 담당 이름이 지금 고른 기사(직원번호)인지.</summary>
    private bool IsMine(PanStore s) => _driver is not null && _catalog.DriverIdOf(s.Driver) == _driver.Id;

    private void FillPool()
    {
        if (_driver is null) { _pool.Rows.Clear(); return; }
        var inCourse = _current.ToHashSet();
        var daysOf = _courses.SelectMany(c => c.StoreIds.Select(id => (id, c)))
                             .GroupBy(x => x.id)
                             .ToDictionary(g => g.Key, g => string.Join(" ", g.Select(x => (x.c.DriverId == _driver.Id ? "" : x.c.Driver + " ") + DayText.Short(x.c.Day))));
        var q = _search.Text.Trim();
        var list = _catalog.CourseStores
            .Where(s => !inCourse.Contains(s.Id))
            .Where(s => _allDrivers.Checked || IsMine(s) || s.Driver.Length == 0)
            .Where(s => q.Length == 0 || s.FullName.Contains(q, StringComparison.OrdinalIgnoreCase)
                        || _catalog.DisplayName(s.Id).Contains(q, StringComparison.OrdinalIgnoreCase))
            .OrderBy(s => daysOf.ContainsKey(s.Id) ? 1 : 0)
            .ThenBy(s => s.Name, StringComparer.CurrentCulture)
            .ToList();
        _pool.Rows.Clear();
        foreach (var s in list)
        {
            int r = _pool.Rows.Add(s.FullName, s.Driver.Length == 0 ? "(없음)" : s.Driver, daysOf.GetValueOrDefault(s.Id, "없음"));
            _pool.Rows[r].Tag = s.Id;
            if (!daysOf.ContainsKey(s.Id)) _pool.Rows[r].Cells[2].Style.ForeColor = AppStyle.CheckRedText;
        }
        _pool.ClearSelection();
    }

    /// <summary>코스가 하나도 없으면 전표로 만들기 안내를 보여 준다.</summary>
    private void UpdateNotice()
    {
        _notice.Controls.Clear();
        _remake.Visible = _courses.Count > 0;
        if (_courses.Count > 0)
        {
            // 코스가 있으면 판매박사 자료와 맞지 않는 매장을 알려 준다 (requirement 8.3 변경 알림)
            var notices = CourseChecker.Check(_catalog, _courses);
            if (notices.Count == 0) { _notice.Height = 0; return; }
            var bar = new Card { Dock = DockStyle.Fill, FillColor = AppStyle.AttnBg, EdgeColor = AppStyle.AttnBorder, Padding = new Padding(18, 6, 10, 6), Margin = new Padding(0) };
            var msg = new Label
            {
                Text = "코스를 확인할 매장이 있어요 :  " + CourseChecker.Summary(notices),
                Dock = DockStyle.Fill, Font = AppStyle.Font(10.5f, true), ForeColor = AppStyle.Attn, TextAlign = ContentAlignment.MiddleLeft,
            };
            var more = AppStyle.SecondaryButton("자세히 보기");
            more.Dock = DockStyle.Right; AppStyle.FitWidth(more, 48);
            more.Click += (_, _) => Ui.RunSafe(this, _host.Log, "변경 알림 보기", () => ShowNotices(notices));
            bar.Controls.Add(msg);
            bar.Controls.Add(more);
            _notice.Height = 60;
            _notice.Padding = new Padding(0, 4, 0, 4);
            _notice.Controls.Add(bar);
            return;
        }
        var card = new Card { Dock = DockStyle.Fill, FillColor = AppStyle.AttnBg, EdgeColor = AppStyle.AttnBorder, Padding = new Padding(18, 10, 12, 10), Margin = new Padding(0) };
        var text = new Label
        {
            Text = "아직 등록된 코스가 없어요. 최근 8주 판매박사 전표를 보고 기사·요일별 코스(매장과 순서)를 자동으로 만들 수 있어요.\n" +
                   "만든 뒤에 기사마다 순서가 맞는지 확인해 주세요. 거꾸로면 [순서 거꾸로]를 누르면 돼요.",
            Dock = DockStyle.Fill, Font = AppStyle.Font(10f), ForeColor = AppStyle.Attn, TextAlign = ContentAlignment.MiddleLeft,
        };
        var make = AppStyle.PineButton("전표로 코스 만들기");
        make.Dock = DockStyle.Right; AppStyle.FitWidth(make, 48);
        make.Click += (_, _) => Ui.RunSafe(this, _host.Log, "코스 만들기", () => MakeFromSlips(confirmReplace: false));
        card.Controls.Add(text);
        card.Controls.Add(make);
        _notice.Height = 74;
        _notice.Padding = new Padding(0, 4, 0, 4);
        _notice.Controls.Add(card);
    }

    /// <summary>변경 알림 목록을 보여 주고, 고른 매장의 코스로 간다.</summary>
    private void ShowNotices(IReadOnlyList<CourseNotice> notices)
    {
        using var f = new CourseNoticeForm(notices);
        if (f.ShowDialog(this) != DialogResult.OK || f.Selected is not { } n) return;
        if (n.Courses.Count > 0)
        {
            var c = n.Courses[0];
            _driver = c.DriverInfo;
            _day = c.Day;
            _search.Text = "";
            ShowCourse();
            int idx = _current.IndexOf(n.StoreId);
            if (idx >= 0) FillGrid(idx);
        }
        else
        {
            // 코스에 없는 매장 : 담당 기사 코스를 열고 오른쪽 목록에서 찾아 둔다
            var store = _catalog.Store(n.StoreId);
            var did = _catalog.DriverIdOf(store?.Driver);
            var d = did is null ? null : _catalog.Drivers(_courses).FirstOrDefault(x => x.Id == did);
            if (d is not null) _driver = d;
            else _allDrivers.Checked = true;
            ShowCourse();
            _search.Text = store?.Code.Length > 0 ? store.Code : store?.Name ?? "";
            if (_pool.Rows.Count > 0) { _pool.ClearSelection(); _pool.Rows[0].Selected = true; }
            Ui.Info(this, $"‘{n.StoreName}’을(를) 넣을 요일을 위에서 고른 뒤, 오른쪽 목록에서 골라 [코스에 넣기]를 눌러 주세요.");
        }
    }

    private void Saved(string what)
    {
        _saved.Text = $"✓ {what} 저장됨 ({DateTime.Now:HH:mm:ss})";
    }

    // ---------------- 동작 ----------------

    private void SaveCurrent(string what, int select)
    {
        _repo.SaveCourse(_driver!, _day, _current);
        _host.Log.Info($"코스 저장 ({what}): {_driver!.Name}(직원 {_driver.Id}) {DayText.Short(_day)} {_current.Count}곳");
        ReloadCourses();
        ShowCourseKeepSelection(select);
        Saved(what);
    }

    private void ShowCourseKeepSelection(int select)
    {
        ShowCourse();
        if (select >= 0) FillGrid(select);
    }

    private int SelectedIndex => _grid.CurrentRow?.Index ?? -1;

    private void AddSelected()
    {
        if (_driver is null) return;
        var ids = _pool.SelectedRows.Cast<DataGridViewRow>().OrderBy(r => r.Index).Select(r => (long)r.Tag!).ToList();
        if (ids.Count == 0) { Ui.Info(this, "오른쪽 목록에서 넣을 매장을 먼저 골라 주세요."); return; }
        // 고른 매장 바로 아래에 넣는다 (고른 매장이 없으면 맨 끝)
        int at = SelectedIndex < 0 ? _current.Count : SelectedIndex + 1;
        _current.InsertRange(at, ids.Where(id => !_current.Contains(id)));
        SaveCurrent("매장 넣기", at);
    }

    private void MoveSelected(int delta)
    {
        int i = SelectedIndex, j = i + delta;
        if (i < 0 || j < 0 || j >= _current.Count) return;
        (_current[i], _current[j]) = (_current[j], _current[i]);
        SaveCurrent("순서", j);
    }

    private void ReverseOrder()
    {
        if (_current.Count < 2) return;
        _current.Reverse();
        SaveCurrent("순서 거꾸로", 0);
    }

    private void RemoveSelected()
    {
        int i = SelectedIndex;
        if (i < 0) return;
        var name = _catalog.DisplayName(_current[i]);
        if (!Ui.Confirm(this, $"‘{name}’을(를) {_driver?.Name} {DayText.Short(_day)}요일 코스에서 뺄까요?")) return;
        _current.RemoveAt(i);
        SaveCurrent("매장 빼기", i);
    }

    private void MoveToOtherCourse()
    {
        int i = SelectedIndex;
        if (i < 0 || _driver is null) return;
        var id = _current[i];
        using var f = new MoveCourseForm(_catalog.DisplayName(id), _catalog.Drivers(_courses), _driver, _day);
        if (f.ShowDialog(this) != DialogResult.OK) return;
        if (f.Driver.Id == _driver.Id && f.Day == _day)
        {
            Ui.Info(this, "지금 보고 있는 코스와 같은 코스예요.\n다른 기사나 다른 요일을 골라 주세요.");
            return;
        }

        var target = _repo.GetCourse(f.Driver.Id, f.Day).ToList();
        if (!target.Contains(id)) target.Add(id);
        _repo.SaveCourse(f.Driver, f.Day, target);
        _current.RemoveAt(i);
        _host.Log.Info($"코스 옮기기: 매장 {id} {_driver.Name} {DayText.Short(_day)} → {f.Driver.Name}(직원 {f.Driver.Id}) {DayText.Short(f.Day)}");
        SaveCurrent($"{f.Driver.Name} {DayText.Short(f.Day)}요일 코스로 옮기기", i);
    }

    private void OnNameEdited(object? sender, DataGridViewCellEventArgs e)
    {
        if (e.ColumnIndex != ColName || e.RowIndex < 0) return;
        var row = _grid.Rows[e.RowIndex];
        var id = (long)row.Tag!;
        var text = (row.Cells[ColName].Value as string)?.Trim();
        Ui.RunSafe(this, _host.Log, "발주서 이름 고치기", () =>
        {
            _repo.SetDisplayName(id, string.IsNullOrWhiteSpace(text) || text == _catalog.Store(id)?.Name ? null : text);
            _catalog.SetDisplayName(id, text);
            // 비우면 기본 이름으로 돌아간 것을 보여 준다 (편집이 끝난 뒤 바꿔야 해서 미룸)
            BeginInvoke(() => { if (e.RowIndex < _grid.Rows.Count) _grid.Rows[e.RowIndex].Cells[ColName].Value = _catalog.DisplayName(id); });
            Saved("발주서 이름");
        });
    }

    /// <summary>최근 8주 전표로 모든 코스를 만든다 (이미 있으면 바꿀지 먼저 묻는다).</summary>
    private void MakeFromSlips(bool confirmReplace)
    {
        var suggested = CourseSuggester.Suggest(_catalog.Source.Stores, _catalog.Source.Slips, _catalog.Source.Drivers);
        if (suggested.Count == 0)
        {
            Ui.Warn(this, "최근 8주 판매박사 전표에서 세븐·개인편의점 매장 배송을 찾지 못해 코스를 만들 수 없어요.\n[판매박사 자료 다시 읽기]를 누른 뒤 다시 해 주세요.");
            return;
        }
        var summary = string.Join("\n", suggested.GroupBy(c => c.Driver)
            .Select(g => $"  {g.Key} : " + string.Join(", ", g.Select(c => $"{DayText.Short(c.Day)} {c.StoreIds.Count}곳"))));
        var src = _catalog.Source;
        var made = $"{src.From:M월 d일} ~ {src.To:M월 d일} 판매박사 전표로 코스 {suggested.Count}개를 만들었어요.\n\n{summary}";
        if (confirmReplace && _courses.Count > 0)
        {
            // 저장된 코스를 모두 바꾸는 일 : 빨간 버튼 확인 창, 처음 포커스는 [취소] (UI 점검 2026-12-15)
            var msg = "저장된 코스를 모두 전표 코스로 바꿀까요?\n" + made +
                      "\n\n지금 저장된 코스는 모두 지워지고 이것으로 바뀌어요. 되돌릴 수 없어요.\n고친 발주서 이름과 품목은 그대로예요.";
            if (!Ui.ConfirmDanger(this, "코스 다시 만들기", msg, "모든 코스 바꾸기")) return;
        }
        else if (!Ui.Confirm(this, made + "\n\n이대로 저장할까요? 저장한 뒤에도 얼마든지 고칠 수 있어요.")) return;

        _repo.ReplaceAllCourses(suggested);
        _host.Log.Info($"코스 자동 만들기 저장: {suggested.Count}개 ({src.From:yyyy-MM-dd}~{src.To:yyyy-MM-dd} 전표)");
        ReloadCourses();
        if (_driver is null || !_courses.Any(c => c.DriverId == _driver.Id)) _driver = _courses.FirstOrDefault()?.DriverInfo;
        var firstDay = _courses.Where(c => c.DriverId == _driver?.Id).Select(c => c.Day).FirstOrDefault(DayOfWeek.Monday);
        _day = firstDay;
        BuildDriverButtons();
        ShowCourse();
        Saved("코스");
        Ui.Info(this, "코스를 저장했어요.\n\n기사마다 순서(위 → 아래 = 배송 순서)가 맞는지 확인해 주세요.\n" +
                      "어떤 기사는 전표를 마지막 매장부터 입력해서 순서가 거꾸로 나올 수 있어요. 그럴 땐 [순서 거꾸로]를 누르면 돼요.");
    }
}
