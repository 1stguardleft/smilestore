namespace SmileStore.App.Controls;

/// <summary>
/// 일정산 진행 상태 카드. 단계 목록(대기·진행 중·완료·실패·건너뜀)과 경과 시간, 진행 막대를 보여 준다.
/// 실행 전에는 숨겨 두고, 실행하면 나타난다. 끝난 뒤에도 마지막 상태를 남겨 두어
/// 실패했을 때 어느 단계에서 멈췄는지 사진으로 전달할 수 있게 한다.
/// </summary>
internal sealed class RunProgress : Card
{
    public enum State { Waiting, Running, Done, Failed, Skipped }

    private sealed class StepRow
    {
        public required Label Icon { get; init; }
        public required Label Title { get; init; }
        public required Label Detail { get; init; }
        public State State { get; set; }
    }

    private readonly List<StepRow> _steps = [];
    private readonly Label _header = new() { AutoSize = true, Font = AppStyle.Font(11.5f, true), ForeColor = AppStyle.TextPrimary, Margin = new Padding(0, 0, 0, 0) };
    private readonly Label _elapsed = new() { AutoSize = true, Font = AppStyle.Font(10f), ForeColor = AppStyle.Faint, Anchor = AnchorStyles.Right };
    private readonly ProgressBar _bar = new() { Dock = DockStyle.Fill, Style = ProgressBarStyle.Marquee, MarqueeAnimationSpeed = 30 };
    private readonly System.Windows.Forms.Timer _timer = new() { Interval = 1000 };
    private DateTime _startedAt;

    public RunProgress(string[] stepTitles)
    {
        Padding = new Padding(20, 12, 20, 12);
        Height = 62 + stepTitles.Length * 30;

        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 3, RowCount = stepTitles.Length + 2, BackColor = AppStyle.CardBg };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 30));   // 아이콘
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 230));  // 단계 이름
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));   // 세부 내용
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 28));          // 제목줄
        for (int i = 0; i < stepTitles.Length; i++) layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 30));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 8));           // 진행 막대

        var head = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, Margin = new Padding(0), BackColor = AppStyle.CardBg };
        head.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        head.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        _header.Anchor = AnchorStyles.Left;
        head.Controls.Add(_header, 0, 0);
        head.Controls.Add(_elapsed, 1, 0);
        layout.Controls.Add(head, 0, 0);
        layout.SetColumnSpan(head, 3);

        for (int i = 0; i < stepTitles.Length; i++)
        {
            var row = new StepRow
            {
                Icon = new Label { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleCenter, Font = AppStyle.Font(11f, true) },
                Title = new Label { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft, Text = $"{i + 1}. {stepTitles[i]}" },
                Detail = new Label { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft, AutoEllipsis = true, Font = AppStyle.Font(10f) },
            };
            _steps.Add(row);
            layout.Controls.Add(row.Icon, 0, i + 1);
            layout.Controls.Add(row.Title, 1, i + 1);
            layout.Controls.Add(row.Detail, 2, i + 1);
        }

        var barHost = new Panel { Dock = DockStyle.Fill, Margin = new Padding(0, 2, 0, 0), BackColor = AppStyle.CardBg };
        barHost.Controls.Add(_bar);
        layout.Controls.Add(barHost, 0, stepTitles.Length + 1);
        layout.SetColumnSpan(barHost, 3);

        Controls.Add(layout);
        _timer.Tick += (_, _) => UpdateElapsed();
        Disposed += (_, _) => _timer.Dispose();
        Visible = false;
    }

    /// <summary>실행 시작: 모든 단계를 대기로 되돌리고 보이게 한다.</summary>
    public void Start()
    {
        for (int i = 0; i < _steps.Count; i++) Set(i, State.Waiting, "");
        _header.Text = "일정산 진행 중...";
        _header.ForeColor = AppStyle.TextPrimary;
        _bar.Style = ProgressBarStyle.Marquee;
        _bar.Visible = true;
        _startedAt = DateTime.Now;
        UpdateElapsed();
        _timer.Start();
        Visible = true;
    }

    public void Begin(int step, string detail = "") => Set(step, State.Running, detail);
    public void Detail(int step, string detail) { if (step >= 0 && step < _steps.Count) _steps[step].Detail.Text = detail; }
    public void Done(int step, string detail = "") => Set(step, State.Done, detail);
    public void Skip(int step, string detail) => Set(step, State.Skipped, detail);
    public void Fail(int step, string detail) => Set(step, State.Failed, detail);

    /// <summary>실행 끝: 성공·실패에 따라 제목과 막대를 정리한다.</summary>
    public void Finish(bool success, string message)
    {
        _timer.Stop();
        UpdateElapsed();
        _header.Text = message;
        _header.ForeColor = success ? AppStyle.OkGreenText : AppStyle.CheckRedText;
        _bar.Visible = false;
        // 남은 '대기' 단계는 실행되지 않았음을 표시
        if (!success)
            for (int i = 0; i < _steps.Count; i++)
                if (_steps[i].State == State.Waiting) Set(i, State.Waiting, "진행하지 않음");
    }

    private void UpdateElapsed()
    {
        var t = DateTime.Now - _startedAt;
        _elapsed.Text = $"경과 {(int)t.TotalMinutes}분 {t.Seconds:00}초";
    }

    private void Set(int step, State state, string detail)
    {
        if (step < 0 || step >= _steps.Count) return;
        var r = _steps[step];
        r.State = state;
        r.Detail.Text = detail;
        (r.Icon.Text, var color) = state switch
        {
            State.Running => ("▶", AppStyle.Accent),
            State.Done => ("✓", AppStyle.OkGreenText),
            State.Failed => ("✕", AppStyle.CheckRedText),
            State.Skipped => ("–", AppStyle.Faint),
            _ => ("○", AppStyle.Faint),
        };
        r.Icon.ForeColor = color;
        r.Title.ForeColor = state is State.Waiting or State.Skipped ? AppStyle.Faint : AppStyle.TextPrimary;
        r.Title.Font = AppStyle.Font(10.5f, state == State.Running);
        r.Detail.ForeColor = state switch
        {
            State.Failed => AppStyle.CheckRedText,
            State.Running => AppStyle.Accent,
            _ => AppStyle.TextSecondary,
        };
    }
}
