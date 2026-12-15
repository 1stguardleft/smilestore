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
    private readonly AntdUI.Button _status = AppStyle.SecondaryButton("상태");
    private readonly ToolStripDropDown _statusDrop = new() { AutoClose = true, Padding = new Padding(0) };
    private readonly Dictionary<RowCategory, AntdUI.Checkbox> _checks = new();
    private bool _syncing;                 // 날짜·상태를 코드로 맞추는 중이면 다시 조회하지 않음
    private int _query;                    // 마지막 조회 번호(늦게 끝난 이전 조회 결과는 버림)
    private HashSet<RowCategory>? _cats;   // 고른 항목들(null = 처음 열 때 기본 : 확인할 건, 없으면 전체)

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
        Load += (_, _) => ShowRange();
    }

    private static DateBox NewPicker() => new() { Margin = new Padding(0) };

    /// <summary>다른 화면에서 들어올 때 고른 기간을 다시 읽는다(그사이 일정산을 했을 수 있음).</summary>
    public void Reload()
    {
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
    }

    /// <summary>시작·끝 날짜 하나를 바꾸면 순서와 최대 기간을 맞춘 뒤 다시 조회한다.</summary>
    private void OnDateChanged(bool fromChanged)
    {
        if (_syncing) return;
        DateTime f = _from.Value.Date, t = _to.Value.Date;
        if (fromChanged)
        {
            if (t < f) t = f;
            if ((t - f).TotalDays >= MaxDays) t = f.AddDays(MaxDays - 1);
        }
        else
        {
            if (f > t) f = t;
            if ((t - f).TotalDays >= MaxDays) f = t.AddDays(-(MaxDays - 1));
        }
        SetRange(f, t);
        if (IsHandleCreated) ShowRange();
    }

    private FlowLayoutPanel BuildBar()
    {
        var bar = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.LeftToRight, WrapContents = false, Margin = new Padding(0) };
        bar.Controls.Add(BarLabel("기간", new Padding(0, 9, 10, 0)));

        // ‹ › : 지금 기간 길이만큼 앞뒤로 옮김(하루면 하루씩)
        var prev = AppStyle.SecondaryButton(((char)0xE76B).ToString()); prev.Width = 38; prev.Height = 34; prev.Font = AppStyle.IconFont(10f); prev.Margin = new Padding(0, 0, 8, 0);
        var next = AppStyle.SecondaryButton(((char)0xE76C).ToString()); next.Width = 38; next.Height = 34; next.Font = AppStyle.IconFont(10f); next.Margin = new Padding(8, 0, 0, 0);
        prev.Click += (_, _) => Shift(-1);
        next.Click += (_, _) => Shift(1);
        bar.Controls.Add(prev);
        bar.Controls.Add(_from);
        bar.Controls.Add(BarLabel("~", new Padding(6, 9, 6, 0)));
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

        bar.Controls.Add(BarLabel("상태", new Padding(22, 9, 10, 0)));
        _status.AutoSize = false; _status.Height = 34; _status.Margin = new Padding(0);
        _status.TextAlign = ContentAlignment.MiddleLeft;
        BuildStatusDrop();
        _status.Click += (_, _) =>
        {
            if (_statusDrop.Visible) { _statusDrop.Close(); return; }
            RefreshStatusCounts();
            _statusDrop.Show(_status, new Point(0, _status.Height));
        };
        UpdateStatusButton();
        bar.Controls.Add(_status);
        return bar;
    }

    /// <summary>
    /// 상태 여러 개 고르기 (2026-12-13 두 묶음) : "대사 결과" 체크 칸 + "처리" 체크 칸 + [모두 고르기] [모두 풀기].
    /// 두 묶음을 모두 만족하는 줄만 보임(처리를 하나도 고르지 않으면 처리와 관계없이). 체크하면 바로 표에 반영.
    /// </summary>
    private void BuildStatusDrop()
    {
        var panel = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true,
            BackColor = Color.White, Padding = new Padding(14, 10, 14, 10),
        };
        void Group(string title, RowCategory[] cats, int top)
        {
            panel.Controls.Add(new Label { Text = title, AutoSize = true, Font = AppStyle.Font(9.5f, true), ForeColor = AppStyle.TextSecondary, Margin = new Padding(0, top, 0, 2) });
            foreach (var c in cats)
            {
                var cb = AntdKit.Check(ResultsView.CategoryText(c), 11f); cb.ForeColor = AppStyle.TextPrimary; cb.Margin = new Padding(8, 3, 0, 3);
                cb.CheckedChanged += (_, _) => OnStatusChecked();
                _checks[c] = cb;
                panel.Controls.Add(cb);
            }
        }
        Group("대사 결과", ResultsView.ResultCategories, 0);
        Group("처리 (확인 필요 건만)", ResultsView.ProcessCategories, 10);
        var buttons = new FlowLayoutPanel { FlowDirection = FlowDirection.LeftToRight, WrapContents = false, AutoSize = true, Margin = new Padding(0, 10, 0, 0) };
        var all = SmallButton("모두 고르기"); all.Margin = new Padding(0, 0, 8, 0);
        var none = SmallButton("모두 풀기"); none.Margin = new Padding(0);
        all.Click += (_, _) => SetChecks(ResultsView.AllCategories, notify: true);
        none.Click += (_, _) => SetChecks([], notify: true);
        buttons.Controls.Add(all);
        buttons.Controls.Add(none);
        panel.Controls.Add(buttons);

        var host = new ToolStripControlHost(panel) { AutoSize = false, Margin = new Padding(0), Padding = new Padding(0) };
        host.Size = panel.PreferredSize;
        _statusDrop.Items.Add(host);
        // 체크 칸을 눌러도 닫히지 않게(바깥을 누르면 닫힘)
        _statusDrop.Closing += (_, e) => { if (e.CloseReason == ToolStripDropDownCloseReason.ItemClicked) e.Cancel = true; };
    }

    /// <summary>체크 칸 글자에 지금 결과의 건수를 붙인다.</summary>
    private void RefreshStatusCounts()
    {
        var rv = CurrentResults;
        foreach (var (c, cb) in _checks)
            cb.Text = rv is null ? ResultsView.CategoryText(c) : $"{ResultsView.CategoryText(c)}  ({rv.CountOf(c):N0}건)";
        if (_statusDrop.Items.Count > 0 && _statusDrop.Items[0] is ToolStripControlHost h) h.Size = h.Control.PreferredSize;
    }

    private void OnStatusChecked()
    {
        if (_syncing) return;
        _cats = [.. _checks.Where(kv => kv.Value.Checked).Select(kv => kv.Key)];
        UpdateStatusButton();
        _host.Log.Info($"일정산 조회: 상태 {StatusText()}");
        if (CurrentResults is { } rv) rv.SetFilter(_cats);
    }

    private void SetChecks(IEnumerable<RowCategory> cats, bool notify)
    {
        var set = cats.ToHashSet();
        _syncing = true;
        try { foreach (var (c, cb) in _checks) cb.Checked = set.Contains(c); }
        finally { _syncing = false; }
        if (notify) OnStatusChecked();
        else { _cats = set; UpdateStatusButton(); }
    }

    private string StatusText()
    {
        static string Part(List<RowCategory> picked, int all) => picked.Count switch
        {
            0 => "",
            _ when picked.Count == all => "",
            1 => ResultsView.CategoryText(picked[0]),
            _ => $"{ResultsView.CategoryText(picked[0])} 외 {picked.Count - 1}개",
        };
        var res = ResultsView.ResultCategories.Where(c => _cats?.Contains(c) == true).ToList();
        var pro = ResultsView.ProcessCategories.Where(c => _cats?.Contains(c) == true).ToList();
        if (res.Count == 0) return "고른 상태 없음";
        var checkOnly = res.Count == 3 && res.All(c => c is RowCategory.금액불일치 or RowCategory.세븐없음 or RowCategory.판매박사없음);
        if (checkOnly && pro.SequenceEqual([RowCategory.확인전])) return "확인할 건";
        if (checkOnly && pro.Count == 2 && !pro.Contains(RowCategory.확인전)) return "처리한 건";
        var a = res.Count == ResultsView.ResultCategories.Length ? "전체" : Part(res, ResultsView.ResultCategories.Length);
        var b = Part(pro, ResultsView.ProcessCategories.Length);
        return b.Length == 0 ? a : $"{a} · {b}";
    }

    private void UpdateStatusButton()
    {
        _status.Text = _cats is null ? "확인할 건  ▾" : $"{StatusText()}  ▾";
        AppStyle.FitWidth(_status, 36, 160);
    }

    private static Label BarLabel(string text, Padding margin) => new()
    {
        Text = text, AutoSize = true, Font = AppStyle.Font(10.5f, true), ForeColor = AppStyle.TextSecondary, Margin = margin,
    };

    private static AntdUI.Button SmallButton(string text)
    {
        var b = AppStyle.SecondaryButton(text);
        b.AutoSize = false; b.Height = 34; AppStyle.FitWidth(b, 32);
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

    /// <summary>상태 고르기를 결과 화면의 필터와 맞춘다(결과 화면 탭을 눌렀을 때).</summary>
    private void SyncStatus(IReadOnlySet<RowCategory> cats) => SetChecks(cats, notify: false);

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
        _host.Log.Info(from == to ? $"일정산 조회: {from:yyyy-MM-dd}" : $"일정산 조회: {from:yyyy-MM-dd} ~ {to:yyyy-MM-dd}");

        List<CloseRepository.StoredDay>? days;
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

        Control view;
        try
        {
            if (days is null)
                view = Message(from, to, "일정산 결과를 읽지 못했어요.", "자세한 내용은 로그 메뉴에 남겨 두었어요.");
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
            view = Message(from, to, "결과를 보여 주지 못했어요.", "자세한 내용은 로그 메뉴에 남겨 두었어요.");
        }
        Show(view);
    }

    private ResultsView SingleDay(CloseRepository.StoredDay d)
    {
        var output = new DailyCloseOutput
        {
            Result = d.Result,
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
        var rows = dayResults.SelectMany(d => d.Result.Rows).OrderBy(r => r.Rank).ToList();
        var result = new ReconcileResult
        {
            CloseDate = from,
            Period = null,
            Rows = rows,
            Summary = new ReconcileSummary
            {
                Total = rows.Count,
                OkCount = rows.Count(r => r.Status == ReconcileStatus.일치),
                CheckCount = rows.Count(r => r.Status.NeedsCheck()),
                ZeroCount = rows.Count(r => r.Status == ReconcileStatus.확인불필요0원),
                PanSum = rows.Sum(r => r.PanAmount ?? 0m),
                SevSum = rows.Sum(r => r.SevAmount ?? 0m),
            },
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
        var rv = new ResultsView(_host, _shell, from, output, _bar, to, _cats) { Dock = DockStyle.Fill };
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

    private Control Message(DateOnly from, DateOnly to, string title, string hint)
    {
        DetachBar();
        var root = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3, BackColor = AppStyle.PageBg };
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 48));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 84));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        _bar.Anchor = AnchorStyles.Left;
        root.Controls.Add(_bar, 0, 0);

        var head = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, Padding = new Padding(0, 6, 0, 0), Margin = new Padding(0) };
        var titleText = from == to ? $"{from:M월 d일} 일정산 결과" : $"{from:M월 d일} ~ {to:M월 d일} 일정산 결과";
        head.Controls.Add(new Label { Text = titleText, AutoSize = true, Font = AppStyle.PageTitle(), ForeColor = AppStyle.TextPrimary, Margin = new Padding(0, 0, 0, 4) });
        root.Controls.Add(head, 0, 1);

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
