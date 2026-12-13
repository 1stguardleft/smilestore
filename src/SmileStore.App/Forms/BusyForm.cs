namespace SmileStore.App.Forms;

/// <summary>
/// 화면 가운데 "가져오는 중" 창 (2026-12-11) : 일(work)이 끝나면 저절로 닫힌다. 끝날 때까지 닫을 수 없다.
/// 결과·오류는 부른 쪽이 받아서 보여 준다(RunAsync가 work의 결과를 돌려주거나 예외를 그대로 던짐).
/// </summary>
internal sealed class BusyForm : Form
{
    private readonly Label _step = new() { Dock = DockStyle.Top, Height = 34, Font = AppStyle.Font(11.5f), ForeColor = AppStyle.TextSecondary, Text = "준비 중..." };
    private bool _running = true;

    private BusyForm(string title, string hint)
    {
        Text = Ui.Title;
        if (AppStyle.AppIcon is { } icon) Icon = icon;
        StartPosition = FormStartPosition.CenterParent;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false; MinimizeBox = false; ControlBox = false;
        ShowInTaskbar = false;
        BackColor = Color.White;
        ClientSize = new Size(560, 190);
        Padding = new Padding(28, 22, 28, 18);
        Controls.Add(new Label { Dock = DockStyle.Bottom, Height = 26, Font = AppStyle.Font(9.5f), ForeColor = AppStyle.Faint, Text = hint });
        Controls.Add(new ProgressBar { Dock = DockStyle.Top, Height = 14, Style = ProgressBarStyle.Marquee, MarqueeAnimationSpeed = 30 });
        Controls.Add(new Label { Dock = DockStyle.Top, Height = 8 });
        Controls.Add(_step);
        Controls.Add(new Label { Dock = DockStyle.Top, Height = 44, Font = AppStyle.Font(15f, true), ForeColor = AppStyle.TextPrimary, Text = title });
        FormClosing += (_, e) => { if (_running) e.Cancel = true; };
    }

    /// <summary>창을 띄우고 work를 돌린 뒤 닫는다. work의 예외는 창을 닫은 뒤 그대로 던진다.</summary>
    public static async Task<T> RunAsync<T>(IWin32Window? owner, string title, string hint, Func<IProgress<string>, Task<T>> work)
    {
        using var f = new BusyForm(title, hint);
        var progress = new Progress<string>(s => f._step.Text = s);
        Task<T>? task = null;
        f.Shown += async (_, _) =>
        {
            task = work(progress);
            try { await task; } catch { /* 아래에서 다시 던짐 */ }
            f._running = false;
            f.Close();
        };
        f.ShowDialog(owner);
        return await task!;
    }
}
