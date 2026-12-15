using SmileStore.App.Controls;
using SmileStore.App.Forms;
using SmileStore.Core.DailyClose;
using SmileStore.Core.Reconcile;
using SmileStore.Core.Storage;
using RowCategory = SmileStore.App.Views.ResultsView.RowCategory;

namespace SmileStore.App.Views;

/// <summary>
/// 일정산 조회 : 기간(시작 ~ 끝 날짜)과 상태를 고르면 그 기간의 날짜별 결과를 프로그램 DB(SQLite)에서 읽어
/// 일정산 결과 화면과 똑같이 보여 준다. 여러 날짜면 합쳐서 한 표로 보여 준다(2026-12-11 : 결과 엑셀 대신 DB).
/// 확인메모 입력·삭제, 확인 완료 체크, 엑셀로 저장도 결과 화면과 같다(메모·확인 완료는 각 행의 원래 날짜로 저장).
/// UI 점검 2026-12-15 : 상태 고르기(체크 8개 드롭다운)를 없애고 결과 화면의 탭(확인 필요/처리함/일치/0원/전체) 하나로 거른다.
/// 고른 탭은 기간을 바꿔도 그대로 이어진다. 31일 제한으로 다른 쪽 날짜를 바꾸면 막대 끝에 짧게 알려 준다.
/// 2026-12-15 : 다른 화면과 같은 머리(제목 "일정산 조회")를 맨 위에, 조회 조건(기간·점포)은 그 아래 카드로.
/// 점포 칸에 점포명이나 코드를 적으면 그 점포 줄만 보이고 요약 카드 숫자도 그 점포로 다시 센다.
/// </summary>
public sealed class DailyCloseLookupView : UserControl
{
    /// <summary>한 번에 볼 수 있는 최대 날짜 수(표가 너무 길어지지 않게).</summary>
    private const int MaxDays = 31;

    private readonly AppHost _host;
    private readonly MainForm _shell;
    private readonly Panel _body = new() { Dock = DockStyle.Fill, BackColor = AppStyle.PageBg };
    private readonly FlowLayoutPanel _bar;
    private readonly DateBox _from = NewPicker();
    private readonly DateBox _to = NewPicker();
    // 31일 제한으로 날짜를 바꿨을 때 알려 주는 짧은 글(막대 끝)
    private readonly Label _rangeNote = new() { AutoSize = true, Font = AppStyle.Font(10f, true), ForeColor = AppStyle.Attn, Margin = new Padding(14, 11, 0, 0) };
    private bool _syncing;                 // 날짜를 코드로 맞추는 중이면 다시 조회하지 않음
    private int _query;                    // 마지막 조회 번호(늦게 끝난 이전 조회 결과는 버림)
    private HashSet<RowCategory>? _cats;   // 결과 화면에서 고른 탭(null = 처음 열 때 기본 : 확인 필요, 없으면 전체)

    // 점포 거르기 : 적으면 잠깐(0.4초) 기다렸다가 다시 보여 준다(글자마다 화면을 다시 만들지 않게)
    private readonly AntdUI.Input _store = AntdKit.Input("점포명이나 코드");
    private readonly System.Windows.Forms.Timer _storeTimer = new() { Interval = 400 };

    // 마지막으로 읽은 기간의 결과(점포만 바꿀 때는 DB를 다시 읽지 않음)
    private (DateOnly From, DateOnly To)? _loadedRange;
    private List<CloseRepository.StoredDay>? _loadedDays;

