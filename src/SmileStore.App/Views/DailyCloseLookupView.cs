using SmileStore.App.Controls;
using SmileStore.App.Forms;
using SmileStore.Core.DailyClose;
using SmileStore.Core.Reconcile;
using SmileStore.Core.Storage;
using RowCategory = SmileStore.App.Views.ResultsView.RowCategory;

namespace SmileStore.App.Views;

/// <summary>
/// 일정산 조회 : 날짜 띠에서 날짜(또는 이달 전체)를 고르면 그 기간의 날짜별 결과를 프로그램 DB(SQLite)에서 읽어
/// 일정산 결과 화면과 똑같이 보여 준다. 여러 날짜면 합쳐서 한 표로 보여 준다(2026-12-11 : 결과 엑셀 대신 DB).
/// 2026-12-16 사용자 요청(아티팩트 개선안) : 기간 고르기 막대 대신 그달 날짜 띠(날마다 확인 필요 건수·정산 완료 표시),
/// 점포 찾기는 머리 오른쪽. 고른 탭(확인 필요/처리함/…)은 날짜를 바꿔도 그대로 이어진다.
/// </summary>
public sealed class DailyCloseLookupView : UserControl
{
    private readonly AppHost _host;
    private readonly MainForm _shell;
    private readonly Panel _body = new() { Dock = DockStyle.Fill, BackColor = AppStyle.PageBg };
    private readonly DayStrip _strip = new() { Margin = new Padding(0) };
    private DateOnly _fromD, _toD;
    private DateOnly? _stripWeek;          // ‹ ›로 옮긴 주(그 주에 결과가 없을 때만, null = 보고 있는 날의 주)
    private int _query;                    // 마지막 조회 번호(늦게 끝난 이전 조회 결과는 버림)
    private HashSet<RowCategory>? _cats;   // 결과 화면에서 고른 탭(null = 처음 열 때 기본 : 확인 필요, 없으면 전체)

    // 점포 거르기 : 적으면 잠깐(0.4초) 기다렸다가 다시 보여 준다(글자마다 화면을 다시 만들지 않게)
    private readonly AntdUI.Input _store = AntdKit.Input("점포 이름이나 코드");
    private readonly System.Windows.Forms.Timer _storeTimer = new() { Interval = 400 };

    // 마지막으로 읽은 기간의 결과(점포만 바꿀 때는 DB를 다시 읽지 않음)
    private (DateOnly From, DateOnly To)? _loadedRange;
    private List<CloseRepository.StoredDay>? _loadedDays;

    public DailyCloseLookupView(AppHost host, MainForm shell)
    {
        _host = host;
        _shell = shell;
        BackColor = AppStyle.PageBg;
        Controls.Add(_body);
        _store.Height = 44;

        var start = LatestResultDay() ?? DateOnly.FromDateTime(DateTime.Today);
        _fromD = _toD = start;
        _strip.DayPicked += d =>
        {
            _stripWeek = null;
            _host.Log.Info($"일정산 조회: 날짜 띠에서 {d:yyyy-MM-dd}");
            SetRange(d, d);
            ShowRange();
        };
        _strip.MonthPicked += first =>
        {
            var last = first.AddMonths(1).AddDays(-1);
            var today = DateOnly.FromDateTime(DateTime.Today);
            var latest = LatestResultDay(last);
            var to = latest is { } l && l >= first ? l : (today < last ? today : last);
            if (to < first) to = first;
            _host.Log.Info($"일정산 조회: 이달 전체 {first:yyyy-MM-dd} ~ {to:yyyy-MM-dd}");
            _stripWeek = null;
            SetRange(first, to);
            ShowRange();
        };
        _strip.WeekPicked += week =>
        {
            // 그 주 전체(일 ~ 토, 오늘 뒤는 빼고) : 기사별 보고서를 한 주씩 뽑을 수 있게 (2026-12-17 사용자 결정)
            var today = DateOnly.FromDateTime(DateTime.Today);
            var to = week.AddDays(6) < today ? week.AddDays(6) : today;
            if (to < week) to = week;
            _host.Log.Info($"일정산 조회: 이 주 전체 {week:yyyy-MM-dd} ~ {to:yyyy-MM-dd}");
            _stripWeek = null;
            SetRange(week, to);
            ShowRange();
        };
        _strip.WeekChanged += week =>
        {
            // 그 주에 정산 결과가 있는 마지막 날을 보여 줌. 없으면 띠만 그 주로 옮김(보던 결과는 그대로)
            var map = WeekStatuses(week);
            var ran = Enumerable.Range(0, 7).Select(i => week.AddDays(i)).Where(d => map.TryGetValue(d, out var st) && st.Ran).ToList();
            _host.Log.Info($"일정산 조회: {week:yyyy-MM-dd} 주로 옮김 (결과 있는 날 {ran.Count}일)");
            if (ran.Count > 0)
            {
                _stripWeek = null;
                SetRange(ran[^1], ran[^1]);
                ShowRange();
            }
            else
            {
                _stripWeek = week;
                _strip.SetData(week, map, _fromD, _toD);
            }
        };
        _store.TextChanged += (_, _) => { _storeTimer.Stop(); _storeTimer.Start(); };
        _storeTimer.Tick += (_, _) =>
        {
            _storeTimer.Stop();
            _host.Log.Info($"일정산 조회: 점포 거르기 '{StoreQuery}'");
            if (IsHandleCreated) ShowRange();
        };
        Disposed += (_, _) => _storeTimer.Dispose();
        Load += (_, _) => ShowRange();
    }

