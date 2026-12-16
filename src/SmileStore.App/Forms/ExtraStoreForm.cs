using SmileStore.Core.Course;

namespace SmileStore.App.Forms;

/// <summary>
/// 긴급 발주 매장 더하기 (requirement 8.6, 2026-12-16) : 코스에 없는 매장을 고르면 그 날짜 그 코스 발주서에만 맨 뒤로 들어간다.
/// 코스(요일마다 도는 매장)는 바뀌지 않는다.
/// </summary>
internal sealed class ExtraStoreForm : Form
{
    private readonly CourseCatalog _catalog;
    private readonly HashSet<long> _inCourse;
    private readonly Dictionary<long, string> _otherCourses;
    private readonly AntdUI.Input _search = new() { Font = AppStyle.Font(11f), PlaceholderText = "매장 이름이나 점포코드로 찾기", Radius = 6 };
    private readonly DataGridView _grid = new();
    private readonly ComboBox _place = new() { DropDownStyle = ComboBoxStyle.DropDownList, Font = AppStyle.Font(11f), Width = 360, Margin = new Padding(0, 6, 0, 0) };
    private readonly List<long?> _placeIds = [];

    /// <summary>고른 매장 (닫기면 빈 목록).</summary>
    public List<long> Selected { get; } = [];

    /// <summary>넣을 자리 : 바로 앞 매장 (0 = 맨 앞, null = 맨 뒤). 여러 곳을 고르면 그 자리부터 차례로.</summary>
    public long? AfterId => _placeIds[Math.Max(0, _place.SelectedIndex)];

    /// <param name="course">매장을 더할 코스(지금 들어 있는 매장은 목록에서 뺌)</param>
    /// <param name="dayCourses">이 날짜의 코스들 (다른 코스에 들어 있는 매장을 알려 주는 데 씀)</param>
    public ExtraStoreForm(CourseCatalog catalog, CourseEntry course, DateOnly date, IEnumerable<CourseEntry> dayCourses)
    {
        _catalog = catalog;
        _inCourse = course.StoreIds.ToHashSet();
        _otherCourses = dayCourses.Where(c => c.DriverId != course.DriverId)
            .SelectMany(c => c.StoreIds.Select(id => (id, name: DayText.CourseName(c.Driver, c.Day))))
            .GroupBy(x => x.id)
            .ToDictionary(g => g.Key, g => string.Join(", ", g.Select(x => x.name)));

        Text = Ui.Title + " - 긴급 매장 더하기";
        if (AppStyle.AppIcon is { } icon) Icon = icon;
        StartPosition = FormStartPosition.CenterParent;
        BackColor = Color.White;
        Font = AppStyle.Body();
        ClientSize = new Size(820, 620);
        MinimizeBox = false;
        Padding = new Padding(20, 14, 20, 14);

        var hint = new Label
        {
            Text = $"{date:M월 d일} {DayText.CourseName(course.Driver, course.Day)}요일 발주서에만 매장을 더해요. 코스는 바뀌지 않아요.\n" +
                   "아래에서 넣을 자리를 고르세요(나중에 ◀ ▶로 옮길 수도 있어요). 여러 곳은 Ctrl을 누른 채 고르세요.",
            Dock = DockStyle.Top, Height = 56, ForeColor = AppStyle.TextSecondary,
        };
        var searchHost = new Panel { Dock = DockStyle.Top, Height = 50, Padding = new Padding(0, 4, 0, 6) };
        _search.Dock = DockStyle.Fill;
        _search.TextChanged += (_, _) => Fill();
        searchHost.Controls.Add(_search);

        AppStyle.StyleGrid(_grid);
        _grid.Dock = DockStyle.Fill;
        _grid.ReadOnly = true;
        _grid.AllowUserToAddRows = false;
        _grid.AllowUserToResizeRows = false;
        _grid.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
        _grid.MultiSelect = true;
        _grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "매장", AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill });
        _grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "담당 기사", Width = 130 });
        _grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "이 날 다른 코스", Width = 200 });
        _grid.CellDoubleClick += (_, e) => { if (e.RowIndex >= 0) Done(); };

        // 넣을 자리 (2026-12-16 사용자 요청 : 긴급 매장도 순서를 바꿀 수 있게). 기본 맨 뒤
        _place.Items.Add("맨 뒤"); _placeIds.Add(null);
        _place.Items.Add("맨 앞"); _placeIds.Add(0);
        for (int i = 0; i < course.StoreIds.Count; i++)
        {
            _place.Items.Add($"{i + 1}. {catalog.DisplayName(course.StoreIds[i])} 다음");
            _placeIds.Add(course.StoreIds[i]);
        }
        _place.SelectedIndex = 0;
        var placeRow = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 50, WrapContents = false, Padding = new Padding(0, 8, 0, 0) };
        placeRow.Controls.Add(new Label { Text = "넣을 자리", AutoSize = true, Font = AppStyle.Font(11f, true), ForeColor = AppStyle.TextPrimary, Margin = new Padding(0, 10, 12, 0) });
        placeRow.Controls.Add(_place);

        var bar = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 56, FlowDirection = FlowDirection.RightToLeft, Padding = new Padding(0, 10, 0, 0) };
        var close = AppStyle.SecondaryButton("취소"); close.Width = 100; close.Height = 40; close.DialogResult = DialogResult.Cancel;
        var ok = AppStyle.PineButton("발주서에 더하기"); ok.Height = 40; AppStyle.FitWidth(ok, 40);
        ok.Click += (_, _) => Done();
        bar.Controls.Add(close);
        bar.Controls.Add(ok);
        CancelButton = close;

        Controls.Add(AppStyle.InCard(_grid, new Padding(1, 1, 1, 8)));
        Controls.Add(searchHost);
        Controls.Add(hint);
        Controls.Add(placeRow);
        Controls.Add(bar);
        Fill();
        Shown += (_, _) => _search.Focus();
    }

    private void Fill()
    {
        var q = _search.Text.Trim();
        var list = _catalog.CourseStores
            .Where(s => !_inCourse.Contains(s.Id))
            .Where(s => q.Length == 0 || s.FullName.Contains(q, StringComparison.OrdinalIgnoreCase)
                        || _catalog.DisplayName(s.Id).Contains(q, StringComparison.OrdinalIgnoreCase))
            .ToList();
        _grid.Rows.Clear();
        foreach (var s in list)
        {
            int r = _grid.Rows.Add(s.FullName, s.Driver.Length == 0 ? "(없음)" : s.Driver, _otherCourses.GetValueOrDefault(s.Id, ""));
            _grid.Rows[r].Tag = s.Id;
        }
        _grid.ClearSelection();
    }

    private void Done()
    {
        Selected.Clear();
        Selected.AddRange(_grid.SelectedRows.Cast<DataGridViewRow>().OrderBy(r => r.Index).Select(r => (long)r.Tag!));
        if (Selected.Count == 0) { Ui.Info(this, "더할 매장을 골라 주세요."); return; }
        DialogResult = DialogResult.OK;
        Close();
    }
}
