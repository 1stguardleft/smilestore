using SmileStore.App.Controls;
using SmileStore.App.Forms;
using SmileStore.Core.DailyClose;
using SmileStore.Core.Storage;

namespace SmileStore.App.Views;

/// <summary>
/// 홈 화면 = 달력. 날짜마다 일정산 현황(정산 끝/확인 필요/안 함)과 세무·메모 일정을 보여 주고,
/// 오른쪽에서 고른 날의 상세와 일정 입력을 제공한다(requirement 6 홈 달력·일정 관리).
/// </summary>
public sealed class HomeView : UserControl
{
    private readonly AppHost _host;
    private readonly MainForm _shell;
    private readonly CloseRepository _closeRepo;
    private readonly HomeEventRepository _eventRepo;

    private int _year;
    private int _month;
    private DateOnly _selected;

    private readonly DayCell[] _cells = new DayCell[42];
    private readonly Label _monthLabel = new() { AutoSize = false, Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleCenter, Font = AppStyle.Font(14f, true), ForeColor = AppStyle.TextPrimary };

    // 오른쪽 패널
    private readonly Label _dayHeader = new() { AutoSize = true, Font = AppStyle.Font(13f, true), ForeColor = AppStyle.TextPrimary, Margin = new Padding(0, 0, 0, 8) };
    private readonly Label _closeInfo = new() { AutoSize = false, Width = 320, Height = 40, Font = AppStyle.Font(10f), ForeColor = AppStyle.TextSecondary };
    private readonly Label _eventsLabel = new() { AutoSize = false, Width = 320, Height = 54, Font = AppStyle.Font(10f), ForeColor = AppStyle.TextSecondary };
    private readonly TextBox _input = new() { Width = 320, Font = AppStyle.Body(), PlaceholderText = "예: 부가세 신고 서류 세무사에 보내기" };
    private readonly CheckBox _repeat = new() { Text = "매달 같은 날 반복 (예: 원천세)", AutoSize = true, Font = AppStyle.Font(9.5f), ForeColor = AppStyle.TextSecondary };
    private readonly Dictionary<string, Button> _kindTabs = new();
    private string _kind = "세무";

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
        Load += (_, _) => { ReloadMonth(); UpdateRight(); };
    }

    private void Build()
    {
        var root = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 2, BackColor = AppStyle.PageBg };
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 70));
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 30));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 74));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        var top = BuildTopBar();
        root.Controls.Add(top, 0, 0);
        root.SetColumnSpan(top, 2);

        root.Controls.Add(BuildCalendar(), 0, 1);
        root.Controls.Add(BuildRight(), 1, 1);
        Controls.Add(root);
    }

    private Control BuildTopBar()
    {
        var bar = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.LeftToRight, WrapContents = false };

        var titleBox = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false, Margin = new Padding(2, 4, 0, 0) };
        var today = DateOnly.FromDateTime(DateTime.Today);
        titleBox.Controls.Add(new Label { Text = $"오늘은 {DateText(today)}", AutoSize = true, Font = AppStyle.Body(), ForeColor = AppStyle.TextSecondary, Margin = new Padding(0, 0, 0, 2) });
        titleBox.Controls.Add(new Label { Text = "달력", AutoSize = true, Font = AppStyle.PageTitle(), ForeColor = AppStyle.TextPrimary, Margin = new Padding(0) });
        bar.Controls.Add(titleBox);

        bar.Controls.Add(new Panel { Width = 300, Height = 2 }); // 스페이서

        var y = today.AddDays(-1);
        var run = AppStyle.PineButton($"▶  어제({y.Month}월 {y.Day}일) 일정산 하기");
        run.AutoSize = false; run.Width = 352; run.Height = 44; run.Font = AppStyle.Font(11.5f, true); run.Margin = new Padding(0, 10, 0, 0);
        run.Click += (_, _) => _shell.NavigateTo(NavKey.DailyClose);
        bar.Controls.Add(run);
        return bar;
    }

    private Control BuildCalendar()
    {
        var card = new Card { Dock = DockStyle.Fill, Margin = new Padding(0, 0, 14, 0), Padding = new Padding(16, 14, 16, 16) };

        // 헤더: 이전/월/다음/오늘 + 범례
        var header = new Panel { Dock = DockStyle.Top, Height = 40 };
        var navFlow = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.LeftToRight, WrapContents = false };
        var prev = AppStyle.SecondaryButton(((char)0xE76B).ToString()); prev.Width = 42; prev.Height = 32; prev.Font = AppStyle.IconFont(11f); prev.Margin = new Padding(0, 0, 6, 0);
        prev.Click += (_, _) => ShiftMonth(-1);
        _monthLabel.AutoSize = false; _monthLabel.Dock = DockStyle.None; _monthLabel.Width = 150; _monthLabel.Height = 32; _monthLabel.Font = AppStyle.Font(13f, true); _monthLabel.TextAlign = ContentAlignment.MiddleCenter;
        var next = AppStyle.SecondaryButton(((char)0xE76C).ToString()); next.Width = 42; next.Height = 32; next.Font = AppStyle.IconFont(11f); next.Margin = new Padding(6, 0, 10, 0);
        next.Click += (_, _) => ShiftMonth(1);
        var today = AppStyle.SecondaryButton("오늘"); today.Width = 90; today.Height = 32; today.Margin = new Padding(0, 0, 0, 0);
        today.Click += (_, _) => GoToday();
        navFlow.Controls.Add(prev); navFlow.Controls.Add(_monthLabel); navFlow.Controls.Add(next); navFlow.Controls.Add(today);
        navFlow.Location = new Point(0, 2);

        var legend = new Label
        {
            AutoSize = false, Dock = DockStyle.Right, Width = 420, TextAlign = ContentAlignment.MiddleRight,
            Font = AppStyle.Font(9f), ForeColor = AppStyle.TextSecondary,
            Text = "●정산 끝   ●확인 필요   ○아직 안 함   ■세무 일정",
        };
        header.Controls.Add(legend);
        header.Controls.Add(navFlow);

        // 그리드 7x7
        var grid = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 7, RowCount = 7, Margin = new Padding(0, 8, 0, 0) };
        for (int c = 0; c < 7; c++) grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f / 7));
        grid.RowStyles.Add(new RowStyle(SizeType.Absolute, 26));
        for (int r = 0; r < 6; r++) grid.RowStyles.Add(new RowStyle(SizeType.Percent, 100f / 6));

        string[] dows = ["일", "월", "화", "수", "목", "금", "토"];
        for (int c = 0; c < 7; c++)
        {
            var color = c == 0 ? AppStyle.Problem : c == 6 ? Color.FromArgb(0x2B, 0x6C, 0xB0) : AppStyle.TextSecondary;
            grid.Controls.Add(new Label { Text = dows[c], Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleCenter, Font = AppStyle.Font(9.5f, true), ForeColor = color }, c, 0);
        }
        for (int i = 0; i < 42; i++)
        {
            var cell = new DayCell { Dock = DockStyle.Fill, Margin = new Padding(0) };
            cell.Picked += (s, _) => OnPickDay(((DayCell)s!).Date);
            _cells[i] = cell;
            grid.Controls.Add(cell, i % 7, 1 + i / 7);
        }

        card.Controls.Add(grid);
        card.Controls.Add(header);
        return card;
    }

    private Control BuildRight()
    {
        var panel = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoScroll = true, Padding = new Padding(2, 0, 2, 0) };

        panel.Controls.Add(_dayHeader);

        var closeCard = new Card { Width = 338, Height = 76, Margin = new Padding(0, 0, 0, 10), Padding = new Padding(14, 10, 12, 10) };
        var cf = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false };
        cf.Controls.Add(new Label { Text = "일정산", AutoSize = true, Font = AppStyle.Font(10.5f, true), ForeColor = AppStyle.TextPrimary, Margin = new Padding(0, 0, 0, 3) });
        cf.Controls.Add(_closeInfo);
        closeCard.Controls.Add(cf);
        panel.Controls.Add(closeCard);

        panel.Controls.Add(new Label { Text = "이날 일정", AutoSize = true, Font = AppStyle.Font(10.5f, true), ForeColor = AppStyle.TextPrimary, Margin = new Padding(2, 0, 0, 4) });
        panel.Controls.Add(_eventsLabel);

        // 입력 폼
        panel.Controls.Add(new Label { Text = "이날에 일정 넣기", AutoSize = true, Font = AppStyle.Font(11f, true), ForeColor = AppStyle.TextPrimary, Margin = new Padding(2, 10, 0, 6) });
        var tabs = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.LeftToRight, WrapContents = false, Margin = new Padding(2, 0, 0, 8) };
        foreach (var k in new[] { "세무", "메모", "기타" }) tabs.Controls.Add(KindTab(k));
        panel.Controls.Add(tabs);

        panel.Controls.Add(new Label { Text = "내용", AutoSize = true, Font = AppStyle.Font(9.5f), ForeColor = AppStyle.TextSecondary, Margin = new Padding(2, 0, 0, 3) });
        _input.Margin = new Padding(2, 0, 0, 8);
        panel.Controls.Add(_input);

        _repeat.Margin = new Padding(2, 0, 0, 10);
        panel.Controls.Add(_repeat);

        var save = AppStyle.PineButton("일정 저장");
        save.AutoSize = false; save.Width = 320; save.Height = 42; save.Margin = new Padding(2, 0, 0, 8);
        save.Click += OnSaveEvent;
        panel.Controls.Add(save);

        panel.Controls.Add(new Label { Text = "세무 일정은 하루 전과 당일에 홈 화면 맨 위에 알려 드려요.", AutoSize = false, Width = 330, Height = 34, Font = AppStyle.Font(9f), ForeColor = AppStyle.Faint, Margin = new Padding(2, 0, 0, 0) });
        return panel;
    }

    private Button KindTab(string kind)
    {
        var b = AppStyle.SecondaryButton(kind);
        b.AutoSize = false; b.Width = 92; b.Height = 34; b.Margin = new Padding(0, 0, 8, 0);
        b.Click += (_, _) => { _kind = kind; UpdateKindTabs(); };
        _kindTabs[kind] = b;
        return b;
    }

    private void UpdateKindTabs()
    {
        foreach (var (k, b) in _kindTabs)
        {
            bool on = k == _kind;
            b.BackColor = on ? AppStyle.Navy : Color.White;
            b.ForeColor = on ? Color.White : AppStyle.TextPrimary;
            b.Font = AppStyle.Font(10.5f, on);
        }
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
        _year = t.Year; _month = t.Month; _selected = t;
        ReloadMonth(); UpdateRight();
    }

    private void OnPickDay(DateOnly date)
    {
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
        for (int i = 0; i < 42; i++)
        {
            var date = start.AddDays(i);
            var cell = _cells[i];
            cell.Date = date;
            cell.InMonth = date.Month == _month && date.Year == _year;
            cell.IsToday = date == today;
            cell.IsSelected = cell.InMonth && date == _selected;
            cell.Close = closes.TryGetValue(date, out var st) ? st : null;
            cell.Settleable = cell.InMonth && cell.Close is null && date < today && date >= today.AddDays(-10);
            cell.DayEvents = events.TryGetValue(date, out var list) ? list : [];
            cell.Invalidate();
        }
        UpdateKindTabs();
    }

    private void UpdateRight()
    {
        var today = DateOnly.FromDateTime(DateTime.Today);
        _dayHeader.Text = _selected == today ? $"{DateText(_selected)} · 오늘" : DateText(_selected);

        var st = _closeRepo.GetMonthStatuses(_selected.Year, _selected.Month).TryGetValue(_selected, out var s) ? (CloseRepository.CloseStatus?)s : null;
        if (st is { } v)
        {
            _closeInfo.Text = v.CheckCount > 0
                ? $"정산 완료 · 확인 필요 {v.CheckCount}건 (전체 {v.Total}건)"
                : $"정산 끝 · 전체 {v.Total}건 모두 일치";
            _closeInfo.ForeColor = v.CheckCount > 0 ? AppStyle.CheckRedText : AppStyle.Ready;
        }
        else if (_selected >= today)
        {
            _closeInfo.Text = "정산은 다음 날부터 할 수 있어요.";
            _closeInfo.ForeColor = AppStyle.Faint;
        }
        else
        {
            _closeInfo.Text = "아직 정산하지 않았어요. ‘일정산’에서 이 날짜로 실행하세요.";
            _closeInfo.ForeColor = AppStyle.TextSecondary;
        }

        var evs = _eventRepo.GetForDate(_selected);
        _eventsLabel.Text = evs.Count == 0
            ? "등록된 일정이 없어요."
            : string.Join("\n", evs.Select(e => $"· [{e.Kind}] {e.Content}" + (e.RepeatMonthly ? " (매달)" : "")));
    }

    private void OnSaveEvent(object? sender, EventArgs e)
    {
        var content = _input.Text.Trim();
        if (content.Length == 0) { Ui.Warn(this, "일정 내용을 입력해 주세요."); return; }
        Ui.RunSafe(this, _host.Log, "일정 저장", () =>
        {
            var id = _eventRepo.Add(_selected, _kind, content, _repeat.Checked);
            _host.Log.Info($"홈 일정 추가 #{id}: {_selected:yyyy-MM-dd} [{_kind}]{(_repeat.Checked ? " 매달 반복" : "")} {content}");
            _input.Clear(); _repeat.Checked = false;
            ReloadMonth(); UpdateRight();
        });
    }

    /// <summary>셸이 홈으로 올 때마다 다시 그린다.</summary>
    public override void Refresh()
    {
        base.Refresh();
        ReloadMonth();
        UpdateRight();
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
