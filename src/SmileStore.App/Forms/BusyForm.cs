namespace SmileStore.App.Forms;

/// <summary>
/// 화면 가운데 "가져오는 중" 창 (2026-12-11) : 일(work)이 끝나면 저절로 닫힌다. 끝날 때까지 닫을 수 없다.
/// 결과·오류는 부른 쪽이 받아서 보여 준다(RunAsync가 work의 결과를 돌려주거나 예외를 그대로 던짐).
/// <para>
/// UI 점검 2026-12-15 : 60초가 넘으면 빠져나갈 길을 보여 준다.
/// 부른 쪽이 취소(<see cref="CancellationTokenSource"/>)를 넘겼으면 [그만 기다리기] 버튼(누르면 취소하고 창을 닫음,
/// RunAsync는 <see cref="OperationCanceledException"/>을 던짐). 안 넘겼으면 그만둬도 되는지 모르므로 버튼 없이 안내 글만.
/// </para>
/// </summary>
internal sealed class BusyForm : Form
{
    private const int SlowSeconds = 60;
    private const int SlowBarHeight = 56;

    private readonly Label _step = new() { Dock = DockStyle.Top, Height = 34, Font = AppStyle.Font(11.5f), ForeColor = AppStyle.TextSecondary, Text = "준비 중..." };
    private readonly FlowLayoutPanel _slowBar = new()
    {
        Dock = DockStyle.Bottom, Height = SlowBarHeight, FlowDirection = FlowDirection.RightToLeft, WrapContents = false,
        Padding = new Padding(0, 8, 0, 0), Visible = false,
    };
    private readonly System.Windows.Forms.Timer _slowTimer = new() { Interval = SlowSeconds * 1000 };
    private readonly CancellationTokenSource? _cancel;
    private bool _running = true;
    private bool _stopped;   // 사용자가 [그만 기다리기]를 눌러 창을 먼저 닫음

    private BusyForm(string title, string hint, CancellationTokenSource? cancel)
    {
        _cancel = cancel;
        Text = Ui.Title;
        if (AppStyle.AppIcon is { } icon) Icon = icon;
        StartPosition = FormStartPosition.CenterParent;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false; MinimizeBox = false; ControlBox = false;
        ShowInTaskbar = false;
        BackColor = Color.White;
        ClientSize = new Size(560, 190);
        Padding = new Padding(28, 22, 28, 18);

        // 오래 걸릴 때 보일 줄 : 취소할 수 있으면 [그만 기다리기], 아니면 안내 글만
        if (cancel is not null)
        {
            var stop = AppStyle.SecondaryButton("그만 기다리기");
            stop.Height = AppStyle.BtnNormal; AppStyle.FitWidth(stop, 40, 130); stop.Margin = new Padding(0);
            stop.Click += (_, _) => StopWaiting();
            _slowBar.Controls.Add(stop);
            _slowBar.Controls.Add(new Label { AutoSize = true, Font = AppStyle.Font(10.5f), ForeColor = AppStyle.Attn, Text = "오래 걸리고 있어요.", Margin = new Padding(0, 10, 12, 0) });
        }
        else
        {
            _slowBar.FlowDirection = FlowDirection.LeftToRight;
            _slowBar.Controls.Add(new Label
            {
                AutoSize = true, Font = AppStyle.Font(10.5f, true), ForeColor = AppStyle.Attn, Margin = new Padding(0, 6, 0, 0),
                MaximumSize = new Size(500, 0), Text = "오래 걸리고 있어요. 계속 안 끝나면 프로그램을 다시 켜 주세요.",
            });
        }

        Controls.Add(new Label { Dock = DockStyle.Bottom, Height = 26, Font = AppStyle.Font(9.5f), ForeColor = AppStyle.Faint, Text = hint });
        Controls.Add(_slowBar);   // 나중에 넣은 것이 바깥쪽 : 안내 글 아래 맨 밑
        Controls.Add(new ProgressBar { Dock = DockStyle.Top, Height = 14, Style = ProgressBarStyle.Marquee, MarqueeAnimationSpeed = 30 });
        Controls.Add(new Label { Dock = DockStyle.Top, Height = 8 });
        Controls.Add(_step);
        Controls.Add(new Label { Dock = DockStyle.Top, Height = 44, Font = AppStyle.Font(15f, true), ForeColor = AppStyle.TextPrimary, Text = title });

        _slowTimer.Tick += (_, _) =>
        {
            _slowTimer.Stop();
            if (!_running || _slowBar.Visible) return;
            ClientSize = new Size(ClientSize.Width, ClientSize.Height + SlowBarHeight);
            _slowBar.Visible = true;
        };
        FormClosing += (_, e) => { if (_running) e.Cancel = true; };
        FormClosed += (_, _) => { _slowTimer.Stop(); _slowTimer.Dispose(); };
    }

    /// <summary>[그만 기다리기] : 일을 취소하고 창을 먼저 닫는다(일이 취소를 알아챌 때까지 뒤에서 조금 더 돌 수 있음).</summary>
    private void StopWaiting()
    {
        if (!_running || _cancel is null) return;
        try { _cancel.Cancel(); } catch (ObjectDisposedException) { /* 부른 쪽이 이미 정리함 */ }
        _stopped = true;
        _running = false;
        Close();
    }

    /// <summary>
    /// 창을 띄우고 work를 돌린 뒤 닫는다. work의 예외는 창을 닫은 뒤 그대로 던진다.
    /// cancel을 넘기면 60초 뒤 [그만 기다리기]가 보이고, 누르면 cancel을 취소한 뒤 <see cref="OperationCanceledException"/>을 던진다
    /// (work는 cancel.Token을 지켜야 함). 안 넘기면 버튼 없이 안내 글만 보인다.
    /// </summary>
    public static async Task<T> RunAsync<T>(IWin32Window? owner, string title, string hint, Func<IProgress<string>, Task<T>> work,
                                            CancellationTokenSource? cancel = null)
    {
        using var f = new BusyForm(title, hint, cancel);
        // 창을 먼저 닫은 뒤에도 일이 진행 글을 보낼 수 있으니 닫힌 창은 건드리지 않는다
        var progress = new Progress<string>(s => { if (!f.IsDisposed && !f._stopped) f._step.Text = s; });
        Task<T>? task = null;
        f.Shown += async (_, _) =>
        {
            f._slowTimer.Start();
            task = work(progress);
            try { await task; } catch { /* 아래에서 다시 던짐 */ }
            if (f._stopped || f.IsDisposed) return;   // [그만 기다리기]로 이미 닫힘
            f._running = false;
            f.Close();
        };
        f.ShowDialog(owner);
        if (f._stopped)
        {
            // 뒤에서 끝나는 일의 오류는 버린다(다 기다리지 않음) : 관찰하지 않은 예외로 남지 않게
            _ = task?.ContinueWith(t => _ = t.Exception, TaskContinuationOptions.OnlyOnFaulted);
            throw new OperationCanceledException("사용자가 그만 기다리기를 눌렀어요.", cancel!.Token);
        }
        return await task!;
    }
}
