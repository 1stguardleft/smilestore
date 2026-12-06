using SmileStore.App.Controls;
using SmileStore.App.Forms;
using SmileStore.Core.DailyClose;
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

    private readonly AppHost _host;
    private readonly MainForm _shell;
    private readonly CloseRepository _closeRepo;
    private readonly HomeEventRepository _eventRepo;

    private int _year;
    private int _month;
    private DateOnly _selected;

    private readonly DayCell[] _cells = new DayCell[42];
    private readonly Label _monthLabel = new() { AutoSize = false, Width = 150, Height = 36, TextAlign = ContentAlignment.MiddleCenter, Font = AppStyle.Font(13.5f, true), ForeColor = AppStyle.TextPrimary };

    // 오른쪽 패널
    private readonly Label _dayHeader = new() { AutoSize = true, Font = AppStyle.Font(14f, true), ForeColor = AppStyle.TextPrimary, Margin = new Padding(0, 0, 0, 12) };
    private readonly Pill _closePill = new() { Margin = new Padding(0, 0, 0, 6) };
    private readonly Label _closeInfo = new() { AutoSize = true, Font = AppStyle.Font(10f), ForeColor = AppStyle.TextSecondary, Margin = new Padding(0, 0, 0, 18) };
    private readonly Label _eventsLabel = new() { AutoSize = true, Font = AppStyle.Font(10f), ForeColor = AppStyle.TextSecondary, Margin = new Padding(0, 0, 0, 18) };
    private readonly TextBox _input = new() { Font = AppStyle.Body(), PlaceholderText = "예: 부가세 신고 서류 세무사에 보내기" };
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
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, RightWidth + 16));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 76));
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
        var bar = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, Margin = new Padding(0) };
        bar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        bar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

        var titleBox = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false, Margin = new Padding(0, 2, 0, 0), Anchor = AnchorStyles.Left };
        var today = DateOnly.FromDateTime(DateTime.Today);
        titleBox.Controls.Add(new Label { Text = $"오늘은 {DateText(today)}", AutoSize = true, Font = AppStyle.Font(10f), ForeColor = AppStyle.TextSecondary, Margin = new Padding(0, 0, 0, 2) });
        titleBox.Controls.Add(new Label { Text = "달력", AutoSize = true, Font = AppStyle.PageTitle(), ForeColor = AppStyle.TextPrimary, Margin = new Padding(0) });
        bar.Controls.Add(titleBox, 0, 0);
        return bar;
    }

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
        var grid = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 7, RowCount = 7, Margin = new Padding(0) };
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
            cell.CheckClicked += (s, _) => OpenResultExcel(((DayCell)s!).Date);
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

    private static Button IconButton(int codePoint)
    {
        var b = AppStyle.SecondaryButton(((char)codePoint).ToString());
        b.Width = 36; b.Height = 34; b.Font = AppStyle.IconFont(10f); b.Margin = new Padding(0, 1, 0, 0);
        return b;
    }

    /// <summary>범례: 달력 칸과 같은 모양(배지·점)을 작게 보여 준다.</summary>
    private static Control BuildLegend()
    {
        var flow = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.LeftToRight, WrapContents = false, Anchor = AnchorStyles.Right, Margin = new Padding(0) };
        void Item(string text, Color fore, Color fill)
        {
            var p = new Pill { Font = AppStyle.Font(8.5f, true), Margin = new Padding(6, 0, 0, 0) };
            p.Set(text, fore, fill);
            flow.Controls.Add(p);
        }
        Item("정산 완료", AppStyle.OkGreenText, AppStyle.OkGreenBg);
        Item("확인 필요", AppStyle.CheckRedText, AppStyle.CheckRedBg);
        Item("정산 안 함", AppStyle.Faint, AppStyle.Subtle);
        flow.Controls.Add(new Label { Text = "●  세무 일정", AutoSize = true, Font = AppStyle.Font(9f), ForeColor = Color.FromArgb(0x2B, 0x6C, 0xB0), Margin = new Padding(12, 5, 0, 0) });
        return flow;
    }

    private Control BuildRight()
    {
        var card = new Card { Dock = DockStyle.Fill, Margin = new Padding(0), Padding = new Padding(22, 20, 22, 20) };
        var panel = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoScroll = true };
        int inner = RightWidth - 44;

        panel.Controls.Add(_dayHeader);

        panel.Controls.Add(SectionTitle("일정산"));
        panel.Controls.Add(_closePill);
        _closePill.Click += (_, _) => { if (_pillOpensExcel) OpenResultExcel(_selected); };
        _closeInfo.MaximumSize = new Size(inner, 0);
        panel.Controls.Add(_closeInfo);

        panel.Controls.Add(SectionTitle("이날 일정"));
        _eventsLabel.MaximumSize = new Size(inner, 0);
        panel.Controls.Add(_eventsLabel);

        panel.Controls.Add(new Panel { Width = inner, Height = 1, BackColor = AppStyle.CardBorder, Margin = new Padding(0, 0, 0, 16) });

        // 입력 폼
        panel.Controls.Add(SectionTitle("이날에 일정 넣기"));
        var tabs = new TableLayoutPanel { Width = inner, Height = 36, ColumnCount = 3, RowCount = 1, Margin = new Padding(0, 0, 0, 12) };
        for (int i = 0; i < 3; i++) tabs.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f / 3));
        int col = 0;
        foreach (var k in new[] { "세무", "메모", "기타" }) tabs.Controls.Add(KindTab(k), col++, 0);
        panel.Controls.Add(tabs);

        var inputBox = new InputBox(_input) { Width = inner, Margin = new Padding(0, 0, 0, 10) };
        panel.Controls.Add(inputBox);

        _repeat.Margin = new Padding(0, 0, 0, 14);
        panel.Controls.Add(_repeat);

        var save = AppStyle.PineButton("일정 저장");
        save.AutoSize = false; save.Width = inner; save.Height = 44; save.Font = AppStyle.Font(11f, true); save.Margin = new Padding(0, 0, 0, 10);
        save.Click += OnSaveEvent;
        panel.Controls.Add(save);

        panel.Controls.Add(new Label { Text = "세무 일정은 하루 전과 당일에 홈 화면 맨 위에 알려 드려요.", AutoSize = true, MaximumSize = new Size(inner, 0), Font = AppStyle.Font(9f), ForeColor = AppStyle.Faint, Margin = new Padding(0) });

        card.Controls.Add(panel);
        return card;
    }

    private static Label SectionTitle(string text) =>
        new() { Text = text, AutoSize = true, Font = AppStyle.Font(10f, true), ForeColor = AppStyle.TextSecondary, Margin = new Padding(0, 0, 0, 6) };

    private Button KindTab(string kind)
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

    private bool _pillOpensExcel; // 오른쪽 '확인 필요' 표시를 누르면 결과 엑셀 열기

    /// <summary>그 날짜의 일정산 결과 엑셀(완료\yyyy-MM-dd\일정산결과_yyyy-MM-dd.xlsx)을 연다.</summary>
    private void OpenResultExcel(DateOnly date)
    {
        Ui.RunSafe(this, _host.Log, "결과 엑셀 열기", () =>
        {
            var path = new DailyCloseService(_host.Db, _host.DataRootDir, _host.Log).ResultExcelPath(date);
            if (!File.Exists(path))
            {
                _host.Log.Info($"홈 달력에서 결과 엑셀 열기 - 파일 없음: {path}");
                Ui.Warn(this, $"{date:M월 d일} 결과 엑셀이 아직 없어요.\n다음 일정산을 하면 만들어져요.");
                return;
            }
            _host.Log.Info($"홈 달력에서 결과 엑셀 열기: {path}");
            Ui.OpenFile(path);
        });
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
                _closeInfo.Text = $"이 날짜 {v.Total}건 중 메모가 비어 있는 확인 필요 건이 {v.CheckCount}건 있어요.\n‘확인 필요’를 누르면 이 날짜 결과 엑셀이 열려요.";
                pillOpens = true;
            }
            else
            {
                _closePill.Set("정산 완료", AppStyle.OkGreenText, AppStyle.OkGreenBg);
                _closeInfo.Text = (v.Total > 0 ? $"이 날짜 {v.Total}건, 확인할 건이 없어요." : "정산 완료 · 확인할 건이 없어요.");
            }
        }
        else if (_selected >= today)
        {
            _closePill.Set("아직 아님", AppStyle.Faint, AppStyle.Subtle);
            _closeInfo.Text = "이 날 출고분은 다음 날 정산부터 포함돼요.";
        }
        else
        {
            _closePill.Set("정산 안 함", AppStyle.Attn, AppStyle.AttnBg);
            _closeInfo.Text = "이 날을 기준 출고일로 한 정산 결과가 없어요. 전표가 없는 날(휴일)이면 괜찮아요.";
        }
        _pillOpensExcel = pillOpens;
        _closePill.Cursor = pillOpens ? Cursors.Hand : Cursors.Default;

        var evs = _eventRepo.GetForDate(_selected);
        _eventsLabel.Text = evs.Count == 0
            ? "등록된 일정이 없어요."
            : string.Join("\n", evs.Select(e => $"·  [{e.Kind}] {e.Content}" + (e.RepeatMonthly ? " (매달)" : "")));
        _eventsLabel.ForeColor = evs.Count == 0 ? AppStyle.Faint : AppStyle.TextPrimary;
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
