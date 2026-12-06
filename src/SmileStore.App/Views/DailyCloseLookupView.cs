using SmileStore.App.Forms;
using SmileStore.Core.DailyClose;
using SmileStore.Core.Excel;

namespace SmileStore.App.Views;

/// <summary>
/// 일정산 조회 : 날짜를 고르면 그 날짜의 결과 엑셀(완료\yyyy-MM-dd\일정산결과_yyyy-MM-dd.xlsx)을 읽어
/// 일정산 결과 화면과 똑같이 보여 준다. 확인메모 입력·삭제, 메모 엑셀 반영도 결과 화면과 같다.
/// </summary>
public sealed class DailyCloseLookupView : UserControl
{
    private readonly AppHost _host;
    private readonly MainForm _shell;
    private readonly DailyCloseService _service;
    private readonly Panel _body = new() { Dock = DockStyle.Fill, BackColor = AppStyle.PageBg };
    private readonly FlowLayoutPanel _bar;
    private readonly DateTimePicker _date = new() { Format = DateTimePickerFormat.Custom, CustomFormat = "yyyy-MM-dd", Width = 132, Font = AppStyle.Font(11f) };

    public DailyCloseLookupView(AppHost host, MainForm shell)
    {
        _host = host;
        _shell = shell;
        _service = new DailyCloseService(host.Db, host.DataRootDir, host.Log);
        BackColor = AppStyle.PageBg;
        _bar = BuildBar();
        Controls.Add(_body);

        _date.Value = (LatestResultDay() ?? DateOnly.FromDateTime(DateTime.Today)).ToDateTime(TimeOnly.MinValue);
        _date.ValueChanged += (_, _) => { if (IsHandleCreated) ShowDay(); };   // 처음 열 때는 Load에서 보여 줌
        Load += (_, _) => ShowDay();
    }

    /// <summary>다른 화면에서 들어올 때 고른 날짜를 다시 읽는다(그사이 일정산을 했을 수 있음).</summary>
    public void Reload()
    {
        if (IsHandleCreated) ShowDay();
    }

    /// <summary>고른 날짜로 바로 보여 준다(홈 달력에서 들어올 때). 같은 날짜여도 다시 읽는다.</summary>
    public void Open(DateOnly date)
    {
        var v = date.ToDateTime(TimeOnly.MinValue);
        if (_date.Value.Date == v) { if (IsHandleCreated) ShowDay(); }
        else _date.Value = v;
    }

    private DateOnly Day => DateOnly.FromDateTime(_date.Value);

    private FlowLayoutPanel BuildBar()
    {
        var bar = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.LeftToRight, WrapContents = false, Margin = new Padding(0) };
        bar.Controls.Add(new Label
        {
            Text = "조회할 날짜", AutoSize = true, Font = AppStyle.Font(10.5f, true), ForeColor = AppStyle.TextSecondary,
            Margin = new Padding(0, 9, 12, 0),
        });
        var prev = AppStyle.SecondaryButton(((char)0xE76B).ToString()); prev.Width = 38; prev.Height = 34; prev.Font = AppStyle.IconFont(10f); prev.Margin = new Padding(0, 0, 8, 0);
        var next = AppStyle.SecondaryButton(((char)0xE76C).ToString()); next.Width = 38; next.Height = 34; next.Font = AppStyle.IconFont(10f); next.Margin = new Padding(8, 0, 0, 0);
        prev.Click += (_, _) => _date.Value = _date.Value.AddDays(-1);
        next.Click += (_, _) => _date.Value = _date.Value.AddDays(1);
        _date.Margin = new Padding(0, 4, 0, 0);
        bar.Controls.Add(prev);
        bar.Controls.Add(_date);
        bar.Controls.Add(next);