    private string StoreQuery => _store.Text.Trim();

    /// <summary>다른 화면에서 들어올 때 고른 기간을 다시 읽는다(그사이 일정산을 했을 수 있음).</summary>
    public void Reload()
    {
        _loadedRange = null;
        if (IsHandleCreated) ShowRange();
    }

    /// <summary>그 날짜 하루로 바로 보여 준다(홈 달력에서 들어올 때). 같은 날짜여도 다시 읽는다.</summary>
    public void Open(DateOnly date)
    {
        _stripWeek = null;
        SetRange(date, date);
        _loadedRange = null;
        if (IsHandleCreated) ShowRange();
    }

    private DateOnly From => _fromD;
    private DateOnly To => _toD;

    private void SetRange(DateOnly from, DateOnly to)
    {
        _fromD = from; _toD = to < from ? from : to;
    }

    /// <summary>날짜 띠를 그 주 상태(확인 필요 건수·정산 여부)로 다시 그린다. 보통은 보고 있는 날(끝 날)이 든 주.</summary>
    private void RefreshStrip()
    {
        var week = _stripWeek ?? DayStrip.WeekOf(_toD);
        _strip.SetData(week, WeekStatuses(week), _fromD, _toD);
    }

    /// <summary>그 주(일~토)의 날짜별 상태. 주가 두 달에 걸치면 두 달을 읽는다.</summary>
    private Dictionary<DateOnly, (bool Ran, int Check)> WeekStatuses(DateOnly week)
    {
        var map = new Dictionary<DateOnly, (bool Ran, int Check)>();
        try
        {
            var repo = new CloseRepository(_host.Db);
            foreach (var m in new[] { week, week.AddDays(6) }.Select(d => (d.Year, d.Month)).Distinct())
                foreach (var (d, st) in repo.GetMonthStatuses(m.Year, m.Month))
                    map[d] = (st.Ran, st.CheckCount);
        }
        catch (Exception ex) { _host.Log.Warn($"일정산 조회: 날짜 띠 상태 읽기 실패 {ex.Message}"); }
        return map;
    }

    private ResultsView? CurrentResults => _body.Controls.OfType<ResultsView>().FirstOrDefault();

    /// <summary>결과 화면에서 고른 탭을 기억한다(기간을 바꿔 다시 읽어도 같은 탭으로 보이게).</summary>
    private void SyncStatus(IReadOnlySet<RowCategory> cats) => _cats = [.. cats];

    /// <summary>결과가 있는 가장 최근 날짜(upTo 이후·오늘 이후는 제외). SQLite에서 찾는다.</summary>
    private DateOnly? LatestResultDay(DateOnly? upTo = null)
    {
        try
        {
            var today = DateOnly.FromDateTime(DateTime.Today);
            var limit = upTo is { } u && u < today ? u : today;
            return new CloseRepository(_host.Db).LatestDay(limit);
        }
        catch (Exception ex)
        {
            _host.Log.Error("일정산 조회: 최근 결과 날짜 찾기 실패", ex);
            return null;
        }
    }

