using SmileStore.App.Controls;
using System.Drawing.Drawing2D;
using SmileStore.Core.Reconcile;

namespace SmileStore.App.Views;

// 일정산 결과·조회 화면 부품 (2026-12-16 사용자 요청 : 아티팩트 "일정산 조회 화면 개선안" 모양대로 WinForms로).

/// <summary>
/// 필터 칩 : 둥근 알약 모양 AntdUI 버튼에 이름과 건수. 켜지면 진한 먹색(확인 필요는 빨강) 바탕에 흰 글씨.
/// (2026-12-17 사용자 요청 : 직접 그리던 칩을 AntdUI로)
/// </summary>
internal sealed class FilterChip : AntdUI.Button
{
    private string _label = "";
    private int _count;
    private bool _on;

    /// <summary>확인 필요 칩(켜지면 빨강, 꺼져도 건수는 빨강).</summary>
    public bool Danger { get; init; }

    public FilterChip()
    {
        AntdKit.EnsureTheme();
        Font = AppStyle.Font(10f, true);
        Height = 36;
        Shape = AntdUI.TShape.Round;
        WaveSize = 0;
        BorderWidth = 1;
        Margin = new Padding(0, 0, 8, 0);
        Apply();
    }

    public void Set(string label, int count)
    {
        _label = label; _count = count;
        Text = $"{label}  {count:N0}";
        AccessibleName = $"{label} {count}건";
        Width = TextRenderer.MeasureText(Text, Font).Width + 34;
    }

    public bool On { get => _on; set { _on = value; Apply(); } }

    private void Apply()
    {
        Color on = Danger ? AppStyle.CheckRedText : AppStyle.Navy;
        Type = _on ? AntdUI.TTypeMini.Primary : AntdUI.TTypeMini.Default;
        BackColor = on;
        DefaultBack = Color.White;
        BackHover = _on ? on : AppStyle.Subtle;
        BackActive = _on ? on : AppStyle.Subtle;
        ForeColor = _on ? Color.White : Danger && _count > 0 ? AppStyle.CheckRedText : AppStyle.TextPrimary;
        DefaultBorderColor = _on ? on : AppStyle.InputBorder;
        Invalidate();
    }
}

/// <summary>
/// 날짜 띠 (일정산 조회) : 위에 [‹] 12월 7일 ~ 12월 13일 [›] · [이번 주] · [12월 전체 보기] · 범례, 아래에 그 주 7칸(일~토).
/// 칸마다 요일·날짜·상태(확인 필요 N건 빨강 / 정산 완료 ✓ 초록 / 정산 안 함 회색). 누르면 그날로.
/// (2026-12-17 사용자 요청 : 그달 30일을 한 줄에 다 보여 주니 빽빽해서 한 주씩)
/// </summary>
internal sealed class DayStrip : AntdUI.Panel
{
    // 2026-12-17 사용자 요청 : 직접 그리던 띠를 AntdUI 부품(버튼·라벨·패널·배지)으로
    private DateOnly _week;     // 그 주 일요일
    private IReadOnlyDictionary<DateOnly, (bool Ran, int Check)> _status = new Dictionary<DateOnly, (bool, int)>();
    private DateOnly _from, _to;

    public event Action<DateOnly>? DayPicked;
    public event Action<DateOnly>? MonthPicked;      // 그달 전체 (그달 1일)
    public event Action<DateOnly>? WeekChanged;      // ‹ › · 이번 주 (그 주 일요일)
    public event Action<DateOnly>? WeekPicked;       // 이 주 전체 보기 (그 주 일요일, 2026-12-17 기사별 보고서용)

    private const int HeadH = 40, CellH = 66, Pad = 16;

    private readonly AntdUI.Label _title = new() { AutoSize = true, Font = AppStyle.Font(12.5f, true), ForeColor = AppStyle.TextPrimary, Anchor = AnchorStyles.Left, Margin = new Padding(10, 0, 10, 0), BackColor = AppStyle.CardBg };
    private readonly AntdUI.Button _prev = SmallButton("‹"), _next = SmallButton("›"), _thisWeek = SmallButton("이번 주"), _wholeWeek = SmallButton("이 주 전체 보기"), _all = SmallButton("");
    private readonly DayBox[] _cells = new DayBox[7];

