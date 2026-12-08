using SmileStore.Core.Course;

namespace SmileStore.App.Forms;

/// <summary>코스를 고쳐야 할 매장 목록 (변경 알림 자세히 보기). 고른 매장의 코스로 갈 수 있다.</summary>
internal sealed class CourseNoticeForm : Form
{
    private readonly DataGridView _grid = new();
    private readonly IReadOnlyList<CourseNotice> _notices;

    /// <summary>[이 매장 코스로 가기]로 고른 알림 (닫기면 null).</summary>
    public CourseNotice? Selected { get; private set; }

    public CourseNoticeForm(IReadOnlyList<CourseNotice> notices)
    {
        _notices = notices;
        Text = Ui.Title + " - 코스를 확인할 매장";
        if (AppStyle.AppIcon is { } icon) Icon = icon;
        StartPosition = FormStartPosition.CenterParent;
        BackColor = Color.White;
        Font = AppStyle.Body();
        ClientSize = new Size(1000, 600);
        MinimizeBox = false;
        Padding = new Padding(20, 14, 20, 14);

        var hint = new Label
        {
            Text = "판매박사 자료와 저장된 코스가 맞지 않는 매장이에요. 줄을 두 번 누르면 그 매장의 코스로 가요.\n" +
                   "코스에 없는 매장은 넣을 코스를 고른 뒤 오른쪽 목록에서 넣어 주세요.",
            Dock = DockStyle.Top, Height = 52, ForeColor = AppStyle.TextSecondary,
        };

        AppStyle.StyleGrid(_grid);
        _grid.Dock = DockStyle.Fill;
        _grid.ReadOnly = true;
        _grid.AllowUserToAddRows = false;
        _grid.AllowUserToResizeRows = false;
        _grid.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
        _grid.MultiSelect = false;
        _grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "확인할 점", Width = 290 });
        _grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "매장", Width = 260 });
        _grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "내용", AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill });
        _grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "들어간 코스", Width = 160 });
        foreach (var n in notices)
            _grid.Rows.Add(CourseChecker.KindText(n.Kind), n.StoreName, n.Detail,
                string.Join(", ", n.Courses.Select(c => DayText.CourseName(c.Driver, c.Day))));
        _grid.CellDoubleClick += (_, e) => { if (e.RowIndex >= 0) Go(e.RowIndex); };

        var bar = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 52, FlowDirection = FlowDirection.RightToLeft, Padding = new Padding(0, 8, 0, 0) };
        var close = AppStyle.SecondaryButton("닫기"); close.Width = 100; close.Height = 40; close.DialogResult = DialogResult.Cancel;
        var go = AppStyle.PineButton("이 매장 코스로 가기"); go.Height = 40; AppStyle.FitWidth(go, 40);
        go.Click += (_, _) => { if (_grid.CurrentRow is { } r) Go(r.Index); };
        bar.Controls.Add(close);
        bar.Controls.Add(go);
        CancelButton = close;

        Controls.Add(AppStyle.InCard(_grid, new Padding(1, 1, 1, 8)));
        Controls.Add(hint);
        Controls.Add(bar);
    }

    private void Go(int row)
    {
        Selected = _notices[row];
        DialogResult = DialogResult.OK;
        Close();
    }
}