    public DailyCloseLookupView(AppHost host, MainForm shell)
    {
        _host = host;
        _shell = shell;
        BackColor = AppStyle.PageBg;
        _bar = BuildBar();
        Controls.Add(_body);

        var start = (LatestResultDay() ?? DateOnly.FromDateTime(DateTime.Today)).ToDateTime(TimeOnly.MinValue);
        SetRange(start, start);
        _from.ValueChanged += (_, _) => OnDateChanged(fromChanged: true);
        _to.ValueChanged += (_, _) => OnDateChanged(fromChanged: false);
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

    private static DateBox NewPicker() => new() { Margin = new Padding(0) };

    /// <summary>다른 화면에서 들어올 때 고른 기간을 다시 읽는다(그사이 일정산을 했을 수 있음).</summary>
    public void Reload()
    {
        _loadedRange = null;
        if (IsHandleCreated) ShowRange();
    }

    /// <summary>그 날짜 하루로 바로 보여 준다(홈 달력에서 들어올 때). 같은 날짜여도 다시 읽는다.</summary>
    public void Open(DateOnly date)
    {
        var v = date.ToDateTime(TimeOnly.MinValue);
        SetRange(v, v);
        if (IsHandleCreated) ShowRange();
    }

    private DateOnly From => DateOnly.FromDateTime(_from.Value);
    private DateOnly To => DateOnly.FromDateTime(_to.Value);

    private void SetRange(DateTime from, DateTime to)
    {
        _syncing = true;
        try { _from.Value = from.Date; _to.Value = to.Date; }
        finally { _syncing = false; }
        _rangeNote.Text = "";   // 31일 제한 안내는 그때 한 번만
    }

    /// <summary>시작·끝 날짜 하나를 바꾸면 순서와 최대 기간을 맞춘 뒤 다시 조회한다.</summary>
    private void OnDateChanged(bool fromChanged)
    {
        if (_syncing) return;
        DateTime f = _from.Value.Date, t = _to.Value.Date;
        string note = "";
        if (fromChanged)
        {
            if (t < f) t = f;
            if ((t - f).TotalDays >= MaxDays)
            {
                t = f.AddDays(MaxDays - 1);
                note = $"한 번에 {MaxDays}일까지 볼 수 있어 끝 날짜를 {t:M월 d일}로 맞췄어요";
            }
        }
        else
        {
            if (f > t) f = t;
            if ((t - f).TotalDays >= MaxDays)
            {
                f = t.AddDays(-(MaxDays - 1));
                note = $"한 번에 {MaxDays}일까지 볼 수 있어 시작 날짜를 {f:M월 d일}로 맞췄어요";
            }
        }
        SetRange(f, t);
        _rangeNote.Text = note;   // SetRange가 지운 뒤에 넣음
        if (note.Length > 0) _host.Log.Info($"일정산 조회: {note}");
        if (IsHandleCreated) ShowRange();
    }

    private FlowLayoutPanel BuildBar()
    {
        var bar = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.LeftToRight, WrapContents = false, Margin = new Padding(0) };
        bar.Controls.Add(BarLabel("기간", new Padding(0, 11, 10, 0)));

        // ‹ › : 지금 기간 길이만큼 앞뒤로 옮김(하루면 하루씩)
        var prev = AppStyle.SecondaryButton(((char)0xE76B).ToString()); prev.Width = 40; prev.Height = AppStyle.BtnNormal; prev.Font = AppStyle.IconFont(10f); prev.Margin = new Padding(0, 0, 8, 0);
        var next = AppStyle.SecondaryButton(((char)0xE76C).ToString()); next.Width = 40; next.Height = AppStyle.BtnNormal; next.Font = AppStyle.IconFont(10f); next.Margin = new Padding(8, 0, 0, 0);
        prev.Click += (_, _) => Shift(-1);
        next.Click += (_, _) => Shift(1);
        bar.Controls.Add(prev);
        bar.Controls.Add(_from);
        bar.Controls.Add(BarLabel("~", new Padding(6, 11, 6, 0)));
        bar.Controls.Add(_to);
        bar.Controls.Add(next);

        var month = SmallButton("이번 달");
        month.Margin = new Padding(14, 0, 0, 0);
        month.Click += (_, _) =>
        {
            // 끝 날짜가 있는 달의 1일 ~ 그달 결과가 있는 마지막 날(없으면 오늘·말일 중 빠른 날)
            var end = To;
            var first = new DateOnly(end.Year, end.Month, 1);
            var last = first.AddMonths(1).AddDays(-1);
            var today = DateOnly.FromDateTime(DateTime.Today);
            var latest = LatestResultDay(last);
            var to = latest is { } l && l >= first ? l : (today < last ? today : last);
            if (to < first) to = first;
            _host.Log.Info($"일정산 조회: 이번 달 {first:yyyy-MM-dd} ~ {to:yyyy-MM-dd}");
            SetRange(first.ToDateTime(TimeOnly.MinValue), to.ToDateTime(TimeOnly.MinValue));
            ShowRange();
        };
        bar.Controls.Add(month);

        var latestBtn = SmallButton("최근 결과");
        latestBtn.Margin = new Padding(8, 0, 0, 0);
        latestBtn.Click += (_, _) =>
        {
            if (LatestResultDay() is { } d)
            {
                var v = d.ToDateTime(TimeOnly.MinValue);
                SetRange(v, v);
                ShowRange();
            }
            else Ui.Info(this, "아직 일정산 결과가 없어요.");
        };
        bar.Controls.Add(latestBtn);

        // 점포 거르기 (2026-12-15 사용자 요청)
        bar.Controls.Add(BarLabel("점포", new Padding(28, 11, 10, 0)));
        _store.Width = 220; _store.Margin = new Padding(0);
        bar.Controls.Add(_store);

        // 상태 고르기는 없앰 : 결과 화면 표 위 탭(확인 필요/처리함/일치/0원/전체) 하나로 거른다 (UI 점검 2026-12-15)
        bar.Controls.Add(_rangeNote);
        return bar;
    }

