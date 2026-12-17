using SmileStore.Core.Storage;

namespace SmileStore.App.Controls;

/// <summary>
/// 달력의 하루 칸. 날짜·정산 현황(배지)·일정(점+글자).
/// 2026-12-17 사용자 요청 : 직접 그리던 칸을 AntdUI 부품으로(둥근 바탕 AntdUI.Panel, 오늘 원 AntdUI.Tag, 정산 배지 AntdUI.Tag, 일정 AntdUI.Badge).
/// 칸 구분선(오른쪽·아래)만 바깥 틀이 그린다. 값을 바꾼 뒤 <see cref="Apply"/>를 부른다.
/// </summary>
internal sealed class DayCell : Panel
{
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

    private static readonly Color LineColor = AppStyle.Divider;
    private static readonly Color EmptyFill = Color.FromArgb(0xFA, 0xFB, 0xFA);
    private const int LineH = 21, BadgeH = 22;

    private readonly AntdUI.Panel _inner = new() { Radius = 8, Shadow = 0, BorderWidth = 0, Back = Color.White, BackColor = Color.White };
    private readonly PassTag _num = new() { Radius = 13, BorderWidth = 0, AutoSize = false, Size = new Size(26, 26), Padding = new Padding(0) };
    private readonly AntdUI.Tag _status = new() { BorderWidth = 0, Radius = 6, Font = AppStyle.Font(10f, true), AutoSize = false, Height = BadgeH };
    private readonly List<PassBadge> _events = [];
    private readonly PassLabel _more = new() { Font = AppStyle.Font(10f, true), ForeColor = AppStyle.Info, BackColor = Color.Transparent };
    private bool _hover, _check;
    private int _statusW;   // 배지 원래 폭(칸이 좁을 때만 줄임)

    public DayCell()
    {
        AntdKit.EnsureTheme();
        DoubleBuffered = true;
        Cursor = Cursors.Hand;
        BackColor = Color.White;
        Padding = new Padding(3, 3, 4, 4);
        _inner.Dock = DockStyle.Fill;
        _inner.Controls.Add(_num);
        _inner.Controls.Add(_status);
        _inner.Controls.Add(_more);
        Controls.Add(_inner);
        _inner.Resize += (_, _) => LayoutItems();
        _inner.MouseEnter += (_, _) => { _hover = true; PaintBack(); };
        _inner.MouseLeave += (_, _) => { if (!_inner.ClientRectangle.Contains(_inner.PointToClient(Cursor.Position))) { _hover = false; PaintBack(); } };
        _inner.Click += (_, _) => Pick();
        _status.Click += (_, _) => { Pick(); if (InMonth && _check) CheckClicked?.Invoke(this, EventArgs.Empty); };
    }

    private void Pick()
    {
        if (InMonth) Picked?.Invoke(this, EventArgs.Empty);   // 다른 달 칸은 빈 칸(누를 수 없음)
    }

    /// <summary>바꾼 값(날짜·정산 현황·일정)으로 칸을 다시 꾸민다.</summary>
    public void Apply()
    {
        Cursor = InMonth ? Cursors.Hand : Cursors.Default;
        _num.Visible = InMonth;
        _status.Visible = false;
        _check = false;
        if (InMonth)
        {
            var dow = Date.DayOfWeek;
            _num.Text = Date.Day.ToString();
            _num.Font = AppStyle.Font(10.5f, IsToday);
            _num.BackColor = IsToday ? AppStyle.Pine : Color.Transparent;
            _num.ForeColor = IsToday ? Color.White
                : dow == DayOfWeek.Sunday ? AppStyle.Problem
                : dow == DayOfWeek.Saturday ? AppStyle.Info
                : AppStyle.TextPrimary;
            // 정산 현황 : 작은 둥근 배지 (글씨 10pt 굵게, UI 점검 2026-12-15)
            if (Close is { } st)
            {
                _check = st.CheckCount > 0;
                SetStatus(_check ? $"확인 필요 {st.CheckCount}" : "정산 완료",
                    _check ? AppStyle.CheckRedText : AppStyle.OkGreenText, _check ? AppStyle.CheckRedBg : AppStyle.OkGreenBg);
            }
            else if (Settleable) SetStatus("정산 안 함", AppStyle.Attn, AppStyle.AttnBadgeBg);
            _status.Cursor = _check ? Cursors.Hand : Cursors.Default;
        }
        // 일정 : 점 + 글자 (세무 파랑, 나머지 회색)
        while (_events.Count < DayEvents.Count)
        {
            var b = new PassBadge { Font = AppStyle.Font(10f), ForeColor = AppStyle.TextSecondary, BackColor = Color.Transparent, AutoSize = false, Height = LineH };
            _events.Add(b);
            _inner.Controls.Add(b);
        }
        for (int i = 0; i < _events.Count; i++)
        {
            if (i >= DayEvents.Count || !InMonth) { _events[i].Visible = false; continue; }
            var ev = DayEvents[i];
            _events[i].Text = ev.Content;
            _events[i].Fill = ev.Kind == "세무" ? AppStyle.Info : AppStyle.Faint;
        }
        PaintBack();
        LayoutItems();
    }

