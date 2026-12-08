using SmileStore.App.Forms;
using SmileStore.Core.DailyClose;
using SmileStore.Core.Excel;
using SmileStore.Core.Reconcile;
using RowCategory = SmileStore.App.Views.ResultsView.RowCategory;

namespace SmileStore.App.Views;

/// <summary>
/// 일정산 조회 : 기간(시작 ~ 끝 날짜)과 상태를 고르면 그 기간의 날짜별 결과 엑셀(완료\yyyy-MM-dd\일정산결과_yyyy-MM-dd.xlsx)을
/// 읽어 일정산 결과 화면과 똑같이 보여 준다. 여러 날짜면 합쳐서 한 표로 보여 준다.
/// 확인메모 입력·삭제, 확인 완료 체크, 메모 엑셀 반영도 결과 화면과 같다(각 행은 원래 날짜 엑셀에 반영).
/// </summary>
public sealed class DailyCloseLookupView : UserControl
{
    /// <summary>한 번에 볼 수 있는 최대 날짜 수(결과 엑셀을 하나씩 읽으므로 너무 길면 느려짐).</summary>
    private const int MaxDays = 31;

    private readonly AppHost _host;
    private readonly MainForm _shell;
    private readonly DailyCloseService _service;
    private readonly Panel _body = new() { Dock = DockStyle.Fill, BackColor = AppStyle.PageBg };
    private readonly FlowLayoutPanel _bar;
    private readonly DateTimePicker _from = NewPicker();
    private readonly DateTimePicker _to = NewPicker();
    private readonly Button _status = AppStyle.SecondaryButton("상태");
    private readonly ToolStripDropDown _statusDrop = new() { AutoClose = true, Padding = new Padding(0) };
    private readonly Dictionary<RowCategory, CheckBox> _checks = new();
    private bool _syncing;                 // 날짜·상태를 코드로 맞추는 중이면 다시 조회하지 않음
    private int _query;                    // 마지막 조회 번호(늦게 끝난 이전 조회 결과는 버림)
    private HashSet<RowCategory>? _cats;   // 고른 상태들(null = 처음 열 때 기본 : 확인 필요, 없으면 전체)

    public DailyCloseLookupView(AppHost host, MainForm shell)
    {
        _host = host;
        _shell = shell;
        _service = new DailyCloseService(host.Db, host.DataRootDir, host.Log);
        BackColor = AppStyle.PageBg;
        _bar = BuildBar();
        Controls.Add(_body);

        var start = (LatestResultDay() ?? DateOnly.FromDateTime(DateTime.Today)).ToDateTime(TimeOnly.MinValue);
        SetRange(start, start);
        _from.ValueChanged += (_, _) => OnDateChanged(fromChanged: true);
        _to.ValueChanged += (_, _) => OnDateChanged(fromChanged: false);
        Load += (_, _) => ShowRange();
    }

    private static DateTimePicker NewPicker() =>
        new() { Format = DateTimePickerFormat.Custom, CustomFormat = "yyyy-MM-dd", Width = 132, Font = AppStyle.Font(11f), Margin = new Padding(0, 4, 0, 0) };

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
            else Ui.Info(this, "아직 만들어진 일정산 결과 엑셀이 없어요.");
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

