using System.Drawing.Drawing2D;

namespace SmileStore.App.Controls;

/// <summary>사이드바 메뉴 한 줄. 아이콘 + 글자 + 선택 강조(옅은 초록 둥근 배경).</summary>
internal sealed class NavItem : Control
{
    private bool _hover;
    private bool _selected;

    public string Glyph { get; set; } = "";
    public string Caption { get; set; } = "";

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
        TabStop = true;   // 키보드(Tab)로도 메뉴를 고를 수 있게 (UI 점검 2026-12-15)
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint
            | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
    }

    protected override void OnMouseEnter(EventArgs e) { _hover = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { _hover = false; Invalidate(); base.OnMouseLeave(e); }
    // 누른 메뉴로 초점을 옮긴다(예전에는 처음 초점을 받은 [홈]에 초점이 계속 남았음, 2026-12-15)
    protected override void OnMouseClick(MouseEventArgs e) { Focus(); Activated?.Invoke(this, EventArgs.Empty); base.OnMouseClick(e); }
    protected override void OnGotFocus(EventArgs e) { Invalidate(); base.OnGotFocus(e); }
    protected override void OnLostFocus(EventArgs e) { Invalidate(); base.OnLostFocus(e); }
    protected override void OnChangeUICues(UICuesEventArgs e) { Invalidate(); base.OnChangeUICues(e); }   // Tab을 누르면 테두리가 보이게
    protected override bool IsInputKey(Keys keyData) => keyData is Keys.Enter or Keys.Space || base.IsInputKey(keyData);
    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.KeyCode is Keys.Enter or Keys.Space) { Activated?.Invoke(this, EventArgs.Empty); e.Handled = true; }
        base.OnKeyDown(e);
    }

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

        // 키보드(Tab)로 고르는 중일 때만 초록 테두리. 마우스만 쓸 때는 Windows가 ShowFocusCues를 꺼 둔다
        // (예전에는 초점만 있으면 그려서 프로그램을 켜면 [홈]에 테두리가 계속 남았음, 2026-12-15)
        if (Focused && ShowFocusCues)
        {
            int inset = _compact ? 10 : 12;
            using var pen = new Pen(AppStyle.Pine, 2);
            using var path = AppStyle.RoundedPath(new RectangleF(inset + 1, 3, Width - inset * 2 - 2, Height - 6), 9);
            g.DrawPath(pen, path);
        }

        var iconColor = _selected ? AppStyle.SidebarSelectedText : AppStyle.SidebarText;
        if (!string.IsNullOrEmpty(Glyph))
        {
            using var icf = AppStyle.IconFont(13f);
            TextRenderer.DrawText(g, Glyph, icf, _compact ? new Rectangle(0, 0, Width, Height) : new Rectangle(24, 0, 26, Height),
                iconColor, TextFormatFlags.VerticalCenter | TextFormatFlags.HorizontalCenter);
        }
        if (_compact) return;

        int textRight = Width - 18;
        var textColor = _selected ? AppStyle.SidebarSelectedText : AppStyle.SidebarText;
        var f = AppStyle.Font(11f, _selected);
        TextRenderer.DrawText(g, Caption, f, new Rectangle(58, 0, Math.Max(0, textRight - 58), Height),
            textColor, TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine);
    }
}