    public DayStrip()
    {
        AntdKit.EnsureTheme();
        Radius = 14; Shadow = 0; BorderWidth = 1; BorderColor = AppStyle.CardBorder;
        Back = AppStyle.CardBg; BackColor = AppStyle.CardBg;
        Padding = new Padding(Pad, Pad, Pad, Pad);
        Height = Pad + HeadH + 10 + CellH + Pad;
        Font = AppStyle.Font(10f);

        var root = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2, Margin = new Padding(0), BackColor = AppStyle.CardBg };
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, HeadH + 10));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        // 머리 : ‹ 12월 7일 ~ 12월 13일 › [이번 주] [12월 전체 보기]   …   범례
        var head = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, Margin = new Padding(0, 0, 0, 10), BackColor = AppStyle.CardBg };
        head.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        head.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        var left = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.LeftToRight, WrapContents = false, Margin = new Padding(0), BackColor = AppStyle.CardBg };
        _prev.Width = _next.Width = 36;
        _prev.Font = _next.Font = AppStyle.Font(12f, true);
        _thisWeek.Margin = new Padding(14, 0, 0, 0);
        _wholeWeek.Margin = new Padding(8, 0, 0, 0);
        _all.Margin = new Padding(8, 0, 0, 0);
        left.Controls.AddRange([_prev, _title, _next, _thisWeek, _wholeWeek, _all]);
        _wholeWeek.Click += (_, _) => WeekPicked?.Invoke(_week);
        _prev.Click += (_, _) => WeekChanged?.Invoke(_week.AddDays(-7));
        _next.Click += (_, _) => WeekChanged?.Invoke(_week.AddDays(7));
        _thisWeek.Click += (_, _) => WeekChanged?.Invoke(WeekOf(DateOnly.FromDateTime(DateTime.Today)));
        _all.Click += (_, _) => MonthPicked?.Invoke(AllMonth);
        head.Controls.Add(left, 0, 0);
        var legend = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.LeftToRight, WrapContents = false, Margin = new Padding(0), BackColor = AppStyle.CardBg };
        foreach (var (text, color) in new[] { ("확인 필요 남음", AppStyle.CheckRedText), ("정산 완료", AppStyle.OkGreenText), ("정산 안 함", Color.FromArgb(0xC4, 0xC9, 0xD0)) })
        {
            var f = AppStyle.Font(9.5f);
            legend.Controls.Add(new AntdUI.Badge
            {
                Text = text, Fill = color, Font = f, ForeColor = AppStyle.TextSecondary, Margin = new Padding(14, 0, 0, 0), BackColor = AppStyle.CardBg, AutoSize = false,
                Size = new Size(TextRenderer.MeasureText(text, f).Width + 26, HeadH),
            });
        }
        head.ColumnStyles[1] = new ColumnStyle(SizeType.Absolute, legend.Controls.Cast<Control>().Sum(c => c.Width + c.Margin.Horizontal) + 4);
        head.Controls.Add(legend, 1, 0);
        root.Controls.Add(head, 0, 0);

        // 그 주 7칸
        var week = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 7, RowCount = 1, Margin = new Padding(0), BackColor = AppStyle.CardBg };
        week.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        for (int i = 0; i < 7; i++)
        {
            week.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f / 7));
            var box = _cells[i] = new DayBox { Dock = DockStyle.Fill, Margin = new Padding(i == 0 ? 0 : 5, 0, i == 6 ? 0 : 5, 0) };
            box.Click += (_, _) => DayPicked?.Invoke(box.Date);
            week.Controls.Add(box, i, 0);
        }
        root.Controls.Add(week, 0, 1);
        Controls.Add(root);
    }

    private static AntdUI.Button SmallButton(string text) => new()
    {
        Text = text, Height = 36, Radius = 8, WaveSize = 0, BorderWidth = 1, Font = AppStyle.Font(10f, true),
        ForeColor = AppStyle.TextSecondary, DefaultBorderColor = AppStyle.CardBorder,
        Width = TextRenderer.MeasureText(text, AppStyle.Font(10f, true)).Width + 30,
        Margin = new Padding(0), Anchor = AnchorStyles.Left,
    };

    /// <summary>그 날짜가 든 주의 일요일.</summary>
    public static DateOnly WeekOf(DateOnly d) => d.AddDays(-(int)d.DayOfWeek);

    public void SetData(DateOnly anyDayInWeek, IReadOnlyDictionary<DateOnly, (bool Ran, int Check)> status, DateOnly from, DateOnly to)
    {
        _week = WeekOf(anyDayInWeek);
        _status = status;
        _from = from; _to = to;
        var end = _week.AddDays(6);
        _title.Text = _week.Year == end.Year ? $"{_week:M월 d일} ~ {end:M월 d일}" : $"{_week:yyyy년 M월 d일} ~ {end:yyyy년 M월 d일}";
        _all.Text = $"{AllMonth.Month}월 전체 보기";
        _all.Width = TextRenderer.MeasureText(_all.Text, _all.Font).Width + 30;
        bool whole = WholeMonth;
        _all.Type = whole ? AntdUI.TTypeMini.Primary : AntdUI.TTypeMini.Default;
        _all.ForeColor = whole ? Color.White : AppStyle.TextSecondary;
        bool wk = WholeWeek;
        _wholeWeek.Type = wk ? AntdUI.TTypeMini.Primary : AntdUI.TTypeMini.Default;
        _wholeWeek.ForeColor = wk ? Color.White : AppStyle.TextSecondary;
        var today = DateOnly.FromDateTime(DateTime.Today);
        for (int i = 0; i < 7; i++)
        {
            var d = _week.AddDays(i);
            _status.TryGetValue(d, out var st);
            _cells[i].Set(d, st, sel: d >= _from && d <= _to, single: _from == _to && d == _from, future: d > today, first: i == 0);
        }
    }

    /// <summary>[그달 전체 보기]가 가리키는 달 : 보고 있는 주의 마지막 날(토요일)이 든 달, 그달이 아직 안 왔으면 일요일의 달.</summary>
    private DateOnly AllMonth
    {
        get
        {
            var end = _week.AddDays(6);
            var today = DateOnly.FromDateTime(DateTime.Today);
            var d = end.Day <= 3 && end > today ? _week : end;
            return new DateOnly(d.Year, d.Month, 1);
        }
    }

    /// <summary>보고 있는 주 전체(일요일부터 여러 날)를 고른 상태인지.</summary>
    private bool WholeWeek => _from == _week && _to > _from && _to <= _week.AddDays(6);

    private bool WholeMonth => _from.Day == 1 && _to > _from && _to.Month == _from.Month && _to.Year == _from.Year;

    /// <summary>하루 칸 : 둥근 AntdUI.Panel 안에 "12월 10일 목요일"과 상태 한 줄. 누르면 그날로.</summary>
    private sealed class DayBox : AntdUI.Panel
    {
        private readonly PassLabel _day = new() { Dock = DockStyle.Top, Height = 30, TextAlign = ContentAlignment.BottomCenter, BackColor = Color.Transparent };
        private readonly PassLabel _dow = new() { Height = 30, TextAlign = ContentAlignment.BottomLeft, BackColor = Color.Transparent, Font = AppStyle.Font(10f, true) };
        private readonly PassLabel _badge = new() { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleCenter, Font = AppStyle.Font(9.5f, true), BackColor = Color.Transparent, AutoEllipsis = true };
        private Color _fill = Color.White;
        private bool _hover;

        public DateOnly Date { get; private set; }

        public DayBox()
        {
            Radius = 10; Shadow = 0; BorderWidth = 1; Cursor = Cursors.Hand;
            Padding = new Padding(4, 4, 4, 4);
            Controls.Add(_badge);
            Controls.Add(_day);
            _day.Controls.Add(_dow);
            _day.Resize += (_, _) => Place();
            MouseEnter += (_, _) => { _hover = true; Paint2(); };
            MouseLeave += (_, _) => { _hover = false; Paint2(); };
        }

        public void Set(DateOnly d, (bool Ran, int Check) st, bool sel, bool single, bool future, bool first)
        {
            Date = d;
            _fill = single ? AppStyle.Pine : sel ? AppStyle.PineSoft : st.Ran && st.Check > 0 ? Color.FromArgb(0xFF, 0xF5, 0xF4) : Color.White;
            BorderColor = single ? AppStyle.Pine : sel ? Color.FromArgb(0xB7, 0xD9, 0xC6) : st.Ran && st.Check > 0 ? AppStyle.CheckRedBorder : AppStyle.CardBorder;
            var dow = "일월화수목금토"[(int)d.DayOfWeek] + "요일";
            Color dowC = single ? Color.FromArgb(0xE8, 0xF3, 0xED) : d.DayOfWeek == DayOfWeek.Sunday ? AppStyle.CheckRedText : d.DayOfWeek == DayOfWeek.Saturday ? AppStyle.Info : AppStyle.TextSecondary;
            Color dayC = single ? Color.White : future ? Color.FromArgb(0xB0, 0xB5, 0xBD) : AppStyle.TextPrimary;
            var dayText = d.Day == 1 || first ? $"{d.Month}월 {d.Day}일" : $"{d.Day}일";
            // "12월 10일 목요일" : 날짜는 크고 굵게, 요일은 작은 색 글자(AntdUI.Label 접미사)
            _day.Text = dayText;
            _day.Font = AppStyle.Font(12.5f, true);
            _day.ForeColor = dayC;
            _dow.Text = dow;
            _dow.ForeColor = dowC;
            Place();
            _badge.Text = future && !st.Ran ? "" : !st.Ran ? "정산 안 함" : st.Check > 0 ? $"확인 필요 {st.Check}건" : "✓ 정산 완료";
            _badge.ForeColor = single ? Color.White : !st.Ran ? Color.FromArgb(0x9A, 0xA0, 0xA8) : st.Check > 0 ? AppStyle.CheckRedText : AppStyle.OkGreenText;
            Paint2();
        }

        /// <summary>"12월 10일" + 작은 "목요일"을 칸 가운데에 나란히.</summary>
        private void Place()
        {
            int dw = TextRenderer.MeasureText(_day.Text, _day.Font).Width;
            int ww = TextRenderer.MeasureText(_dow.Text, _dow.Font).Width;
            int x0 = (_day.Width - dw - 6 - ww) / 2;
            _day.Padding = new Padding(Math.Max(0, x0), 0, 0, 0);
            _day.TextAlign = ContentAlignment.BottomLeft;
            _dow.SetBounds(Math.Max(0, x0) + dw + 6, 0, ww + 4, _day.Height - 2);
        }

        private void Paint2()
        {
            bool plain = _fill == Color.White;
            Back = plain && _hover ? AppStyle.Subtle : _fill;
            BackColor = AppStyle.CardBg;
            Invalidate(true);
        }
    }

    /// <summary>마우스를 통과시키는 AntdUI 라벨(아래 칸이 누름·마우스 올림을 받음).</summary>
    private sealed class PassLabel : AntdUI.Label
    {
        protected override void WndProc(ref Message m)
        {
            const int WM_NCHITTEST = 0x84, HTTRANSPARENT = -1;
            if (m.Msg == WM_NCHITTEST) { m.Result = HTTRANSPARENT; return; }
            base.WndProc(ref m);
        }
    }
}

