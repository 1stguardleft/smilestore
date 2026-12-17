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
    private readonly Label _header = new() { AutoSize = true, Font = AppStyle.Font(12f, true), ForeColor = AppStyle.TextPrimary, Margin = new Padding(0, 0, 0, 0) };
    private readonly Label _elapsed = new() { AutoSize = true, Font = AppStyle.Font(10f), ForeColor = AppStyle.Faint, Anchor = AnchorStyles.Right };
    private readonly IndeterminateBar _bar = new() { Dock = DockStyle.Fill };
    private readonly System.Windows.Forms.Timer _timer = new() { Interval = 1000 };
    private DateTime _startedAt;

    public RunProgress(string[] stepTitles)
    {
        Padding = new Padding(22, 16, 22, 16);
        Height = 80 + stepTitles.Length * 32;

        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 3, RowCount = stepTitles.Length + 2, BackColor = AppStyle.CardBg };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 30));   // 아이콘
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 280));  // 단계 이름
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));   // 세부 내용
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 36));          // 제목줄
        for (int i = 0; i < stepTitles.Length; i++) layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 32));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 12));          // 진행 막대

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
                Icon = new Label { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft, Font = AppStyle.IconFont(11f), Margin = new Padding(0) },
                Title = new Label { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft, Text = $"{i + 1}. {stepTitles[i]}" },
                Detail = new Label { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft, AutoEllipsis = true, Font = AppStyle.Font(10f) },
            };
            _steps.Add(row);
            layout.Controls.Add(row.Icon, 0, i + 1);
            layout.Controls.Add(row.Title, 1, i + 1);
            layout.Controls.Add(row.Detail, 2, i + 1);
        }

        var barHost = new Panel { Dock = DockStyle.Fill, Margin = new Padding(0), Padding = new Padding(0, 6, 0, 0), BackColor = AppStyle.CardBg };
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
        _bar.Visible = true;
        _startedAt = DateTime.Now;
        UpdateElapsed();
        _timer.Start();
        Visible = true;
    }

    /// <summary>실행 전: 어떤 순서로 진행되는지 미리 보여 준다(모든 단계 대기, 막대·경과 시간 없음).</summary>
    public void ShowPlan(string message)
    {
        _timer.Stop();
        for (int i = 0; i < _steps.Count; i++) Set(i, State.Waiting, "");
        _header.Text = message;
        _header.ForeColor = AppStyle.TextSecondary;
        _elapsed.Text = "";
        _bar.Visible = false;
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

    private static string Glyph(int cp) => ((char)cp).ToString();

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
            State.Running => (Glyph(0xE768), AppStyle.Pine),         // 재생 (앱 주색 초록, UI 점검 2026-12-15)
            State.Done => (Glyph(0xE930), AppStyle.OkGreenText),     // 원 안 체크
            State.Failed => (Glyph(0xEA39), AppStyle.CheckRedText),  // 원 안 X
            State.Skipped => (Glyph(0xE738), AppStyle.Faint),        // 빼기
            _ => (Glyph(0xEA3A), Color.FromArgb(0xC4, 0xC9, 0xD2)),  // 빈 원
        };
        r.Icon.ForeColor = color;
        r.Title.ForeColor = state is State.Waiting or State.Skipped ? AppStyle.Faint : AppStyle.TextPrimary;
        r.Title.Font = AppStyle.Font(10.5f, state == State.Running);
        r.Title.Margin = new Padding(0);
        r.Detail.Margin = new Padding(0);
        r.Detail.ForeColor = state switch
        {
            State.Failed => AppStyle.CheckRedText,
            State.Running => AppStyle.Pine,
            _ => AppStyle.TextSecondary,
        };
    }
}

/// <summary>
/// 얇은 둥근 진행 막대(끝을 알 수 없는 작업용). AntdUI.Progress를 가득 채우고 빛이 흐르게(Loading) 한다
/// (2026-12-17 사용자 요청 : 직접 그리던 막대를 AntdUI로).
/// </summary>
internal sealed class IndeterminateBar : AntdUI.Progress
{
    public IndeterminateBar()
    {
        AntdKit.EnsureTheme();
        Shape = AntdUI.TShapeProgress.Round;
        Value = 1f;
        Fill = AppStyle.Pine;
        Back = AppStyle.Subtle;
        ForeColor = Color.Transparent;   // 끝을 모르는 작업이라 퍼센트 글자는 숨김
        Radius = 3;
        VisibleChanged += (_, _) => Loading = Visible;
    }
}