    /// <summary>상태 여러 개 고르기 : 체크 칸 목록 + [모두 고르기] [모두 풀기]. 체크하면 바로 표에 반영.</summary>
    private void BuildStatusDrop()
    {
        var panel = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true,
            BackColor = Color.White, Padding = new Padding(14, 10, 14, 10),
        };
        foreach (var c in ResultsView.AllCategories)
        {
            var cb = new CheckBox { Text = ResultsView.CategoryText(c), AutoSize = true, Font = AppStyle.Font(11f), Margin = new Padding(0, 4, 0, 4) };
            cb.CheckedChanged += (_, _) => OnStatusChecked();
            _checks[c] = cb;
            panel.Controls.Add(cb);
        }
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
        var picked = ResultsView.AllCategories.Where(c => _cats?.Contains(c) == true).ToList();
        return picked.Count switch
        {
            0 => "고른 상태 없음",
            _ when picked.Count == ResultsView.AllCategories.Length => "전체",
            1 => ResultsView.CategoryText(picked[0]),
            _ => $"{ResultsView.CategoryText(picked[0])} 외 {picked.Count - 1}개",
        };
    }

    private void UpdateStatusButton()
    {
        _status.Text = _cats is null ? "확인 필요  ▾" : $"{StatusText()}  ▾";
        AppStyle.FitWidth(_status, 36, 160);
    }

    private static Label BarLabel(string text, Padding margin) => new()
    {
        Text = text, AutoSize = true, Font = AppStyle.Font(10.5f, true), ForeColor = AppStyle.TextSecondary, Margin = margin,
    };

    private static Button SmallButton(string text)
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

    /// <summary>완료 폴더에서 결과 엑셀이 있는 가장 최근 날짜(upTo 이후·오늘 이후는 제외).</summary>
    private DateOnly? LatestResultDay(DateOnly? upTo = null)
    {
        try
        {
            var root = Path.Combine(_host.DataRootDir, "완료");
            if (!Directory.Exists(root)) return null;
            var today = DateOnly.FromDateTime(DateTime.Today);
            var limit = upTo is { } u && u < today ? u : today;
            return Directory.GetDirectories(root)
                .Select(Path.GetFileName)
                .Select(n => DateOnly.TryParseExact(n, "yyyy-MM-dd", out var d) ? d : (DateOnly?)null)
                .Where(d => d is { } x && x <= limit && File.Exists(_service.ResultExcelPath(x)))
                .Max();
        }
        catch (Exception ex)
        {
            _host.Log.Error("일정산 조회: 최근 결과 날짜 찾기 실패", ex);
            return null;
        }
    }

    /// <summary>날짜 하나를 읽은 결과(읽기 실패면 Error에 쉬운 안내).</summary>
    private sealed record DayRead(DateOnly Date, string Path, ResultExcelContent? Content, string? Error);

    /// <summary>기간 안의 결과 엑셀을 모두 읽는다(화면 밖 스레드에서). 엑셀이 없는 날은 건너뜀.</summary>
    private List<DayRead> ReadRange(DateOnly from, DateOnly to)
    {
        var list = new List<DayRead>();
        for (var d = from; d <= to; d = d.AddDays(1))
        {
            var path = _service.ResultExcelPath(d);
            if (!File.Exists(path)) continue;
            try
            {
                list.Add(new DayRead(d, path, ResultExcelReader.Read(path, d), null));
            }
            catch (Exception ex)
            {
                _host.Log.Error($"일정산 조회: 결과 엑셀 읽기 실패 {path}", ex);
                var msg = SmileStore.Core.IO.FileGuard.IsLocked(path)
                    ? "결과 엑셀이 열려 있어 읽지 못했어요. 엑셀을 닫고 다시 골라 주세요."
                    : "결과 엑셀을 읽지 못했어요. 그날 일정산을 다시 하면 새로 만들어져요.";
                list.Add(new DayRead(d, path, null, msg));
            }
        }
        return list;
    }

    private async void ShowRange()
    {
        DateOnly from = From, to = To;
        int query = ++_query;
        _host.Log.Info(from == to ? $"일정산 조회: {from:yyyy-MM-dd}" : $"일정산 조회: {from:yyyy-MM-dd} ~ {to:yyyy-MM-dd}");
        if (from != to) Show(Message(from, to, "결과 엑셀을 읽는 중이에요...", "날짜가 많으면 조금 걸려요."));

        List<DayRead> reads;
        try
        {
            reads = from == to ? ReadRange(from, to) : await Task.Run(() => ReadRange(from, to));
        }
        catch (Exception ex)
        {
            _host.Log.Error("일정산 조회: 결과 엑셀 읽기", ex);
            reads = [];
        }
        if (query != _query || IsDisposed) return;   // 그사이 다른 기간을 골랐음

        Control view;
        var ok = reads.Where(r => r.Content is not null).ToList();
        var failed = reads.Where(r => r.Content is null).ToList();
        try
        {
            if (from == to)
            {
                view = reads.Count == 0
                    ? Message(from, to, $"{from.Month}월 {from.Day}일 일정산 결과 엑셀이 없어요.",
                        "그날 건이 없었거나 아직 일정산을 하지 않은 날이에요. 다른 날짜를 고르거나 ‘최근 결과’를 눌러 보세요.")
                    : failed.Count > 0
                        ? Message(from, to, failed[0].Error!, "자세한 내용은 로그 메뉴에 남겨 두었어요.")
                        : SingleDay(ok[0]);
            }
            else if (ok.Count == 0)
            {
                view = failed.Count > 0
                    ? Message(from, to, failed[0].Error!, "자세한 내용은 로그 메뉴에 남겨 두었어요.")
                    : Message(from, to, $"{from:M월 d일} ~ {to:M월 d일} 사이에 일정산 결과 엑셀이 없어요.",
                        "아직 일정산을 하지 않은 기간이에요. 다른 기간을 고르거나 ‘최근 결과’를 눌러 보세요.");
            }
            else view = Range(from, to, ok);
        }
        catch (Exception ex)
        {
            _host.Log.Error("일정산 조회: 화면 만들기", ex);
            view = Message(from, to, "결과를 보여 주지 못했어요.", "자세한 내용은 로그 메뉴에 남겨 두었어요.");
        }
        Show(view);

        if (from != to && ok.Count > 0 && failed.Count > 0)
            Ui.Warn(this, $"다음 날짜의 결과 엑셀은 읽지 못해 빼고 보여 줘요.\n\n{string.Join(", ", failed.Select(f => f.Date.ToString("M/d")))}\n\n" +
                          "엑셀이 열려 있으면 닫고 다시 조회해 주세요.");
    }

    private ResultsView SingleDay(DayRead d)
    {
        var content = d.Content!;
        var output = new DailyCloseOutput
        {
            Result = content.Result,
            ExcelPath = d.Path,
            DayExcels = [new DayExcel(d.Date, d.Path, content.Result)],
            RunId = 0,
            PanmaeDbTime = content.PanmaeDbTime,
            RanAt = content.SavedAt,
        };
        _host.Log.Info($"일정산 조회: {d.Date:yyyy-MM-dd} 결과 {content.Result.Rows.Count}건 읽음");
        return NewResults(d.Date, null, output);
    }

    /// <summary>여러 날짜 결과를 합친다. 행 객체는 날짜별 결과와 같이 쓰므로 메모 엑셀 반영도 날짜별로 된다.</summary>
    private ResultsView Range(DateOnly from, DateOnly to, List<DayRead> days)
    {
        var dayExcels = days.Select(d => new DayExcel(d.Date, d.Path, d.Content!.Result)).ToList();
        // 확인 필요 건이 위로(상태 순), 같은 상태 안에서는 날짜 순
        var rows = dayExcels.SelectMany(d => d.Result.Rows).OrderBy(r => r.Rank).ToList();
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
            ExcelPath = dayExcels[0].Path,
            DayExcels = dayExcels,
            RunId = 0,
            PanmaeDbTime = days.Max(d => d.Content!.PanmaeDbTime),
            RanAt = days.Max(d => d.Content!.SavedAt),
        };
        _host.Log.Info($"일정산 조회: {from:yyyy-MM-dd} ~ {to:yyyy-MM-dd} 결과 엑셀 {days.Count}개, {rows.Count}건 읽음");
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