/// <summary>둥근 결과 칩(대사 결과 글 + 색). AntdUI.Tag (2026-12-17).</summary>
internal sealed class StatusChip : AntdUI.Tag
{
    public StatusChip()
    {
        AntdKit.EnsureTheme();
        Font = AppStyle.Font(9.5f, true);
        AutoSize = true;
        Radius = 13;
        BorderWidth = 0;
        Padding = new Padding(6, 1, 6, 1);
        Margin = new Padding(0, 0, 0, 6);
    }

    public void Set(string text, Color fore, Color fill)
    {
        Text = text; ForeColor = fore; BackColor = fill;
        Invalidate();
    }
}

/// <summary>
/// 오른쪽 상세 칸 : 표에서 고른 건의 결과 칩·점포·날짜, 판매박사·세븐·차이 금액, 참고, 확인메모(바로 저장),
/// [처리함으로 표시] / [다른 날 건과 연결] / [품목별로 보기]. 무엇을 할지는 결과 화면이 이벤트로 받는다.
/// </summary>
internal sealed class CloseSidePanel : Card
{
    private readonly Panel _empty = new() { Dock = DockStyle.Fill, BackColor = AppStyle.CardBg };
    private readonly TableLayoutPanel _body = new() { Dock = DockStyle.Fill, ColumnCount = 1, BackColor = AppStyle.CardBg, Margin = new Padding(0), GrowStyle = TableLayoutPanelGrowStyle.AddRows };
    private readonly StatusChip _chip = new();
    // 아래 버튼 : 위 줄 [처리함으로 표시](폭 전체), 아래 줄 [다른 날 건과 연결] [품목별로 보기] 반반. 칸 아래에 늘 보임
    private readonly TableLayoutPanel _actions = new() { Dock = DockStyle.Bottom, ColumnCount = 2, RowCount = 2, Height = 10 + 44 + 38, Padding = new Padding(0, 10, 0, 0), Margin = new Padding(0), BackColor = AppStyle.CardBg };
    private int _memoRow, _amountsRow;
    private Control? _amounts;
    private bool _compact;
    private int _compactBelow;
    private const int MemoH = 46;       // 확인메모 칸(2026-12-17 : 줄이고 품목 비교에 자리를 줌)
    private const int ItemsMin = 96;    // 품목 비교 표 최소 높이(남는 높이가 있으면 모두 씀)
    private int _itemsRow, _fillRow;
    private readonly Label _itemsHead = new() { AutoSize = true, Font = AppStyle.Font(10f, true), ForeColor = AppStyle.TextSecondary, Margin = new Padding(0, 0, 0, 6), Text = "품목 비교" };
    private readonly AntTable _itemGrid = new() { Dock = DockStyle.Fill, Margin = new Padding(0, 0, 0, 12) };   // AntdUI 표 (2026-12-17)
    private readonly Label _store = new() { AutoSize = true, Font = AppStyle.Font(14.5f, true), ForeColor = AppStyle.TextPrimary, Margin = new Padding(0, 0, 0, 2) };
    private readonly Label _sub = new() { AutoSize = true, Font = AppStyle.Font(10f), ForeColor = AppStyle.TextSecondary, Margin = new Padding(0, 0, 0, 10) };
    private readonly Label _pan = AmountLabel(), _sev = AmountLabel(), _diff = AmountLabel();
    private readonly AntdUI.Input _memo = new()   // AntdUI 입력칸 (2026-12-17)
    {
        Multiline = true, Height = MemoH, Dock = DockStyle.Fill, Font = AppStyle.Font(10.5f), Radius = 8, WaveSize = 0,
        BackColor = AppStyle.MemoYellow, Margin = new Padding(0, 0, 0, 4), PlaceholderText = "확인한 원인이나 조치를 적어요 (저절로 저장돼요)",
    };
    private readonly Label _memoState = new() { AutoSize = true, Font = AppStyle.Font(9f), ForeColor = AppStyle.Faint, Margin = new Padding(0, 0, 0, 6), MinimumSize = new Size(0, 18) };
    private readonly AntdUI.Button _process = AppStyle.PineButton("처리함으로 표시");
    private readonly AntdUI.Button _link = AppStyle.SecondaryButton("다른 날 건과 연결");
    private readonly AntdUI.Button _items = AppStyle.SecondaryButton("자세히 보기 (창)");
    private readonly AntdUI.Button _input = AppStyle.SecondaryButton("포탈에 입고 넣기");
    public event Action<ReconcileRow>? InputClicked;
    // 내 확인건 (2026-12-17 사용자 요청) : 기사가 아니라 내가 확인할 건. 기사별 보고서에서 따로 묶음
    private readonly AntdUI.Checkbox _mine = AntdKit.Check("내 확인건", 10f);
    public event Action<ReconcileRow, bool>? MineChanged;
    private readonly System.Windows.Forms.Timer _memoTimer = new() { Interval = 800 };
    private ReconcileRow? _row;
    private bool _loading;

