using System.Drawing.Drawing2D;

namespace SmileStore.App.Controls;

/// <summary>사이드바 메뉴 한 줄. 아이콘 + 글자 + 선택 강조(둥근 배경) + (선택적) "준비 중" 배지.</summary>
internal sealed class NavItem : Control
{
    private bool _hover;
    private bool _selected;

    public string Glyph { get; set; } = "";
    public string Caption { get; set; } = "";
    public bool ComingSoon { get; set; }

    public bool Selected
    {
        get => _selected;
        set { _selected = value; Invalidate(); }
    }

    public event EventHandler? Activated;

    public NavItem()
    {
        Height = 44;
        Cursor = Cursors.Hand;
        DoubleBuffered = true;
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint
            | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
    }

    protected override void OnMouseEnter(EventArgs e) { _hover = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { _hover = false; Invalidate(); base.OnMouseLeave(e); }
    protected override void OnMouseClick(MouseEventArgs e) { Activated?.Invoke(this, EventArgs.Empty); base.OnMouseClick(e); }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.Clear(AppStyle.Sidebar);

        // 선택·마우스 올림: 좌우 여백을 둔 둥근 배경 + 왼쪽 강조 막대
        if (_selected || _hover)
        {
            using var b = new SolidBrush(_selected ? AppStyle.SidebarSelected : AppStyle.SidebarHover);
            using var path = AppStyle.RoundedPath(new RectangleF(10, 3, Width - 20, Height - 6), 8);
            g.FillPath(b, path);
        }
        if (_selected)
        {
            using var bar = new SolidBrush(Color.FromArgb(0x4A, 0xB0, 0x7E));
            using var path = AppStyle.RoundedPath(new RectangleF(10, 12, 3, Height - 24), 1.5f);
            g.FillPath(bar, path);
        }

        var dim = ComingSoon && !_selected;
        var iconColor = _selected ? AppStyle.SidebarText : dim ? AppStyle.SidebarSection : AppStyle.SidebarDim;
        if (!string.IsNullOrEmpty(Glyph))
        {
            using var icf = AppStyle.IconFont(13f);
            TextRenderer.DrawText(g, Glyph, icf, new Rectangle(22, 0, 26, Height),
                iconColor, TextFormatFlags.VerticalCenter | TextFormatFlags.HorizontalCenter);
        }

        // "준비 중" 배지 자리를 먼저 잡고, 글자는 그 왼쪽까지만 그린다(겹침 방지)
        int textRight = Width - 16;
        if (ComingSoon)
        {
            const string tag = "준비 중";
            var pf = AppStyle.Font(8f);
            var size = TextRenderer.MeasureText(g, tag, pf);
            int pw = size.Width + 10, ph = 18;
            var pill = new Rectangle(Width - pw - 18, (Height - ph) / 2, pw, ph);
            using (var pb = new SolidBrush(AppStyle.PillBg))
            using (var path = AppStyle.RoundedPath(pill, 9))
                g.FillPath(pb, path);
            TextRenderer.DrawText(g, tag, pf, pill, AppStyle.SidebarDim,
                TextFormatFlags.VerticalCenter | TextFormatFlags.HorizontalCenter | TextFormatFlags.SingleLine);
            textRight = pill.Left - 6;
        }

        var textColor = _selected ? AppStyle.SidebarText : dim ? AppStyle.SidebarDim : Color.FromArgb(0xD5, 0xDB, 0xE4);
        var f = AppStyle.Font(10.5f, _selected);
        TextRenderer.DrawText(g, Caption, f, new Rectangle(54, 0, Math.Max(0, textRight - 54), Height),
            textColor, TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine);
    }
}
