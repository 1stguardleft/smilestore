namespace SmileStore.App.Views;

/// <summary>추후 모듈 자리. 기능 이름·설명과 함께 "준비 중"을 보여 준다.</summary>
public sealed class ComingSoonView : UserControl
{
    private readonly Card _card = new() { Width = 560, Height = 300 };

    public ComingSoonView(string glyph, string title, string desc)
    {
        BackColor = AppStyle.PageBg;

        var icon = new Label
        {
            Text = glyph,
            Font = AppStyle.IconFont(40f),
            ForeColor = AppStyle.Accent,
            Dock = DockStyle.Top,
            Height = 70,
            TextAlign = ContentAlignment.MiddleCenter,
        };
        var name = new Label
        {
            Text = title,
            Font = AppStyle.Font(17f, true),
            ForeColor = AppStyle.TextPrimary,
            Dock = DockStyle.Top,
            Height = 40,
            TextAlign = ContentAlignment.MiddleCenter,
        };
        var pill = new Label
        {
            Text = "준비 중",
            Font = AppStyle.Font(9.5f, true),
            ForeColor = AppStyle.Accent,
            BackColor = AppStyle.AccentSoft,
            AutoSize = false,
            Height = 26,
            Width = 80,
            TextAlign = ContentAlignment.MiddleCenter,
            Anchor = AnchorStyles.None,
        };
        AppStyle.Rounded(pill, 13);
        var pillHost = new Panel { Dock = DockStyle.Top, Height = 40 };
        pillHost.Controls.Add(pill);
        pillHost.Resize += (_, _) => pill.Location = new Point((pillHost.Width - pill.Width) / 2, 7);

        var body = new Label
        {
            Text = desc,
            Font = AppStyle.Body(),
            ForeColor = AppStyle.TextSecondary,
            Dock = DockStyle.Fill,
            TextAlign = ContentAlignment.TopCenter,
            Padding = new Padding(20, 10, 20, 0),
        };

        _card.Controls.Add(body);
        _card.Controls.Add(pillHost);
        _card.Controls.Add(name);
        _card.Controls.Add(icon);
        Controls.Add(_card);

        Layout += (_, _) => Center();
    }

    private void Center()
        => _card.Location = new Point(Math.Max(0, (Width - _card.Width) / 2), Math.Max(0, (Height - _card.Height) / 2));
}