    private static Label BarLabel(string text, Padding margin) => new()
    {
        Text = text, AutoSize = true, Font = AppStyle.Font(10.5f, true), ForeColor = AppStyle.TextSecondary, Margin = margin,
    };

    private static AntdUI.Button SmallButton(string text)
    {
        var b = AppStyle.SecondaryButton(text);
        b.AutoSize = false; b.Height = AppStyle.BtnNormal; AppStyle.FitWidth(b, 32);
        return b;
    }

    /// <summary>기간을 지금 길이만큼 앞(-1)·뒤(+1)로 옮긴다.</summary>
    private void Shift(int dir)
    {
        int span = To.DayNumber - From.DayNumber + 1;
        SetRange(_from.Value.AddDays(dir * span), _to.Value.AddDays(dir * span));
        ShowRange();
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

        Control view;
        try
        {
            if (days is null)
                view = Message(from, to, "일정산 결과를 읽지 못했어요.", "다시 해 보고, 또 생기면 왼쪽 메뉴 [문제 기록] 화면을 사진 찍어 보내 주세요.");
            else if (days.Count == 0)
                view = from == to
                    ? Message(from, to, $"{from.Month}월 {from.Day}일 일정산 결과가 없어요.",
                        "그날 건이 없었거나 아직 일정산을 하지 않은 날이에요. 다른 날짜를 고르거나 ‘최근 결과’를 눌러 보세요.")
                    : Message(from, to, $"{from:M월 d일} ~ {to:M월 d일} 사이에 일정산 결과가 없어요.",
                        "아직 일정산을 하지 않은 기간이에요. 다른 기간을 고르거나 ‘최근 결과’를 눌러 보세요.");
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
        var rv = new ResultsView(_host, _shell, from, output, _bar, to, _cats, StoreQuery) { Dock = DockStyle.Fill };
        SyncStatus(rv.Filter);
        rv.FilterChanged += SyncStatus;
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

    /// <summary>조회 조건 막대는 계속 다시 쓰므로, 이전 화면을 버리기 전에 떼어 낸다.</summary>
    private void DetachBar() => _bar.Parent?.Controls.Remove(_bar);

    /// <summary>결과가 없을 때 : 결과 화면과 같은 머리(제목 + 조회 조건 카드) 아래에 안내 카드.</summary>
    private Control Message(DateOnly from, DateOnly to, string title, string hint)
    {
        DetachBar();
        var root = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3, BackColor = AppStyle.PageBg };
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        var head = AppStyle.PageHead("일정산 조회", "기간과 점포를 고르면 저장해 둔 일정산 결과를 보여 줘요");
        head.Anchor = AnchorStyles.Left | AnchorStyles.Top;
        root.Controls.Add(head, 0, 0);

        var pad = new Padding(20, 12, 20, 12);
        var barCard = new Card { Dock = DockStyle.Fill, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Padding = pad, Margin = new Padding(0, 0, 0, 10) };
        _bar.Margin = new Padding(0);
        _bar.Location = new Point(pad.Left, pad.Top);
        barCard.Controls.Add(_bar);
        root.Controls.Add(barCard, 0, 1);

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
