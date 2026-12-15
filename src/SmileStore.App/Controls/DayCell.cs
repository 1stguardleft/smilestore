using System.Drawing.Drawing2D;
using SmileStore.Core.Storage;

namespace SmileStore.App.Controls;

/// <summary>달력의 하루 칸. 날짜·정산 현황(배지)·일정(점+글자)을 직접 그린다(자식 컨트롤 없이 페인트).</summary>
internal sealed class DayCell : Control
{
    private bool _hover;

    public DateOnly Date { get; set; }
    public bool InMonth { get; set; } = true;
    public bool IsToday { get; set; }
    public bool IsSelected { get; set; }
    public bool Settleable { get; set; }          // 지난 날인데 정산 안 함
    public CloseRepository.CloseStatus? Close { get; set; }
    public IReadOnlyList<HomeEvent> DayEvents { get; set; } = [];

    public event EventHandler? Picked;

    /// <summary>"확인 필요 N" 배지를 눌렀을 때(날짜 선택 뒤에 발생).</summary>
    public event EventHandler? CheckClicked;

    private Rectangle _checkBadge = Rectangle.Empty; // 마지막으로 그린 확인 필요 배지 영역

    private static readonly Color Saturday = AppStyle.Info;
    private static readonly Color TaxBlue = AppStyle.Info;
    private static readonly Color LineColor = AppStyle.Divider;
    private static readonly Color EmptyFill = Color.FromArgb(0xFA, 0xFB, 0xFA);

    public DayCell()
    {
        DoubleBuffered = true;
        Cursor = Cursors.Hand;
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint
            | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
    }

    protected override void OnMouseClick(MouseEventArgs e)
    {
        if (!InMonth) { base.OnMouseClick(e); return; }   // 다른 달 칸은 빈 칸(누를 수 없음)
        Picked?.Invoke(this, EventArgs.Empty);
        if (!_checkBadge.IsEmpty && _checkBadge.Contains(e.Location)) CheckClicked?.Invoke(this, EventArgs.Empty);
        base.OnMouseClick(e);
    }
    protected override void OnMouseEnter(EventArgs e) { _hover = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { _hover = false; Invalidate(); base.OnMouseLeave(e); }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        // 다른 달 날짜는 숫자 없이 옅은 빈 칸으로 둔다(이번 달만 보이게)
        g.Clear(InMonth ? Color.White : EmptyFill);
        Cursor = InMonth ? Cursors.Hand : Cursors.Default;

        // 칸 구분선(오른쪽·아래만 그려 선이 두 겹이 되지 않게)
        using (var line = new Pen(LineColor))
        {
            g.SmoothingMode = SmoothingMode.None;
            g.DrawLine(line, Width - 1, 0, Width - 1, Height - 1);
            g.DrawLine(line, 0, Height - 1, Width - 1, Height - 1);
            g.SmoothingMode = SmoothingMode.AntiAlias;
        }

        if (!InMonth) { _checkBadge = Rectangle.Empty; return; }

        // 선택·마우스 올림: 안쪽에 둥근 배경
        var inner = new RectangleF(3.5f, 3.5f, Width - 8, Height - 8);
        if (IsSelected || _hover)
        {
            using var path = AppStyle.RoundedPath(inner, 8);
            using (var b = new SolidBrush(IsSelected ? AppStyle.PineSoft : Color.FromArgb(0xF7, 0xF8, 0xFA))) g.FillPath(b, path);
            if (IsSelected) using (var p = new Pen(AppStyle.Pine, 1.5f)) g.DrawPath(p, path);
        }

        // 날짜 숫자(오늘은 초록 원)
        var dow = Date.DayOfWeek;
        var numColor = !InMonth ? Color.FromArgb(0xB8, 0xBE, 0xC8)
            : dow == DayOfWeek.Sunday ? AppStyle.Problem
            : dow == DayOfWeek.Saturday ? Saturday
            : AppStyle.TextPrimary;
        var numFont = AppStyle.Font(10.5f, IsToday);
        var numText = Date.Day.ToString();
        var numRect = new Rectangle(10, 9, 26, 26);
        if (IsToday)
        {
            using var circle = new SolidBrush(AppStyle.Pine);
            g.FillEllipse(circle, numRect);
            TextRenderer.DrawText(g, numText, numFont, numRect, Color.White,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
        }
        else
        {
            TextRenderer.DrawText(g, numText, numFont, numRect, numColor,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
        }

        if (!InMonth) return;

        int y = 40;
        int w = Width - 22;
        // 정산 현황: 작은 둥근 배지 (글씨 10pt 굵게, UI 점검 2026-12-15)
        _checkBadge = Rectangle.Empty;
        if (Close is { } st)
        {
            bool check = st.CheckCount > 0;
            var r = Badge(g, check ? $"확인 필요 {st.CheckCount}" : "정산 완료",
                check ? AppStyle.CheckRedText : AppStyle.OkGreenText,
                check ? AppStyle.CheckRedBg : AppStyle.OkGreenBg, 10, y, w);
            if (check) _checkBadge = Rectangle.Inflate(r, 2, 2);
            y += BadgeH + 4;
        }
        else if (Settleable)
        {
            Badge(g, "정산 안 함", AppStyle.Attn, AppStyle.AttnBadgeBg, 10, y, w);
            y += BadgeH + 4;
        }

        // 일정: 점 + 글자(10pt). 칸에 들어가는 만큼만 보이고, 못 보인 개수는 "+N"으로
        var ef = AppStyle.Font(10f);
        const int lineH = 21;
        int fit = Math.Max(0, (Height - 6 - y) / lineH);           // 이 칸에 들어가는 줄 수
        int count = DayEvents.Count;
        int shownMax = count <= fit ? count : Math.Max(0, fit - 1); // 다 못 보이면 한 줄은 "+N" 자리
        int shown = 0;
        foreach (var ev in DayEvents)
        {
            if (shown >= shownMax) break;
            var col = ev.Kind == "세무" ? TaxBlue : AppStyle.Faint;
            using (var b = new SolidBrush(col)) g.FillEllipse(b, 12, y + 7, 6, 6);
            TextRenderer.DrawText(g, ev.Content, ef, new Rectangle(22, y, Width - 30, lineH - 1), AppStyle.TextSecondary,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine);
            y += lineH; shown++;
        }
        if (count > shown)
        {
            // 줄이 하나도 안 남으면 날짜 숫자 오른쪽에 "+N"
            var more = $"+{count - shown}";
            var rect = fit > 0 ? new Rectangle(22, y, Width - 30, lineH - 1) : new Rectangle(40, 9, Width - 50, 26);
            TextRenderer.DrawText(g, more, AppStyle.Font(10f, true), rect, AppStyle.Info,
                (fit > 0 ? TextFormatFlags.Left : TextFormatFlags.Right) | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine);
        }
    }

    private const int BadgeH = 22;

    private static Rectangle Badge(Graphics g, string text, Color fore, Color fill, int x, int y, int maxWidth)
    {
        var f = AppStyle.Font(10f, true);
        var size = TextRenderer.MeasureText(g, text, f);
        int bw = Math.Min(maxWidth, size.Width + 12), bh = BadgeH;
        var r = new Rectangle(x, y, bw, bh);
        using (var path = AppStyle.RoundedPath(r, 6))
        using (var b = new SolidBrush(fill))
            g.FillPath(b, path);
        TextRenderer.DrawText(g, text, f, r, fore,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine);
        return r;
    }
}
