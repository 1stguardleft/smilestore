using System.Drawing.Drawing2D;
using SmileStore.Core.Storage;

namespace SmileStore.App.Controls;

/// <summary>달력의 하루 칸. 날짜·정산 현황(점+글자)·일정 칩을 직접 그린다(자식 컨트롤 없이 페인트).</summary>
internal sealed class DayCell : Control
{
    public DateOnly Date { get; set; }
    public bool InMonth { get; set; } = true;
    public bool IsToday { get; set; }
    public bool IsSelected { get; set; }
    public bool Settleable { get; set; }          // 지난 날인데 정산 안 함
    public CloseRepository.CloseStatus? Close { get; set; }
    public IReadOnlyList<HomeEvent> DayEvents { get; set; } = [];

    public event EventHandler? Picked;

    public DayCell()
    {
        DoubleBuffered = true;
        Cursor = Cursors.Hand;
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint
            | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
    }

    protected override void OnMouseClick(MouseEventArgs e) { Picked?.Invoke(this, EventArgs.Empty); base.OnMouseClick(e); }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;

        var bg = IsToday ? Color.FromArgb(0xEC, 0xF6, 0xEE) : Color.White;
        using (var b = new SolidBrush(bg)) g.FillRectangle(b, ClientRectangle);

        // 테두리 / 선택 강조
        using (var pen = new Pen(IsSelected ? AppStyle.Pine : AppStyle.CardBorder, IsSelected ? 2f : 1f))
            g.DrawRectangle(pen, 0, 0, Width - 1, Height - 1);

        // 날짜 숫자
        var dow = Date.DayOfWeek;
        var numColor = !InMonth ? AppStyle.Faint
            : dow == DayOfWeek.Sunday ? AppStyle.Problem
            : dow == DayOfWeek.Saturday ? Color.FromArgb(0x2B, 0x6C, 0xB0)
            : AppStyle.TextPrimary;
        using var numFont = AppStyle.Font(11f, true);
        var numText = Date.Day.ToString();
        if (IsToday)
        {
            using var circle = new SolidBrush(AppStyle.TextPrimary);
            g.FillEllipse(circle, 6, 5, 22, 22);
            TextRenderer.DrawText(g, numText, numFont, new Rectangle(6, 5, 22, 22), Color.White,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
        }
        else
        {
            TextRenderer.DrawText(g, numText, numFont, new Rectangle(8, 5, 40, 20), numColor,
                TextFormatFlags.Left | TextFormatFlags.Top);
        }

        if (!InMonth) return;

        int y = 30;
        // 정산 현황
        if (Close is { } st)
        {
            bool check = st.CheckCount > 0;
            var c = check ? AppStyle.Problem : AppStyle.Ready;
            Dot(g, 9, y + 4, c);
            var txt = check ? $"확인 필요 {st.CheckCount}건" : "정산 끝";
            using var f = AppStyle.Font(8.5f, check);
            TextRenderer.DrawText(g, txt, f, new Rectangle(18, y, Width - 22, 16), c, TextFormatFlags.Left | TextFormatFlags.EndEllipsis);
            y += 18;
        }
        else if (Settleable)
        {
            using (var pen = new Pen(AppStyle.Faint)) g.DrawEllipse(pen, 9, y + 4, 6, 6);
            using var f = AppStyle.Font(8.5f);
            TextRenderer.DrawText(g, "정산 안 함", f, new Rectangle(18, y, Width - 22, 16), AppStyle.Faint, TextFormatFlags.Left);
            y += 18;
        }

        // 일정 칩(최대 2개)
        using var ef = AppStyle.Font(8f);
        int shown = 0;
        foreach (var ev in DayEvents)
        {
            if (shown >= 2 || y > Height - 16) break;
            var col = ev.Kind == "세무" ? Color.FromArgb(0x2B, 0x6C, 0xB0) : AppStyle.TextSecondary;
            Dot(g, 9, y + 4, col);
            TextRenderer.DrawText(g, ev.Content, ef, new Rectangle(18, y, Width - 22, 14), AppStyle.TextSecondary,
                TextFormatFlags.Left | TextFormatFlags.EndEllipsis);
            y += 15; shown++;
        }
        if (DayEvents.Count > shown)
            TextRenderer.DrawText(g, $"+{DayEvents.Count - shown}", ef, new Rectangle(18, y, Width - 22, 14), AppStyle.Faint, TextFormatFlags.Left);
    }

    private static void Dot(Graphics g, int x, int y, Color c)
    {
        using var b = new SolidBrush(c);
        g.FillEllipse(b, x, y, 7, 7);
    }
}
