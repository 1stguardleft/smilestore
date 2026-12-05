using System.Drawing.Drawing2D;

namespace SmileStore.App.Controls;

/// <summary>사이드바 메뉴 한 줄. 아이콘 + 글자 + 선택 강조 바 + (선택적) "준비 중" 배지.</summary>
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
        Height = 46;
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
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;

        var bg = _selected ? AppStyle.SidebarSelected : _hover ? AppStyle.SidebarHover : AppStyle.Sidebar;
        using (var b = new SolidBrush(bg)) g.FillRectangle(b, ClientRectangle);

        if (_selected)
        {
            using var bar = new SolidBrush(AppStyle.Accent);
            using var path = AppStyle.RoundedPath(new Rectangle(0, 9, 4, Height - 18), 2);
            g.FillPath(bar, path);
        }

        var iconColor = _selected ? AppStyle.SidebarText : AppStyle.SidebarDim;
        if (!string.IsNullOrEmpty(Glyph))
        {
            using var icf = AppStyle.IconFont(14f);
            TextRenderer.DrawText(g, Glyph, icf, new Rectangle(16, 0, 28, Height),
                iconColor, TextFormatFlags.VerticalCenter | TextFormatFlags.HorizontalCenter);
        }

        var textColor = _selected ? AppStyle.SidebarText : AppStyle.SidebarDim;
        using var f = AppStyle.Font(10.5f, _selected);
        int textWidth = ComingSoon ? Width - 118 : Width - 62; // 배지 있는 항목만 공간 확보
        TextRenderer.DrawText(g, Caption, f, new Rectangle(50, 0, textWidth, Height),
            textColor, TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.EndEllipsis);

        if (ComingSoon)
        {
            const string tag = "준비 중";
            using var pf = AppStyle.Font(8f);
            var size = TextRenderer.MeasureText(g, tag, pf);
            int pw = size.Width + 14, ph = 18;
            var pill = new Rectangle(Width - pw - 14, (Height - ph) / 2, pw, ph);
            using (var pb = new SolidBrush(AppStyle.PillBg))
            using (var path = AppStyle.RoundedPath(pill, 9))
                g.FillPath(pb, path);
            TextRenderer.DrawText(g, tag, pf, pill, AppStyle.SidebarDim,
                TextFormatFlags.VerticalCenter | TextFormatFlags.HorizontalCenter);
        }
    }
}