    public event Action<ReconcileRow>? ProcessClicked, LinkClicked, ItemsClicked;
    public event Action<ReconcileRow, string>? MemoChanged;

    public ReconcileRow? Row => _row;

    public CloseSidePanel()
    {
        Padding = new Padding(18, 16, 14, 14);
        Margin = new Padding(0);

        var hint = new Label
        {
            Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleCenter, Font = AppStyle.Font(10.5f), ForeColor = AppStyle.Faint,
            Text = "표에서 줄을 누르면\n여기에 자세히 나와요",
        };
        _empty.Controls.Add(hint);

        var amounts = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 3, RowCount = 1, Margin = new Padding(0), BackColor = AppStyle.CardBg };
        for (int i = 0; i < 3; i++) amounts.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 33.33f));
        amounts.Controls.Add(AmountBox("판매박사", _pan, false), 0, 0);
        amounts.Controls.Add(AmountBox("세븐", _sev, true), 1, 0);
        amounts.Controls.Add(AmountBox("차이", _diff, true), 2, 0);
        // 금액 세 칸을 감싸는 둥근 테두리 : AntdUI.Panel (2026-12-17, 전에는 직접 그림)
        var amountsBox = new AntdUI.Panel
        {
            Dock = DockStyle.Top, Height = 68, Margin = new Padding(0, 0, 0, 10), Padding = new Padding(2),
            Radius = 10, Shadow = 0, BorderWidth = 1, BorderColor = AppStyle.Divider, Back = AppStyle.CardBg, BackColor = AppStyle.CardBg,
        };
        amountsBox.Controls.Add(amounts);

        foreach (var b in new[] { _link, _items }) { b.AutoSize = false; b.Height = 44; b.Dock = DockStyle.Fill; b.Margin = new Padding(0); }
        _process.AutoSize = false; _process.Dock = DockStyle.Fill; _process.Margin = new Padding(0, 0, 0, 6);
        _process.Font = AppStyle.Font(10.5f, true);
        _link.Font = _items.Font = AppStyle.Font(9.5f);
        _link.Margin = new Padding(0, 0, 4, 0); _items.Margin = new Padding(4, 0, 0, 0);
        _actions.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        _actions.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        _actions.RowStyles.Add(new RowStyle(SizeType.Absolute, 44));
        _actions.RowStyles.Add(new RowStyle(SizeType.Absolute, 38));
        _actions.Controls.Add(_process, 0, 0);
        _actions.SetColumnSpan(_process, 2);
        _actions.Controls.Add(_input, 1, 0);
        _input.AutoSize = false; _input.Dock = DockStyle.Fill; _input.Margin = new Padding(3, 0, 0, 6);
        _input.Font = AppStyle.Font(10.5f, true);
        _input.Type = AntdUI.TTypeMini.Primary;
        _actions.Controls.Add(_link, 0, 1);
        _actions.Controls.Add(_items, 1, 1);

        _body.RowStyles.Clear();
        void Add(Control c, SizeType t = SizeType.AutoSize, float h = 0) { _body.RowStyles.Add(new RowStyle(t, h)); _body.Controls.Add(c, 0, _body.RowStyles.Count - 1); }
        Add(_chip);
        Add(_store);
        Add(_sub);
        Add(amountsBox, SizeType.Absolute, 70);
        _amounts = amountsBox;
        _amountsRow = _body.RowStyles.Count - 1;
        // 품목 비교 (2026-12-17 사용자 요청 : 따로 창을 열지 않고 다른 품목만 바로) — 남는 높이를 모두 씀
        Add(_itemsHead);
        Add(_itemGrid, SizeType.Absolute, ItemsMin);
        _itemsRow = _body.RowStyles.Count - 1;
        // 확인메모 머리 : 왼쪽 제목, 오른쪽 저장 상태(줄을 따로 쓰지 않아 메모 칸이 넓어짐)
        // 확인메모 머리 오른쪽 끝 : [내 확인건] 체크 (2026-12-17)
        var memoHead = new TableLayoutPanel { AutoSize = true, Dock = DockStyle.Top, ColumnCount = 3, RowCount = 1, Margin = new Padding(0, 0, 0, 6), BackColor = AppStyle.CardBg };
        memoHead.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        memoHead.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        memoHead.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        var mh = Head("확인메모 (원인 / 조치)"); mh.Margin = new Padding(0); mh.Anchor = AnchorStyles.Left;
        _memoState.Margin = new Padding(8, 0, 0, 0); _memoState.MinimumSize = Size.Empty; _memoState.Anchor = AnchorStyles.Right;
        _mine.Margin = new Padding(10, 0, 0, 0); _mine.Anchor = AnchorStyles.Right;
        _mine.ForeColor = AppStyle.TextPrimary;
        memoHead.Controls.Add(mh, 0, 0);
        memoHead.Controls.Add(_memoState, 1, 0);
        memoHead.Controls.Add(_mine, 2, 0);
        Add(memoHead);
        Add(_memo, SizeType.Absolute, MemoH);
        _memoRow = _body.RowStyles.Count - 1;
        // 남는 높이를 받는 빈 줄(없으면 마지막 줄인 메모 칸이 늘어남). 품목 표 높이는 FitMemo가 맞춤
        Add(new Panel { BackColor = AppStyle.CardBg, Margin = new Padding(0) }, SizeType.Percent, 100);
        _fillRow = _body.RowStyles.Count - 1;

        _body.AutoScroll = false;   // 품목 표가 늘었다 줄었다 하므로 굴림은 두지 않음
        StyleItemGrid();
        _body.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));

        _process.Click += (_, _) => { if (_row is { } r) ProcessClicked?.Invoke(r); };
        _link.Click += (_, _) => { if (_row is { } r) LinkClicked?.Invoke(r); };
        _items.Click += (_, _) => { if (_row is { } r) ItemsClicked?.Invoke(r); };
        _input.Click += (_, _) => { FlushMemo(); if (_row is { } r) InputClicked?.Invoke(r); };
        _memo.TextChanged += (_, _) =>
        {
            if (_loading) return;
            _memoState.Text = "적는 중…";
            _memoTimer.Stop(); _memoTimer.Start();
        };
        _mine.CheckedChanged += (_, _) =>
        {
            if (_loading || _row is not { } r || r.Mine == _mine.Checked) return;
            MineChanged?.Invoke(r, _mine.Checked);
        };
        _memoTimer.Tick += (_, _) => FlushMemo();
        _memo.Leave += (_, _) => FlushMemo();
        Disposed += (_, _) => _memoTimer.Dispose();
        Resize += (_, _) => FitWidths();
        // 확인메모 칸은 남는 높이를 모두 씀(최소 140)
        _body.Resize += (_, _) => FitMemo();

        // 버튼은 상세 칸 아래에 늘 보이게(내용이 길면 위쪽만 굴림)
        Controls.Add(_body);
        Controls.Add(_actions);
        Controls.Add(_empty);
        _body.Visible = false;
        _actions.Visible = false;
    }

    private static Label AmountLabel() => new() { AutoSize = true, Font = AppStyle.Font(11.5f, true), ForeColor = AppStyle.TextPrimary, Margin = new Padding(0) };

    private static Control AmountBox(string title, Label value, bool line)
    {
        var p = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, Padding = new Padding(9, 7, 2, 4), Margin = new Padding(0), BackColor = AppStyle.CardBg };
        p.Controls.Add(new Label { Text = title, AutoSize = true, Font = AppStyle.Font(9.5f), ForeColor = AppStyle.TextSecondary, Margin = new Padding(0, 0, 0, 2) });
        p.Controls.Add(value);
        if (!line) return p;
        // 칸 사이 세로 구분선 : AntdUI 구분선 (2026-12-17)
        var host = new Panel { Dock = DockStyle.Fill, Margin = new Padding(0), BackColor = AppStyle.CardBg };
        var lineHost = new Panel { Dock = DockStyle.Left, Width = 1, Padding = new Padding(0, 8, 0, 8), BackColor = AppStyle.CardBg };
        lineHost.Controls.Add(new AntdUI.Divider { Vertical = true, Dock = DockStyle.Fill, ColorSplit = AppStyle.Divider, Thickness = 1f, BackColor = AppStyle.CardBg });
        host.Controls.Add(p);
        host.Controls.Add(lineHost);
        return host;
    }

    private static Label Head(string text) => new() { Text = text, AutoSize = true, Font = AppStyle.Font(9.5f, true), ForeColor = AppStyle.TextSecondary, Margin = new Padding(0, 0, 0, 6) };

    private void FitWidths()
    {
        int w = Math.Max(200, ClientSize.Width - Padding.Horizontal - 4);
        var af = AppStyle.Font(w >= 300 ? 11.5f : 10.5f, true);
        foreach (var l in new[] { _pan, _sev, _diff }) if (!l.Font.Equals(af)) l.Font = af;
        foreach (var l in new[] { _store, _sub }) l.MaximumSize = new Size(w, 0);
    }

    private void FitMemo()
    {
        if (!_body.Visible || _body.RowStyles.Count <= _itemsRow || _amounts is null) return;
        int avail = _body.ClientSize.Height;
        // 낮은 화면(노트북 등) : 다 보이면 품목 표가 최소 높이보다 작아질 때만
        // 표에도 보이는 결과 칩·코드 줄·금액 상자를 숨겨 품목 표를 먼저 보이게
        if (!_compact)
        {
            int full = OtherRowsHeight();
            if (avail - full < ItemsMin) { _compactBelow = full + ItemsMin; SetCompact(true); }
        }
        else if (avail >= _compactBelow) SetCompact(false);
        float want = Math.Max(_compact ? 64 : ItemsMin, avail - OtherRowsHeight() - 2);
        if (Math.Abs(_body.RowStyles[_itemsRow].Height - want) > 2) _body.RowStyles[_itemsRow].Height = want;
    }

    private int OtherRowsHeight()
    {
        _body.PerformLayout();
        var heights = _body.GetRowHeights();
        int others = 0;
        for (int i = 0; i < heights.Length; i++) if (i != _itemsRow && i != _fillRow) others += heights[i];
        return others;
    }

    private void SetCompact(bool on)
    {
        _compact = on;
        _chip.Visible = _sub.Visible = !on;
    }

    private void StyleItemGrid()
    {
        // 좁은 칸에 들어가는 작은 표 : 글씨·줄 높이를 조금 작게, 줄을 골라도 색이 바뀌지 않게
        var g = _itemGrid;
        g.Font = AppStyle.Font(9.5f);
        g.ColumnFont = AppStyle.Font(9f, true);
        g.RowHeight = 30;
        g.RowHeightHeader = 30;
        g.Gap = 6;
        g.RowSelectedBg = AppStyle.CardBg;
        g.EmptyText = "";
        var R = AntdUI.ColumnAlign.Right;
        g.AddColumn("품목", 36);
        g.AddColumn("판매박사", 18, R);
        g.AddColumn("세븐", 13, R);
        g.AddColumn("차이", 33, R);
    }

    /// <summary>품목 비교 한 줄(이름, 판매박사 수량, 세븐 수량, 차이 글, 다른 줄인지, 풍선 글).</summary>
    public sealed record ItemLine(string Name, string Pan, string Sev, string Diff, bool Differs, string Tip);

    /// <summary>품목 비교 칸을 채운다. headline = 한 줄 결론(색), lines = 보여 줄 줄(보통 다른 품목만).</summary>
    public void ShowItems(string headline, Color color, IReadOnlyList<ItemLine> lines)
    {
        _itemsHead.Text = headline;
        _itemsHead.ForeColor = color;
        _itemGrid.ClearRows();
        foreach (var l in lines)
        {
            var r = _itemGrid.AddRow(l.Name, l.Pan, l.Sev, l.Diff);
            r.Tag = l;
            r.Tip = l.Tip.Length > 0 ? l.Tip : null;
            if (l.Differs) { r.Cell(3).Fore = AppStyle.CheckRedText; r.Cell(3).Bold = true; }
            else r.Fore = AppStyle.TextSecondary;
        }
        _itemGrid.Bind();
    }

    /// <summary>적던 메모를 바로 저장한다(다른 줄로 옮기기 전에도 부름).</summary>
    public void FlushMemo()
    {
        _memoTimer.Stop();
        if (_row is not { } r || _loading) return;
        var text = _memo.Text.Trim();
        if (text == r.Memo.Trim()) { if (_memoState.Text == "적는 중…") _memoState.Text = ""; return; }
        MemoChanged?.Invoke(r, text);
        _memoState.Text = $"저장했어요 ({DateTime.Now:HH:mm})";
    }

    /// <summary>고른 건을 보여 준다(null이면 안내).</summary>
    public void Show(ReconcileRow? row, string result, Color chipFore, Color chipFill, string note, bool canProcess, bool linkable, bool canInput = false)
    {
        FlushMemo();
        _row = row;
        _body.Visible = row is not null;
        _actions.Visible = row is not null;
        _empty.Visible = row is null;
        if (row is null) return;
        _loading = true;
        try
        {
            _chip.Set(result, chipFore, chipFill);
            _store.Text = string.IsNullOrEmpty(row.StoreName) ? row.StoreCode : row.StoreName;
            var dates = $"{(row.PanDate is { } p ? $"출고 {p:M/d}" : "출고 없음")} → {(row.SevDate is { } s ? $"입고 {s:M/d}" : "입고 없음")}";
            _sub.Text = $"{row.StoreCode} · {row.Kind} · {dates}";
            _pan.Text = Won(row.PanAmount);
            _sev.Text = Won(row.SevAmount);
            _diff.Text = row.Diff == 0 ? "0" : Won(row.Diff);
            _diff.ForeColor = row.Diff == 0 ? AppStyle.OkGreenText : AppStyle.CheckRedText;
            _memo.Text = row.Memo;
            _memoState.Text = "";
            _process.Visible = canProcess;
            // 내 확인건 : 처리함으로 표시할 수 있는 건(확인 필요)만
            _mine.Visible = canProcess;
            _mine.Checked = row.Mine;
            // 세븐 입고 이력 없음 + 입고 : 위 줄을 [처리함으로 표시] | [포탈에 입고 넣기] 반반으로
            _input.Visible = canInput;
            _actions.SetColumnSpan(_process, canInput ? 1 : 2);
            _process.Margin = new Padding(0, 0, canInput ? 3 : 0, 6);
            _process.Text = row.Confirmed ? "처리함 풀기" : "처리함으로 표시";
            _process.Type = row.Confirmed || canInput ? AntdUI.TTypeMini.Default : AntdUI.TTypeMini.Primary;
            _process.BorderWidth = row.Confirmed || canInput ? 1 : 0;   // 흰 버튼도 테두리가 보이게
            _link.Text = row.Status == ReconcileStatus.연결함 ? "연결 풀기" : "다른 날 건과 연결";
            _link.Enabled = linkable;
            FitWidths();
        }
        finally { _loading = false; }
        if (IsHandleCreated) BeginInvoke(FitMemo);
    }

    private static string Won(decimal? v) => v is not { } x ? "—" : (x < 0 ? "−" : "") + Math.Abs(x).ToString("N0");
}
