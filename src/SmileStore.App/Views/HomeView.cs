using SmileStore.App.Controls;
using SmileStore.App.Forms;
using SmileStore.Core.DailyClose;
using SmileStore.Core.Firebird;
using SmileStore.Core.Storage;

namespace SmileStore.App.Views;

/// <summary>
/// 홈 화면 = 달력. 날짜마다 일정산 현황(정산 완료/확인 필요/안 함)과 세무·메모 일정을 보여 주고,
/// 오른쪽에서 고른 날의 상세와 일정 입력을 제공한다(requirement 6 홈 달력·일정 관리).
/// 달력은 남는 폭을 모두 쓰고, 오른쪽 패널은 고정 폭 카드로 둔다.
/// </summary>
public sealed class HomeView : UserControl
{
    private const int RightWidth = 360;
    // 오른쪽 패널 안쪽 폭 : 세로 스크롤 막대가 생겨도 가로 스크롤이 생기지 않게 막대 폭만큼 뺀다 (2026-12-15)
    private static int RightInner => RightWidth - 44 - SystemInformation.VerticalScrollBarWidth;

    private readonly AppHost _host;
    private readonly MainForm _shell;
    private readonly CloseRepository _closeRepo;
    private readonly HomeEventRepository _eventRepo;

    private int _year;
    private int _month;
    private DateOnly _selected;

    private readonly DayCell[] _cells = new DayCell[42];
    private readonly TableLayoutPanel _calGrid = new() { Dock = DockStyle.Fill, ColumnCount = 7, RowCount = 7, Margin = new Padding(0) };
    private readonly Label _monthLabel = new() { AutoSize = false, Width = 150, Height = 36, TextAlign = ContentAlignment.MiddleCenter, Font = AppStyle.Font(13.5f, true), ForeColor = AppStyle.TextPrimary };

    // 오른쪽 패널
    private readonly Label _dayHeader = new() { AutoSize = true, Font = AppStyle.Font(14f, true), ForeColor = AppStyle.TextPrimary, Margin = new Padding(0, 0, 0, 12) };
    private readonly Pill _closePill = new() { Margin = new Padding(0, 0, 0, 6) };
    private readonly Label _closeInfo = new() { AutoSize = true, Font = AppStyle.Font(10f), ForeColor = AppStyle.TextSecondary, Margin = new Padding(0, 0, 0, 12) };
    private readonly AntdUI.Button _dayAction = AppStyle.SecondaryButton("결과 보기");   // 고른 날 일정산 조회로 이동
    private readonly Label _eventsLabel =new() { AutoSize = true, Font = AppStyle.Font(10f), ForeColor = AppStyle.TextSecondary, Margin = new Padding(0, 0, 0, 18) };
    private readonly AntdUI.Input _input = AntdKit.Input("예: 부가세 신고 서류 세무사에 보내기");
    private readonly AntdUI.Checkbox _repeat = AntdKit.Check("매달 같은 날 반복 (예: 원천세)", 9.5f);
    private readonly Dictionary<string, AntdUI.Button> _kindTabs = new();
    private string _kind = "세무";
    // 일정 목록([고치기]·[지우기])과 고치는 중 상태 (UI 점검 2026-12-15)
    private readonly FlowLayoutPanel _eventsList = new() { AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false, Margin = new Padding(0, 0, 0, 12) };
    private readonly Label _formTitle = new() { Text = "이날에 일정 넣기", AutoSize = true, Font = AppStyle.Font(10f, true), ForeColor = AppStyle.TextSecondary, Margin = new Padding(0, 0, 0, 6) };
    private readonly AntdUI.Button _saveEvent = AppStyle.PineButton("일정 저장");
    private readonly AntdUI.Button _cancelEdit = AppStyle.SecondaryButton("고치기 그만두기");
    private HomeEvent? _editing;   // 고치는 중인 일정 (null이면 새로 넣기)

    public HomeView(AppHost host, MainForm shell)
    {
        _host = host;
        _shell = shell;
        _closeRepo = new CloseRepository(host.Db);
        _eventRepo = new HomeEventRepository(host.Db);
        BackColor = AppStyle.PageBg;

        var today = DateOnly.FromDateTime(DateTime.Today);
        _year = today.Year; _month = today.Month; _selected = today;

        Build();
        Load += (_, _) => { ReloadMonth(); UpdateRight(); UpdateTodo(); UpdateDbStatus(); };
    }