        var latest = AppStyle.SecondaryButton("최근 결과");
        latest.AutoSize = false; latest.Height = 34; AppStyle.FitWidth(latest, 32); latest.Margin = new Padding(16, 0, 0, 0);
        latest.Click += (_, _) =>
        {
            if (LatestResultDay() is { } d) _date.Value = d.ToDateTime(TimeOnly.MinValue);
            else Ui.Info(this, "아직 만들어진 일정산 결과 엑셀이 없어요.");
        };
        bar.Controls.Add(latest);
        return bar;
    }

    /// <summary>완료 폴더에서 결과 엑셀이 있는 가장 최근 날짜(오늘 이후는 제외).</summary>
    private DateOnly? LatestResultDay()
    {
        try
        {
            var root = Path.Combine(_host.DataRootDir, "완료");
            if (!Directory.Exists(root)) return null;
            var today = DateOnly.FromDateTime(DateTime.Today);
            return Directory.GetDirectories(root)
                .Select(Path.GetFileName)
                .Select(n => DateOnly.TryParseExact(n, "yyyy-MM-dd", out var d) ? d : (DateOnly?)null)
                .Where(d => d is { } x && x <= today && File.Exists(_service.ResultExcelPath(x)))
                .Max();
        }
        catch (Exception ex)
        {
            _host.Log.Error("일정산 조회: 최근 결과 날짜 찾기 실패", ex);
            return null;
        }
    }

    private void ShowDay()
    {
        var day = Day;
        var path = _service.ResultExcelPath(day);
        _host.Log.Info($"일정산 조회: {day:yyyy-MM-dd} ({path})");

        Control view;
        if (!File.Exists(path))
        {
            view = Empty(day, $"{day.Month}월 {day.Day}일 일정산 결과 엑셀이 없어요.",
                "그날 건이 없었거나 아직 일정산을 하지 않은 날이에요. 다른 날짜를 고르거나 ‘최근 결과’를 눌러 보세요.");
        }
        else
        {
            try
            {
                var content = ResultExcelReader.Read(path, day);
                var output = new DailyCloseOutput
                {
                    Result = content.Result,
                    ExcelPath = path,
                    DayExcels = [new DayExcel(day, path, content.Result)],
                    RunId = 0,
                    PanmaeDbTime = content.PanmaeDbTime,
                    RanAt = content.SavedAt,
                };
                DetachBar();
                view = new ResultsView(_host, _shell, day, output, _bar) { Dock = DockStyle.Fill };
                _host.Log.Info($"일정산 조회: {day:yyyy-MM-dd} 결과 {content.Result.Rows.Count}건 읽음");
            }
            catch (Exception ex)
            {
                _host.Log.Error($"일정산 조회: 결과 엑셀 읽기 실패 {path}", ex);
                var msg = SmileStore.Core.IO.FileGuard.IsLocked(path)
                    ? "결과 엑셀이 열려 있어 읽지 못했어요. 엑셀을 닫고 다시 골라 주세요."
                    : "결과 엑셀을 읽지 못했어요. 그날 일정산을 다시 하면 새로 만들어져요.";
                view = Empty(day, msg, "자세한 내용은 로그 메뉴에 남겨 두었어요.");
            }
        }

        _body.SuspendLayout();
        var old = _body.Controls.Cast<Control>().ToList();
        _body.Controls.Clear();
        _body.Controls.Add(view);
        _body.ResumeLayout();
        foreach (var c in old) c.Dispose();
    }

    /// <summary>날짜 막대는 계속 다시 쓰므로, 이전 화면을 버리기 전에 떼어 낸다.</summary>
    private void DetachBar() => _bar.Parent?.Controls.Remove(_bar);

    private Control Empty(DateOnly day, string title, string hint)
    {
        DetachBar();
        var root = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3, BackColor = AppStyle.PageBg };
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 48));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 84));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        _bar.Anchor = AnchorStyles.Left;
        root.Controls.Add(_bar, 0, 0);

        var head = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, Padding = new Padding(0, 6, 0, 0), Margin = new Padding(0) };
        head.Controls.Add(new Label { Text = $"{day:M월 d일} 일정산 결과", AutoSize = true, Font = AppStyle.PageTitle(), ForeColor = AppStyle.TextPrimary, Margin = new Padding(0, 0, 0, 4) });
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
