using SmileStore.App.Controls;
using SmileStore.Core.Course;

namespace SmileStore.App.Forms;

/// <summary>매장을 다른 코스(기사 × 요일)로 옮길 때 옮길 곳을 고르는 작은 창.</summary>
internal sealed class MoveCourseForm : Form
{
    private readonly AntdUI.Select _driver = AntdKit.Select(220, 11f);
    private readonly AntdUI.Select _day = AntdKit.Select(220, 11f);

    private readonly IReadOnlyList<PanDriver> _drivers;

    /// <summary>고른 기사(판매박사 직원번호 기준, 2026-12-13).</summary>
    public PanDriver Driver => _drivers[_driver.SelectedIndex];
    public DayOfWeek Day => DayText.Week[_day.SelectedIndex];

    public MoveCourseForm(string storeName, IReadOnlyList<PanDriver> drivers, PanDriver currentDriver, DayOfWeek currentDay)
    {
        _drivers = drivers;
        Text = Ui.Title + " - 다른 코스로 옮기기";
        if (AppStyle.AppIcon is { } icon) Icon = icon;
        StartPosition = FormStartPosition.CenterParent;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false; MinimizeBox = false;
        BackColor = Color.White;
        Font = AppStyle.Body();
        ClientSize = new Size(500, 250);
        Padding = new Padding(24, 18, 24, 16);

        foreach (var d in drivers) _driver.Items.Add(d.Name);
        var cur = drivers.ToList().FindIndex(d => d.Id == currentDriver.Id);
        _driver.SelectedIndex = cur >= 0 ? cur : 0;
        foreach (var d in DayText.Week) _day.Items.Add(DayText.Short(d) + "요일");
        _day.SelectedIndex = Array.IndexOf(DayText.Week, currentDay);

        var grid = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 3 };
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 80));
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        for (int i = 0; i < 3; i++) grid.RowStyles.Add(new RowStyle(SizeType.Absolute, i == 0 ? 50 : 46));
        var title = new Label { Text = $"‘{storeName}’을(를) 어느 코스로 옮길까요?", Dock = DockStyle.Fill, Font = AppStyle.Font(11f, true), ForeColor = AppStyle.TextPrimary };
        grid.Controls.Add(title, 0, 0);
        grid.SetColumnSpan(title, 2);
        grid.Controls.Add(new Label { Text = "기사", Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft }, 0, 1);
        grid.Controls.Add(_driver, 1, 1);
        grid.Controls.Add(new Label { Text = "요일", Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft }, 0, 2);
        grid.Controls.Add(_day, 1, 2);

        var bar = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 48, FlowDirection = FlowDirection.RightToLeft };
        var ok = AppStyle.PineButton("옮기기"); ok.Width = 110; ok.Height = 42;
        // 지금 코스와 같은 곳을 고르면 아무 일도 안 일어나므로 알려 주고 창을 그대로 둔다 (UI 점검 2026-12-15)
        ok.Click += (_, _) =>
        {
            if (Driver.Id == currentDriver.Id && Day == currentDay)
            {
                Ui.Info(this, "지금 있는 코스와 같은 코스예요.\n다른 기사나 다른 요일을 골라 주세요.");
                return;
            }
            DialogResult = DialogResult.OK;
            Close();
        };
        var cancel = AppStyle.SecondaryButton("취소"); cancel.Width = 90; cancel.Height = 42; cancel.DialogResult = DialogResult.Cancel;
        bar.Controls.Add(ok);
        bar.Controls.Add(cancel);
        AcceptButton = ok;
        CancelButton = cancel;

        Controls.Add(grid);
        Controls.Add(bar);
    }
}