    private async void ShowRange()
    {
        DateOnly from = From, to = To;
        int query = ++_query;

        List<CloseRepository.StoredDay>? days;
        if (_loadedRange == (from, to) && _loadedDays is not null) days = _loadedDays;   // 점포만 바꿈
        else
        {
            _host.Log.Info(from == to ? $"일정산 조회: {from:yyyy-MM-dd}" : $"일정산 조회: {from:yyyy-MM-dd} ~ {to:yyyy-MM-dd}");
            try
            {
                var repo = new CloseRepository(_host.Db);
                days = await Task.Run(() => repo.LoadDays(from, to));
            }
            catch (Exception ex)
            {
                _host.Log.Error("일정산 조회: 결과 읽기", ex);
                days = null;
            }
            if (query != _query || IsDisposed) return;   // 그사이 다른 기간을 골랐음
            _loadedRange = days is null ? null : (from, to);
            _loadedDays = days;
        }
        // 점포 칸에 적던 중이면 화면을 바꾼 뒤에도 이어서 적을 수 있게
        bool typing = _store.ContainsFocus;
        RefreshStrip();

        Control view;
        try
        {
            if (days is null)
                view = Message(from, to, "일정산 결과를 읽지 못했어요.", "다시 해 보고, 또 생기면 왼쪽 메뉴 [문제 기록] 화면을 사진 찍어 보내 주세요.");
            else if (days.Count == 0)
                view = from == to
                    ? Message(from, to, $"{from.Month}월 {from.Day}일 일정산 결과가 없어요.",
                        "그날 건이 없었거나 아직 일정산을 하지 않은 날이에요. 위 날짜 칸에서 '확인 필요'나 '✓ 정산 완료'가 있는 날을 눌러 보세요. ‹ ›로 앞뒤 주를 볼 수 있어요.")
                    : Message(from, to, $"{from:M월 d일} ~ {to:M월 d일} 사이에 일정산 결과가 없어요.",
                        "아직 일정산을 하지 않은 기간이에요. 날짜 띠에서 다른 날을 눌러 보세요.");
            else view = from == to ? SingleDay(days[0]) : Range(from, to, days);
        }
        catch (Exception ex)
        {
            _host.Log.Error("일정산 조회: 화면 만들기", ex);
            view = Message(from, to, "결과를 보여 주지 못했어요.", "다시 해 보고, 또 생기면 왼쪽 메뉴 [문제 기록] 화면을 사진 찍어 보내 주세요.");
        }
        Show(view);
        if (typing) { _store.Focus(); _store.SelectionStart = _store.Text.Length; }
    }

    private ResultsView SingleDay(CloseRepository.StoredDay d)
    {
        var output = new DailyCloseOutput
        {
            Result = ResultFilter.ByStore(d.Result, StoreQuery),
            Days = [new DayResult(d.Date, d.Result) { RanAt = d.RanAt }],
            RunId = 0,
            PanmaeDbTime = d.PanmaeDbTime,
            PanmaeEmergency = d.PanmaeEmergency,
            RanAt = d.RanAt,
        };
        _host.Log.Info($"일정산 조회: {d.Date:yyyy-MM-dd} 결과 {d.Result.Rows.Count}건 읽음");
        return NewResults(d.Date, null, output);
    }

    /// <summary>여러 날짜 결과를 합친다. 행 객체는 날짜별 결과와 같이 쓰므로 메모·확인 완료는 원래 날짜로 저장된다.</summary>
    private ResultsView Range(DateOnly from, DateOnly to, List<CloseRepository.StoredDay> days)
    {
        var dayResults = days.Select(d => new DayResult(d.Date, d.Result) { RanAt = d.RanAt }).ToList();
        // 확인 필요 건이 위로(상태 순), 같은 상태 안에서는 날짜 순
        var q = StoreQuery;
        var rows = dayResults.SelectMany(d => d.Result.Rows).Where(r => ResultFilter.MatchesStore(r, q)).OrderBy(r => r.Rank).ToList();
        var result = new ReconcileResult
        {
            CloseDate = from,
            Period = null,
            Rows = rows,
            Summary = ResultFilter.Summarize(rows),
        };
        var output = new DailyCloseOutput
        {
            Result = result,
            Days = dayResults,
            RunId = 0,
            PanmaeDbTime = days.Max(d => d.PanmaeDbTime),
            PanmaeEmergency = days.Any(d => d.PanmaeEmergency),
            RanAt = days.Max(d => d.RanAt),
        };
        _host.Log.Info($"일정산 조회: {from:yyyy-MM-dd} ~ {to:yyyy-MM-dd} {days.Count}일, {rows.Count}건 읽음");
        return NewResults(from, to, output);
    }

