using System.Drawing.Drawing2D;

namespace SmileStore.App.Controls;

/// <summary>사이드바 메뉴 한 줄. 아이콘 + 글자 + 선택 강조(옅은 초록 둥근 배경).</summary>
internal sealed class NavItem : Control
{
    private bool _hover;
    private bool _selected;

    public string Glyph { get; set; } = "";
    public string Caption { get; set; } = "";
    public bool ComingSoon { get; set; }

    /// <summary>메뉴를 접었을 때 : 아이콘만 가운데에 그린다(이름은 마우스를 올리면 풍선 도움말).</summary>
    public bool Compact
    {
        get => _compact;
        set { _compact = value; Invalidate(); }
    }
    private bool _compact;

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

        // 선택: 옅은 초록 둥근 배경 + 초록 글씨 / 마우스 올림: 옅은 회색 배경
        if (_selected || _hover)
        {
            using var b = new SolidBrush(_selected ? AppStyle.SidebarSelected : AppStyle.SidebarHover);
            int inset = _compact ? 10 : 12;
            using var path = AppStyle.RoundedPath(new RectangleF(inset, 2, Width - inset * 2, Height - 4), 10);
            g.FillPath(b, path);
        }

        var dim = ComingSoon && !_selected;
        var iconColor = _selected ? AppStyle.SidebarSelectedText : dim ? AppStyle.SidebarSection : AppStyle.SidebarText;
        if (!string.IsNullOrEmpty(Glyph))
        {
            using var icf = AppStyle.IconFont(13f);
            TextRenderer.DrawText(g, Glyph, icf, _compact ? new Rectangle(0, 0, Width, Height) : new Rectangle(24, 0, 26, Height),
                iconColor, TextFormatFlags.VerticalCenter | TextFormatFlags.HorizontalCenter);
        }
        if (_compact) return;

        int textRight = Width - 18;
        var textColor = _selected ? AppStyle.SidebarSelectedText : dim ? AppStyle.SidebarSection : AppStyle.SidebarText;
        var f = AppStyle.Font(11f, _selected);
        TextRenderer.DrawText(g, Caption, f, new Rectangle(58, 0, Math.Max(0, textRight - 58), Height),
            textColor, TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine);
    }
}