    private void SetStatus(string text, Color fore, Color fill)
    {
        _status.Text = text;
        _status.ForeColor = fore;
        _status.BackColor = fill;
        _status.Width = _statusW = TextRenderer.MeasureText(text, _status.Font).Width + 14;
        _status.Visible = true;
    }

    private void PaintBack()
    {
        var bg = !InMonth ? EmptyFill : IsSelected ? AppStyle.PineSoft : _hover ? Color.FromArgb(0xF7, 0xF8, 0xFA) : Color.White;
        BackColor = InMonth ? Color.White : EmptyFill;
        _inner.Back = bg;
        _inner.BackColor = BackColor;
        _inner.BorderWidth = IsSelected && InMonth ? 1.5f : 0;
        _inner.BorderColor = AppStyle.Pine;
        _inner.Invalidate(true);
    }

    /// <summary>날짜 → 배지 → 일정 순서로 놓는다. 칸에 들어가는 만큼만 보이고, 못 보인 개수는 "+N".</summary>
    private void LayoutItems()
    {
        int w = _inner.ClientSize.Width, h = _inner.ClientSize.Height;
        _num.Location = new Point(7, 6);
        int y = 37;
        if (_status.Visible)
        {
            _status.Location = new Point(7, y);
            _status.Width = Math.Min(_statusW, Math.Max(20, w - 14));
            y += BadgeH + 4;
        }
        int count = InMonth ? DayEvents.Count : 0;
        int fit = Math.Max(0, (h - 3 - y) / LineH);                 // 이 칸에 들어가는 줄 수
        int shownMax = count <= fit ? count : Math.Max(0, fit - 1); // 다 못 보이면 한 줄은 "+N" 자리
        for (int i = 0; i < _events.Count; i++)
        {
            bool show = i < shownMax;
            _events[i].Visible = show;
            if (show) _events[i].SetBounds(7, y + i * LineH, Math.Max(10, w - 12), LineH - 1);
        }
        int shown = Math.Min(shownMax, count);
        _more.Visible = count > shown;
        if (_more.Visible)
        {
            _more.Text = $"+{count - shown}";
            // 줄이 하나도 안 남으면 날짜 숫자 오른쪽에 "+N"
            if (fit > 0) { _more.TextAlign = ContentAlignment.MiddleLeft; _more.SetBounds(19, y + shown * LineH, Math.Max(10, w - 26), LineH - 1); }
            else { _more.TextAlign = ContentAlignment.MiddleRight; _more.SetBounds(37, 6, Math.Max(10, w - 45), 26); }
        }
    }

    // 칸 구분선(오른쪽·아래만 그려 선이 두 겹이 되지 않게)
    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        using var line = new Pen(LineColor);
        e.Graphics.DrawLine(line, Width - 1, 0, Width - 1, Height - 1);
        e.Graphics.DrawLine(line, 0, Height - 1, Width - 1, Height - 1);
    }

    protected override void OnResize(EventArgs eventargs) { base.OnResize(eventargs); Invalidate(); }

    private const int WM_NCHITTEST = 0x84, HTTRANSPARENT = -1;

    /// <summary>마우스를 통과시키는 부품(아래 둥근 바탕이 누름·마우스 올림을 받음).</summary>
    private sealed class PassTag : AntdUI.Tag
    {
        protected override void WndProc(ref Message m)
        {
            if (m.Msg == WM_NCHITTEST) { m.Result = HTTRANSPARENT; return; }
            base.WndProc(ref m);
        }
    }

    private sealed class PassBadge : AntdUI.Badge
    {
        protected override void WndProc(ref Message m)
        {
            if (m.Msg == WM_NCHITTEST) { m.Result = HTTRANSPARENT; return; }
            base.WndProc(ref m);
        }
    }

    private sealed class PassLabel : AntdUI.Label
    {
        protected override void WndProc(ref Message m)
        {
            if (m.Msg == WM_NCHITTEST) { m.Result = HTTRANSPARENT; return; }
            base.WndProc(ref m);
        }
    }
}