    private ResultsView NewResults(DateOnly from, DateOnly? to, DailyCloseOutput output)
    {
        DetachBar();
        var rv = new ResultsView(_host, _shell, from, output, _strip, to, _cats, StoreQuery, _store) { Dock = DockStyle.Fill };
        SyncStatus(rv.Filter);
        rv.FilterChanged += SyncStatus;
        rv.CountsChanged += () => { if (!rv.IsDisposed && IsHandleCreated) BeginInvoke(RefreshStrip); };
        return rv;
    }

    private void Show(Control view)
    {
        _body.SuspendLayout();
        var old = _body.Controls.Cast<Control>().ToList();
        _body.Controls.Clear();
        _body.Controls.Add(view);
        _body.ResumeLayout();
        foreach (var c in old) c.Dispose();
    }

    /// <summary>날짜 띠·점포 칸은 계속 다시 쓰므로, 이전 화면을 버리기 전에 떼어 낸다.</summary>
    private void DetachBar()
    {
        _strip.Parent?.Controls.Remove(_strip);
        _store.Parent?.Controls.Remove(_store);
    }

    /// <summary>결과가 없을 때 : 결과 화면과 같은 머리(제목 + 점포 칸) · 날짜 띠 아래에 안내 카드.</summary>
    private Control Message(DateOnly from, DateOnly to, string title, string hint)
    {
        DetachBar();
        var root = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3, BackColor = AppStyle.PageBg };
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        var top = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 2, RowCount = 1, Margin = new Padding(0), Padding = new Padding(0, 4, 0, 14) };
        top.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        top.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        var left = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false, Margin = new Padding(0) };
        left.Controls.Add(new Label { Text = "일정산  ›  조회", AutoSize = true, Font = AppStyle.Font(10f, true), ForeColor = AppStyle.TextSecondary, Margin = new Padding(0, 0, 0, 2) });
        left.Controls.Add(new Label { Text = from == to ? $"{from.Month}월 {from.Day}일 정산 결과" : $"{from:M월 d일} ~ {to:M월 d일} 결과", AutoSize = true, Font = AppStyle.Font(20f, true), ForeColor = AppStyle.TextPrimary, Margin = new Padding(0) });
        top.Controls.Add(left, 0, 0);
        _store.Width = 250; _store.Margin = new Padding(16, 0, 0, 0); _store.Anchor = AnchorStyles.Right | AnchorStyles.Bottom;
        top.Controls.Add(_store, 1, 0);
        root.Controls.Add(top, 0, 0);

        var stripHolder = new Panel { Dock = DockStyle.Top, Height = _strip.Height + 14, Margin = new Padding(0), BackColor = AppStyle.PageBg };
        _strip.Dock = DockStyle.Top;
        stripHolder.Controls.Add(_strip);
        root.Controls.Add(stripHolder, 0, 1);

        var card = new Card { Dock = DockStyle.Top, Height = 120, Padding = new Padding(24, 20, 24, 20), Margin = new Padding(0) };
        var text = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, Margin = new Padding(0) };
        text.Controls.Add(new Label { Text = title, AutoSize = true, Font = AppStyle.Font(13f, true), ForeColor = AppStyle.TextPrimary, Margin = new Padding(0, 0, 0, 10) });
        text.Controls.Add(new Label { Text = hint, AutoSize = true, Font = AppStyle.Body(), ForeColor = AppStyle.TextSecondary, Margin = new Padding(0) });
        card.Controls.Add(text);
        var holder = new Panel { Dock = DockStyle.Fill, Margin = new Padding(0) };
        holder.Controls.Add(card);
        root.Controls.Add(holder, 0, 2);
        return root;
    }
}
