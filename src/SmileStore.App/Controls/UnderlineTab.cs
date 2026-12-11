namespace SmileStore.App.Controls;

/// <summary>
/// 밑줄 탭 한 개(UI 정리안 2026-12-11). 고르면 초록 굵은 글씨 + 아래 초록 막대, 아니면 회색 글씨.
/// 탭 줄 아래의 옅은 구분선은 부모가 그린다.
/// </summary>
internal sealed class UnderlineTab : Control
{
    private bool _selected, _hover;

    public bool Selected
    {
        get => _selected;
        set { _selected = value; Invalidate(); }
    }

    public UnderlineTab(string text)
    {
        Text = text;
        Height = 48;
        Cursor = Cursors.Hand;
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint
            | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        Width = TextRenderer.MeasureText(text, AppStyle.Font(11.5f, true)).Width + 36;
    }

    protected override void OnMouseEnter(EventArgs e) { _hover = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { _hover = false; Invalidate(); base.OnMouseLeave(e); }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(AppStyle.BackOf(Parent));
        var color = _selected ? AppStyle.SidebarSelectedText : _hover ? AppStyle.TextPrimary : AppStyle.SidebarText;
        TextRenderer.DrawText(g, Text, AppStyle.Font(11.5f, _selected), new Rectangle(0, 0, Width, Height - 3), color,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine);
        if (_selected)
            using (var b = new SolidBrush(AppStyle.Pine)) g.FillRectangle(b, 0, Height - 3, Width, 3);
    }
}