    private void Build()
    {
        var root = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 3, BackColor = AppStyle.PageBg };
        _root = root;
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, RightWidth + 16));
        var top = BuildTopBar(out int topHeight);
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, topHeight));   // 제목
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 142));   // 오늘 할 일 (내용에 맞춰 FitTodoHeight에서 다시 정함)
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));    // 달력 + 오른쪽

        root.Controls.Add(top, 0, 0);
        root.SetColumnSpan(top, 2);

        var todo = BuildTodo();
        root.Controls.Add(todo, 0, 1);
        root.SetColumnSpan(todo, 2);

        root.Controls.Add(BuildCalendar(), 0, 2);
        root.Controls.Add(BuildRight(), 1, 2);
        Controls.Add(root);
    }

    // 오른쪽 위 판매박사 연결 상태 (설정만 보고, 접속은 해 보지 않음)
    private readonly Label _dbStatus = new() { AutoSize = true, Font = AppStyle.Font(10f), ForeColor = AppStyle.TextSecondary, Margin = new Padding(0), Padding = new Padding(26, 8, 14, 8) };
    private Color _dbDot = AppStyle.OkGreenText;   // 점 색 : 초록 = 준비됨 / 노랑 = 설정 필요 / 회색 = 개발 모드

    private TableLayoutPanel? _root;
    private Control? _todoGrid;

    private Control BuildTopBar(out int height)
    {
        var bar = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, Margin = new Padding(0) };
        bar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        bar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

        // 모든 화면 공통 머리 : 큰 제목 → 그 아래 한 줄 설명 (UI 점검 2026-12-15)
        var today = DateOnly.FromDateTime(DateTime.Today);
        var titleBox = AppStyle.PageHead("홈", $"오늘은 {DateText(today)}");
        titleBox.Anchor = AnchorStyles.Left;
        bar.Controls.Add(titleBox, 0, 0);
        height = Math.Max(72, titleBox.PreferredSize.Height + titleBox.Margin.Vertical);

        // 둥근 흰 알약 + 상태 점 (직접 그림)
        _dbStatus.Anchor = AnchorStyles.Right;
        _dbStatus.Paint += (_, e) =>
        {
            var g = e.Graphics;
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            using (var b = new SolidBrush(_dbDot)) g.FillEllipse(b, 12, _dbStatus.Height / 2 - 4, 8, 8);
            using var path = AppStyle.RoundedPath(new RectangleF(0.5f, 0.5f, _dbStatus.Width - 1.5f, _dbStatus.Height - 1.5f), (_dbStatus.Height - 1) / 2f);
            // 둥근 모서리 바깥은 페이지 바탕색으로 지운다(글자는 안쪽에만 있음)
            using (var outside = new Region(_dbStatus.ClientRectangle))
            using (var page = new SolidBrush(AppStyle.PageBg))
            {
                outside.Exclude(path);
                g.FillRegion(page, outside);
            }
            using var pen = new Pen(AppStyle.CardBorder);
            g.DrawPath(pen, path);
        };
        _dbStatus.BackColor = AppStyle.CardBg;
        bar.Controls.Add(_dbStatus, 1, 0);
        return bar;
    }

    // ---- 오늘 할 일 (정산 · 확인 필요 · 다가오는 일정) ----
    // 홈의 '일정산 하기' 버튼은 2026-12-06 요청으로 없앴으므로 정산 칸은 안내만 한다(일정산은 왼쪽 메뉴에서).

    private sealed class TodoCard
    {
        public required Card Card { get; init; }
        public required Label Tag { get; init; }
        public required Label Title { get; init; }
        public required Label Info { get; init; }
        public required AntdUI.Button Action { get; init; }
    }

    private TodoCard? _todoClose, _todoCheck, _todoEvent;
    private DateOnly? _todoCheckDate;   // '확인하러 가기'로 열 날짜

    private Control BuildTodo()
    {
        var grid = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 3, RowCount = 1, Margin = new Padding(0), Padding = new Padding(0, 0, 0, 16) };
        for (int i = 0; i < 3; i++) grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f / 3));
        grid.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        _todoClose = MakeTodo(gapRight: true);
        _todoCheck = MakeTodo(gapRight: true);
        _todoEvent = MakeTodo(gapRight: false);
        _todoCheck.Action.Text = "확인하러 가기";
        AppStyle.FitWidth(_todoCheck.Action, 40);
        _todoCheck.Action.Click += (_, _) => { if (_todoCheckDate is { } d) OpenResult(d); };
        grid.Controls.Add(_todoClose.Card, 0, 0);
        grid.Controls.Add(_todoCheck.Card, 1, 0);
        grid.Controls.Add(_todoEvent.Card, 2, 0);
        // 카드 폭이 바뀌면 글 줄 수가 바뀌므로 칸 높이를 다시 맞춘다 (버튼이 잘리지 않게, UI 점검 2026-12-15)
        // 크기가 바뀌는 중(배치 중)에 줄 높이를 바꾸면 WinForms가 다시 배치하지 않아 처음 켤 때 카드가 크게 남았다
        // (오른쪽 패널에 스크롤이 생김, 2026-12-15) → 배치가 끝난 뒤에 맞춘다
        _todoClose.Card.Resize += (_, _) => QueueFitTodoHeight();
        _todoGrid = grid;
        return grid;
    }

    private bool _fitQueued;

    /// <summary>배치가 끝난 뒤 FitTodoHeight (여러 번 불려도 한 번만).</summary>
    private void QueueFitTodoHeight()
    {
        if (!IsHandleCreated) { FitTodoHeight(); return; }
        if (_fitQueued) return;
        _fitQueued = true;
        BeginInvoke(() => { _fitQueued = false; FitTodoHeight(); });
    }

    /// <summary>오늘 할 일 세 카드 중 가장 긴 내용에 맞춰 줄 높이를 정한다.</summary>
    private void FitTodoHeight()
    {
        if (_root is null || _todoGrid is null || _todoClose is null || _todoCheck is null || _todoEvent is null) return;
        int need = 0;
        foreach (var t in new[] { _todoClose, _todoCheck, _todoEvent })
        {
            if (t.Card.Controls.Count == 0) continue;
            var flow = t.Card.Controls[0];
            int w = Math.Max(100, t.Card.Width - t.Card.Padding.Horizontal - 4);
            t.Title.MaximumSize = new Size(w, 0);
            t.Info.MaximumSize = new Size(w, 0);
            // 숨긴 컨트롤은 셈에서 빠지도록 하나씩 더한다(아직 화면에 안 붙은 때도 같은 값)
            int h = 0;
            foreach (Control c in flow.Controls)
            {
                bool shown = c == t.Action ? _actionShown.Contains(t.Action) : c != t.Info || t.Info.Text.Length > 0;
                if (!shown) continue;
                h += (c is AntdUI.Button ? c.Height : c.GetPreferredSize(new Size(w, 0)).Height) + c.Margin.Vertical;
            }
            need = Math.Max(need, h + t.Card.Padding.Vertical + 4);
        }
        int rowH = Math.Max(120, need + _todoGrid.Padding.Vertical);
        if (Math.Abs(_root.RowStyles[1].Height - rowH) > 1)
        {
            _root.RowStyles[1] = new RowStyle(SizeType.Absolute, rowH);
            _root.PerformLayout();
        }
    }

    private readonly HashSet<Control> _actionShown = new();   // 버튼을 보여야 하는 카드(Visible은 부모가 숨겨져 있으면 false라 따로 기억)

    private static TodoCard MakeTodo(bool gapRight)
    {
        var card = new Card { Dock = DockStyle.Fill, Margin = new Padding(0, 0, gapRight ? 14 : 0, 0), Padding = new Padding(18, 14, 18, 12) };
        var flow = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, Margin = new Padding(0) };
        var tag = new Label { AutoSize = true, Font = AppStyle.Font(10f, true), Margin = new Padding(0, 0, 0, 4) };
        var title = new Label { AutoSize = true, Font = AppStyle.Font(12f, true), ForeColor = AppStyle.TextPrimary, Margin = new Padding(0, 0, 0, 4) };
        var info = new Label { AutoSize = true, Font = AppStyle.Font(10f), ForeColor = AppStyle.TextSecondary, Margin = new Padding(0, 0, 0, 8) };
        var action = AppStyle.SecondaryButton("");
        action.Height = AppStyle.BtnNormal; action.Margin = new Padding(0); action.Visible = false;
        flow.Controls.Add(tag); flow.Controls.Add(title); flow.Controls.Add(info); flow.Controls.Add(action);
        // 카드 폭에 맞춰 글자를 줄바꿈
        flow.Resize += (_, _) =>
        {
            var w = Math.Max(100, flow.ClientSize.Width - 4);
            title.MaximumSize = new Size(w, 0);
            info.MaximumSize = new Size(w, 0);
        };
        card.Controls.Add(flow);
        return new TodoCard { Card = card, Tag = tag, Title = title, Info = info, Action = action };
    }

    private static void SetTodo(TodoCard t, string tag, Color tagColor, string title, string info, Color fill, Color edge)
    {
        t.Tag.Text = tag; t.Tag.ForeColor = tagColor;
        t.Title.Text = title;
        t.Info.Text = info;
        t.Info.Visible = info.Length > 0;
        t.Card.FillColor = fill; t.Card.EdgeColor = edge;
        t.Card.Invalidate(true);
    }

    private void UpdateTodo()
    {
        if (_todoClose is null || _todoCheck is null || _todoEvent is null) return;
        var today = DateOnly.FromDateTime(DateTime.Today);

        // 1) 어제 정산
        var yesterday = today.AddDays(-1);
        bool closed = _closeRepo.GetMonthStatuses(yesterday.Year, yesterday.Month).ContainsKey(yesterday);
        if (closed)
            SetTodo(_todoClose, "일정산", AppStyle.OkGreenText, $"어제({ShortDate(yesterday)}) 일정산을 마쳤어요", "",
                AppStyle.CardBg, AppStyle.CardBorder);
        else
            SetTodo(_todoClose, "오늘 할 일", AppStyle.Attn, $"어제({ShortDate(yesterday)}) 일정산을 아직 안 했어요",
                "왼쪽 메뉴 '일정산 수행'에서 할 수 있어요. 전표가 없는 날(휴일)이면 괜찮아요.", AppStyle.AttnBg, AppStyle.AttnBorder);

        // 2) 이번 달 확인 필요 (아직 처리하지 않은 확인 필요 건만 셈, 메모는 관계없음 — 달력·결과 화면과 같은 규칙)
        var month = _closeRepo.GetMonthStatuses(today.Year, today.Month);
        var checkDays = month.Where(kv => kv.Value.CheckCount > 0).OrderBy(kv => kv.Key).ToList();
        if (checkDays.Count > 0)
        {
            int total = checkDays.Sum(kv => kv.Value.CheckCount);
            _todoCheckDate = checkDays[^1].Key;
            SetTodo(_todoCheck, "확인 필요", AppStyle.CheckRedText, $"이번 달 {checkDays.Count}일치, 확인 필요 {total}건",
                $"가장 최근 기준 출고일 : {ShortDate(_todoCheckDate.Value)}", AppStyle.CardBg, AppStyle.CardBorder);
            _todoCheck.Action.Visible = true;
            _actionShown.Add(_todoCheck.Action);
        }
        else
        {
            _todoCheckDate = null;
            SetTodo(_todoCheck, "확인 필요", AppStyle.OkGreenText, "이번 달 확인 필요한 건이 없어요", "", AppStyle.CardBg, AppStyle.CardBorder);
            _todoCheck.Action.Visible = false;
            _actionShown.Remove(_todoCheck.Action);
        }

        // 3) 다가오는 일정(오늘부터 2주). 세무 일정이 오늘·내일이면 노랗게 알림(요구사항 6.4)
        var next = UpcomingEvent(today, 14);
        if (next is null)
        {
            SetTodo(_todoEvent, "다가오는 일정", AppStyle.Info, "2주 안에 등록된 일정이 없어요", "", AppStyle.CardBg, AppStyle.CardBorder);
        }
        else
        {
            bool soonTax = next.Kind == "세무" && next.Date <= today.AddDays(1);
            var when = next.Date == today ? "오늘" : next.Date == today.AddDays(1) ? "내일" : DateText(next.Date);
            SetTodo(_todoEvent, soonTax ? $"{(next.Date == today ? "오늘" : "내일")} 세무 일정" : "다가오는 일정",
                soonTax ? AppStyle.Attn : AppStyle.Info,
                $"{when} · {next.Kind}", next.Content,
                soonTax ? AppStyle.AttnBg : AppStyle.CardBg, soonTax ? AppStyle.AttnBorder : AppStyle.CardBorder);
        }
        FitTodoHeight();
    }

    /// <summary>오늘부터 days일 안의 가장 가까운 일정(세무를 먼저).</summary>
    private HomeEvent? UpcomingEvent(DateOnly from, int days)
    {
        var to = from.AddDays(days);
        var all = new List<HomeEvent>();
        for (var m = new DateOnly(from.Year, from.Month, 1); m <= to; m = m.AddMonths(1))
            foreach (var (d, list) in _eventRepo.GetForMonth(m.Year, m.Month))
                if (d >= from && d <= to) all.AddRange(list);
        return all.OrderBy(e => e.Date).ThenBy(e => e.Kind == "세무" ? 0 : 1).FirstOrDefault();
    }

    /// <summary>
    /// 판매박사 연결 표시 (2026-12-15) : 서버에서 바로 읽음(초록) / 서버 설정 필요(노랑) / 개발 모드 파일(회색). 접속은 해 보지 않음.
    /// 비상(이 PC 자료로 계속)은 작업 하나 동안만이라 여기에는 나오지 않는다.
    /// </summary>
    private void UpdateDbStatus()
    {
        try
        {
            if (_host.UsesDevFile)
            {
                _dbDot = AppStyle.Faint;
                _dbStatus.Text = "판매박사 연결 : 개발 모드 (db 폴더 파일)";
            }
            else if (PanmaeAccess.ServerSetupProblem(_host.PanmaeServerFromSettings()) is not null)
            {
                _dbDot = Color.FromArgb(0xD4, 0xA0, 0x17);
                _dbStatus.Text = "판매박사 연결 : 설정이 필요해요 (설정 화면)";
            }
            else
            {
                _dbDot = AppStyle.OkGreenText;
                _dbStatus.Text = "판매박사 연결 : 메인 PC에서 바로 읽어요";
            }
        }
        catch (Exception ex)
        {
            _host.Log.Error("홈 판매박사 연결 표시", ex);
            _dbDot = Color.FromArgb(0xD4, 0xA0, 0x17);
            _dbStatus.Text = "판매박사 연결 : 확인하지 못했어요";
        }
        _dbStatus.Invalidate();
    }

    private static string ShortDate(DateOnly d) => $"{d.Month}월 {d.Day}일";

    private Control BuildCalendar()
    {
        var card = new Card { Dock = DockStyle.Fill, Margin = new Padding(0, 0, 16, 0), Padding = new Padding(18, 14, 18, 18) };

        // 헤더: 이전/월/다음/오늘 + 범례
        var header = new TableLayoutPanel { Dock = DockStyle.Top, Height = 48, ColumnCount = 2, RowCount = 1, Margin = new Padding(0) };
        header.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));

        var navFlow = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.LeftToRight, WrapContents = false, Anchor = AnchorStyles.Left, Margin = new Padding(0) };
        var prev = IconButton(0xE76B); prev.Click += (_, _) => ShiftMonth(-1);
        var next = IconButton(0xE76C); next.Click += (_, _) => ShiftMonth(1);
        _monthLabel.Margin = new Padding(4, 0, 4, 0);
        var today = AppStyle.SecondaryButton("오늘"); today.Width = 64; today.Height = 34; today.Margin = new Padding(12, 1, 0, 0);
        today.Click += (_, _) => GoToday();
        navFlow.Controls.Add(prev); navFlow.Controls.Add(_monthLabel); navFlow.Controls.Add(next); navFlow.Controls.Add(today);
        header.Controls.Add(navFlow, 0, 0);
        header.Controls.Add(BuildLegend(), 1, 0);

        // 요일 머리 + 6주
        var grid = _calGrid;
        for (int c = 0; c < 7; c++) grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f / 7));
        grid.RowStyles.Add(new RowStyle(SizeType.Absolute, 34));
        for (int r = 0; r < 6; r++) grid.RowStyles.Add(new RowStyle(SizeType.Percent, 100f / 6));

        string[] dows = ["일", "월", "화", "수", "목", "금", "토"];
        for (int c = 0; c < 7; c++)
        {
            var color = c == 0 ? AppStyle.Problem : c == 6 ? Color.FromArgb(0x2B, 0x6C, 0xB0) : AppStyle.Faint;
            grid.Controls.Add(new Label { Text = dows[c], Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft, Padding = new Padding(14, 0, 0, 0), Font = AppStyle.Font(9.5f, true), ForeColor = color, Margin = new Padding(0) }, c, 0);
        }
        for (int i = 0; i < 42; i++)
        {
            var cell = new DayCell { Dock = DockStyle.Fill, Margin = new Padding(0) };
            cell.Picked += (s, _) => OnPickDay(((DayCell)s!).Date);
            cell.CheckClicked += (s, _) => OpenResult(((DayCell)s!).Date);
            _cells[i] = cell;
            grid.Controls.Add(cell, i % 7, 1 + i / 7);
        }

        // 달력 바깥 테두리(위·왼쪽) — 칸은 오른쪽·아래 선만 그리므로 여기서 닫는다
        var frame = new Panel { Dock = DockStyle.Fill, Padding = new Padding(1, 1, 0, 0), BackColor = Color.FromArgb(0xEC, 0xEE, 0xF1), Margin = new Padding(0) };
        grid.BackColor = Color.White;
        frame.Controls.Add(grid);

        card.Controls.Add(frame);
        card.Controls.Add(new Panel { Dock = DockStyle.Top, Height = 8 }); // 헤더와 달력 사이 간격
        card.Controls.Add(header);
        return card;
    }

    private static AntdUI.Button IconButton(int codePoint)
    {
        var b = AppStyle.SecondaryButton(((char)codePoint).ToString());
        b.Width = 36; b.Height = 34; b.Font = AppStyle.IconFont(10f); b.Margin = new Padding(0, 1, 0, 0);
        return b;
    }

    /// <summary>범례: 달력 칸과 같은 모양(배지·점)을 작게 보여 준다.</summary>
    private static Control BuildLegend()
    {
        var flow = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.LeftToRight, WrapContents = false, Anchor = AnchorStyles.Right, Margin = new Padding(0) };
        // 작은 색 네모(일정은 동그라미) + 글자
        void Item(string text, Color color, bool round = false)
        {
            var l = new Label { Text = text, AutoSize = true, Font = AppStyle.Font(9.5f), ForeColor = AppStyle.SidebarText, Margin = new Padding(14, 8, 0, 0), Padding = new Padding(16, 0, 0, 0) };
            l.Paint += (_, e) =>
            {
                e.Graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                using var b = new SolidBrush(color);
                var r = new RectangleF(1, l.Height / 2f - 5, 10, 10);
                if (round) e.Graphics.FillEllipse(b, r);
                else using (var p = AppStyle.RoundedPath(r, 3)) e.Graphics.FillPath(b, p);
            };
            flow.Controls.Add(l);
        }
        Item("정산 완료", AppStyle.OkGreenText);
        Item("확인 필요", AppStyle.Problem);
        Item("정산 안 함", Color.FromArgb(0xD4, 0xA0, 0x17));
        Item("세무 일정", AppStyle.Info, round: true);
        return flow;
    }

    private Control BuildRight()
    {
        var card = new Card { Dock = DockStyle.Fill, Margin = new Padding(0), Padding = new Padding(22, 20, 22, 20) };
        var panel = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoScroll = true };
        int inner = RightInner;

        panel.Controls.Add(_dayHeader);

        panel.Controls.Add(SectionTitle("일정산"));
        panel.Controls.Add(_closePill);
        _closePill.Click += (_, _) => { if (_pillOpensExcel) OpenResult(_selected); };
        _closeInfo.MaximumSize = new Size(inner, 0);
        panel.Controls.Add(_closeInfo);
        _dayAction.Height = AppStyle.BtnNormal; _dayAction.Margin = new Padding(0, 0, 0, 18); _dayAction.Visible = false;
        _dayAction.Click += (_, _) => OpenResult(_selected);
        panel.Controls.Add(_dayAction);

        panel.Controls.Add(SectionTitle("이날 일정"));
        _eventsLabel.MaximumSize = new Size(inner, 0);
        panel.Controls.Add(_eventsLabel);
        // 일정마다 [고치기] [지우기] (UI 점검 2026-12-15)
        _eventsList.MaximumSize = new Size(inner, 0);
        panel.Controls.Add(_eventsList);

        panel.Controls.Add(new Panel { Width = inner, Height = 1, BackColor = AppStyle.CardBorder, Margin = new Padding(0, 0, 0, 16) });

        // 입력 폼
        panel.Controls.Add(_formTitle);
        var tabs = new TableLayoutPanel { Width = inner, Height = 36, ColumnCount = 3, RowCount = 1, Margin = new Padding(0, 0, 0, 12) };
        for (int i = 0; i < 3; i++) tabs.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f / 3));
        int col = 0;
        foreach (var k in new[] { "세무", "메모", "기타" }) tabs.Controls.Add(KindTab(k), col++, 0);
        panel.Controls.Add(tabs);

        var inputBox = _input; inputBox.Width = inner; inputBox.Margin = new Padding(0, 0, 0, 10);
        panel.Controls.Add(inputBox);

        _repeat.Margin = new Padding(0, 0, 0, 14);
        panel.Controls.Add(_repeat);

        var save = _saveEvent;
        save.AutoSize = false; save.Width = inner; save.Height = AppStyle.BtnBig; save.Font = AppStyle.Font(11f, true); save.Margin = new Padding(0, 0, 0, 10);
        save.Click += OnSaveEvent;
        panel.Controls.Add(save);

        _cancelEdit.AutoSize = false; _cancelEdit.Width = inner; _cancelEdit.Height = AppStyle.BtnNormal; _cancelEdit.Margin = new Padding(0, 0, 0, 10); _cancelEdit.Visible = false;
        _cancelEdit.Click += (_, _) => EndEdit();
        panel.Controls.Add(_cancelEdit);

        panel.Controls.Add(new Label { Text = "세무 일정은 하루 전과 당일에 홈 화면 맨 위에 알려 드려요.", AutoSize = true, MaximumSize = new Size(inner, 0), Font = AppStyle.Font(10f), ForeColor = AppStyle.Faint, Margin = new Padding(0) });

        card.Controls.Add(panel);
        return card;
    }

    private static Label SectionTitle(string text) =>
        new() { Text = text, AutoSize = true, Font = AppStyle.Font(10f, true), ForeColor = AppStyle.TextSecondary, Margin = new Padding(0, 0, 0, 6) };

    private AntdUI.Button KindTab(string kind)
    {
        var b = AppStyle.SecondaryButton(kind);
        b.Dock = DockStyle.Fill; b.Margin = new Padding(0, 0, kind == "기타" ? 0 : 6, 0);
        b.Click += (_, _) => { _kind = kind; UpdateKindTabs(); };
        _kindTabs[kind] = b;
        return b;
    }

    private void UpdateKindTabs()
    {
        foreach (var (k, b) in _kindTabs) AppStyle.SetToggle(b, k == _kind);
    }

    private void ShiftMonth(int delta)
    {
        var d = new DateOnly(_year, _month, 1).AddMonths(delta);
        _year = d.Year; _month = d.Month;
        ReloadMonth();
    }

    private void GoToday()
    {
        var t = DateOnly.FromDateTime(DateTime.Today);
        if (t != _selected) EndEdit();
        _year = t.Year; _month = t.Month; _selected = t;
        ReloadMonth(); UpdateRight();
    }

    private void OnPickDay(DateOnly date)
    {
        if (date != _selected) EndEdit();   // 다른 날을 고르면 고치기는 그만둔다
        _selected = date;
        if (date.Year != _year || date.Month != _month) { _year = date.Year; _month = date.Month; ReloadMonth(); }
        else { foreach (var c in _cells) { c.IsSelected = c.InMonth && c.Date == _selected; c.Invalidate(); } }
        UpdateRight();
    }

    private void ReloadMonth()
    {
        _monthLabel.Text = $"{_year}년 {_month}월";
        var closes = _closeRepo.GetMonthStatuses(_year, _month);
        var events = _eventRepo.GetForMonth(_year, _month);
        var today = DateOnly.FromDateTime(DateTime.Today);

        var first = new DateOnly(_year, _month, 1);
        var start = first.AddDays(-(int)first.DayOfWeek);
        // 그달에 필요한 주(5주 또는 6주)만 보여 준다
        int weeks = ((int)first.DayOfWeek + DateTime.DaysInMonth(_year, _month) + 6) / 7;
        _calGrid.SuspendLayout();
        for (int r = 0; r < 6; r++)
            _calGrid.RowStyles[1 + r] = r < weeks ? new RowStyle(SizeType.Percent, 100f / weeks) : new RowStyle(SizeType.Absolute, 0);
        for (int i = 0; i < 42; i++) _cells[i].Visible = i / 7 < weeks;
        _calGrid.ResumeLayout();
        for (int i = 0; i < 42; i++)
        {
            var date = start.AddDays(i);
            var cell = _cells[i];
            cell.Date = date;
            cell.InMonth = date.Month == _month && date.Year == _year;
            cell.IsToday = date == today;
            cell.IsSelected = cell.InMonth && date == _selected;
            cell.Close = closes.TryGetValue(date, out var st) ? st : null;
            cell.Settleable = cell.InMonth && cell.Close is null && ShowsNotSettled(date, today);
            cell.DayEvents = events.TryGetValue(date, out var list) ? list : [];
            cell.Invalidate();
        }
        UpdateKindTabs();
    }

    /// <summary>'정산 안 함'으로 알리는 날 : 어제부터 열흘 전까지 (달력 칸과 오른쪽 패널이 같은 규칙).</summary>
    private static bool ShowsNotSettled(DateOnly date, DateOnly today) => date < today && date >= today.AddDays(-10);

    private bool _pillOpensExcel; // 오른쪽 '확인 필요' 표시를 누르면 그 날짜 일정산 조회 화면으로 이동

    /// <summary>그 날짜의 일정산 조회 화면으로 이동한다.</summary>
    private void OpenResult(DateOnly date)
    {
        // 결과가 없는 날은 조회 화면이 쉬운 안내를 보여 준다
        _host.Log.Info($"홈 달력에서 확인 필요 클릭 → 일정산 조회 {date:yyyy-MM-dd}");
        Ui.RunSafe(this, _host.Log, "일정산 조회 열기", () => _shell.ShowDailyCloseLookup(date));
    }

    private void UpdateRight()
    {
        var today = DateOnly.FromDateTime(DateTime.Today);
        _dayHeader.Text = _selected == today ? $"{DateText(_selected)} · 오늘" : DateText(_selected);

        var st = _closeRepo.GetMonthStatuses(_selected.Year, _selected.Month).TryGetValue(_selected, out var s) ? (CloseRepository.CloseStatus?)s : null;
        bool pillOpens = false;
        if (st is { } v)
        {
            if (v.CheckCount > 0)
            {
                _closePill.Set($"확인 필요 {v.CheckCount}건  ›", AppStyle.CheckRedText, AppStyle.CheckRedBg);
                _closeInfo.Text = $"이 날짜 {v.Total}건 중 아직 처리하지 않은 확인 필요 건이 {v.CheckCount}건 있어요.\n‘확인 필요’를 누르면 이 날짜 일정산 결과를 볼 수 있어요.";
                pillOpens = true;
            }
            else
            {
                _closePill.Set("정산 완료", AppStyle.OkGreenText, AppStyle.OkGreenBg);
                _closeInfo.Text = (v.Total > 0 ? $"이 날짜 {v.Total}건, 확인 필요한 건이 없어요." : "정산 완료 · 확인 필요한 건이 없어요.");
            }
        }
        else if (_selected >= today)
        {
            _closePill.Set("아직 아님", AppStyle.Faint, AppStyle.Subtle);
            _closeInfo.Text = "이 날 출고분은 다음 날 정산부터 포함돼요.";
        }
        else if (ShowsNotSettled(_selected, today))
        {
            _closePill.Set("정산 안 함", AppStyle.Attn, AppStyle.AttnBadgeBg);
            _closeInfo.Text = "이 날을 기준 출고일로 한 정산 결과가 없어요. 전표가 없는 날(휴일)이면 괜찮아요.";
        }
        else
        {
            // 달력과 같은 규칙 : 열흘보다 지난 날은 '정산 안 함'으로 알리지 않는다
            _closePill.Set("정산 기록 없음", AppStyle.Faint, AppStyle.Subtle);
            _closeInfo.Text = "이 날을 기준 출고일로 한 정산 결과가 없어요.";
        }
        _pillOpensExcel = pillOpens;
        _closePill.Cursor = pillOpens ? Cursors.Hand : Cursors.Default;

        // 정산한 날은 조회 화면으로 가는 버튼(확인 필요면 '결과 보고 확인하기')
        _dayAction.Visible = st is not null;
        _dayAction.Text = pillOpens ? "결과 보고 확인하기" : "결과 보기";
        AppStyle.FitWidth(_dayAction, 40);

        var evs = _eventRepo.GetForDate(_selected);
        _eventsLabel.Text = "등록된 일정이 없어요.";
        _eventsLabel.ForeColor = AppStyle.Faint;
        _eventsLabel.Visible = evs.Count == 0;
        FillEventList(evs);
    }

    /// <summary>고른 날 일정마다 글 + [고치기] [지우기] 줄을 만든다.</summary>
    private void FillEventList(IReadOnlyList<HomeEvent> evs)
    {
        int inner = RightInner;
        _eventsList.SuspendLayout();
        foreach (Control c in _eventsList.Controls.Cast<Control>().ToList()) { _eventsList.Controls.Remove(c); c.Dispose(); }
        foreach (var ev in evs)
        {
            var item = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false, Margin = new Padding(0, 0, 0, 10) };
            item.Controls.Add(new Label
            {
                Text = $"·  [{ev.Kind}] {ev.Content}" + (ev.RepeatMonthly ? " (매달)" : ""),
                AutoSize = true, MaximumSize = new Size(inner, 0), Font = AppStyle.Font(10.5f),
                ForeColor = _editing?.Id == ev.Id ? AppStyle.Pine : AppStyle.TextPrimary, Margin = new Padding(0, 0, 0, 4),
            });
            var buttons = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.LeftToRight, WrapContents = false, Margin = new Padding(12, 0, 0, 0) };
            var edit = AppStyle.SecondaryButton("고치기");
            edit.Height = AppStyle.BtnNormal; AppStyle.FitWidth(edit, 32, 76); edit.Margin = new Padding(0, 0, 6, 0);
            var target = ev;
            edit.Click += (_, _) => BeginInvoke(() => BeginEdit(target));   // 버튼 클릭이 끝난 뒤 목록을 다시 만든다
            var del = AppStyle.SecondaryButton("지우기");
            del.Height = AppStyle.BtnNormal; AppStyle.FitWidth(del, 32, 76); del.Margin = new Padding(0);
            del.ForeColor = AppStyle.CheckRedText;
            del.Click += (_, _) => BeginInvoke(() => DeleteEvent(target));
            buttons.Controls.Add(edit);
            buttons.Controls.Add(del);
            item.Controls.Add(buttons);
            _eventsList.Controls.Add(item);
        }
        _eventsList.Visible = evs.Count > 0;
        _eventsList.ResumeLayout();
    }

    /// <summary>일정을 아래 입력칸에 불러와 고친다(저장하면 그 일정이 바뀜).</summary>
    private void BeginEdit(HomeEvent ev)
    {
        _editing = ev;
        _kind = ev.Kind is "세무" or "메모" or "기타" ? ev.Kind : "기타";
        UpdateKindTabs();
        _input.Text = ev.Content;
        _repeat.Checked = ev.RepeatMonthly;
        _formTitle.Text = "일정 고치기";
        _formTitle.ForeColor = AppStyle.Pine;
        _saveEvent.Text = "고친 내용 저장";
        _cancelEdit.Visible = true;
        _input.Focus();
        UpdateRight();
    }

    private void EndEdit()
    {
        bool was = _editing is not null;
        _editing = null;
        _formTitle.Text = "이날에 일정 넣기";
        _formTitle.ForeColor = AppStyle.TextSecondary;
        _saveEvent.Text = "일정 저장";
        _cancelEdit.Visible = false;
        if (was) { _input.Clear(); _repeat.Checked = false; UpdateRight(); }
    }

    private void DeleteEvent(HomeEvent ev)
    {
        var msg = $"이 일정을 지울까요?\n[{ev.Kind}] {ev.Content}"
                  + (ev.RepeatMonthly ? "\n매달 반복 일정이라 모든 달에서 지워져요." : "");
        if (!Ui.ConfirmDanger(this, "일정 지우기", msg, "지우기")) return;
        Ui.RunSafe(this, _host.Log, "일정 지우기", () =>
        {
            _eventRepo.Delete(ev.Id);
            _host.Log.Info($"홈 일정 지움 #{ev.Id}: [{ev.Kind}]{(ev.RepeatMonthly ? " 매달 반복" : "")} {ev.Content}");
            if (_editing?.Id == ev.Id) EndEdit();
            ReloadMonth(); UpdateRight(); UpdateTodo();
        });
    }

    private void OnSaveEvent(object? sender, EventArgs e)
    {
        var content = _input.Text.Trim();
        if (content.Length == 0) { Ui.Warn(this, "일정 내용을 입력해 주세요."); return; }
        Ui.RunSafe(this, _host.Log, "일정 저장", () =>
        {
            if (_editing is { } ev)
            {
                _eventRepo.Update(ev.Id, _kind, content, _repeat.Checked);
                _host.Log.Info($"홈 일정 고침 #{ev.Id}: [{ev.Kind}] {ev.Content} → [{_kind}]{(_repeat.Checked ? " 매달 반복" : "")} {content}");
                EndEdit();
            }
            else
            {
                var id = _eventRepo.Add(_selected, _kind, content, _repeat.Checked);
                _host.Log.Info($"홈 일정 추가 #{id}: {_selected:yyyy-MM-dd} [{_kind}]{(_repeat.Checked ? " 매달 반복" : "")} {content}");
                _input.Clear(); _repeat.Checked = false;
            }
            ReloadMonth(); UpdateRight(); UpdateTodo();
        });
    }

    /// <summary>셸이 홈으로 올 때마다 다시 그린다.</summary>
    public override void Refresh()
    {
        base.Refresh();
        ReloadMonth();
        UpdateRight();
        UpdateTodo();
        UpdateDbStatus();
    }

    private static string DateText(DateOnly d)
    {
        var dow = d.DayOfWeek switch
        {
            DayOfWeek.Monday => "월", DayOfWeek.Tuesday => "화", DayOfWeek.Wednesday => "수",
            DayOfWeek.Thursday => "목", DayOfWeek.Friday => "금", DayOfWeek.Saturday => "토", _ => "일",
        };
        return $"{d.Month}월 {d.Day}일 ({dow})";
    }
}
