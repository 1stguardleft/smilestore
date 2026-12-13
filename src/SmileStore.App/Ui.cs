using SmileStore.Core.DbPull;
using SmileStore.Core.Firebird;
using SmileStore.Core.Logging;
using SmileStore.Core.Portal;
using SmileStore.Core.Reconcile;

namespace SmileStore.App;

/// <summary>화면 공통 도우미. 작업 단위 예외 처리와 쉬운 한글 안내를 담당한다.</summary>
internal static class Ui
{
    public const string Title = "스마일상회";

    // 안내 창은 AntdUI.Modal(2026-12-11). 띄울 창(Form)을 못 찾으면(시작 전 오류 등) 윈도우 기본 메시지 창.
    public static void Info(IWin32Window? owner, string msg) => Show(owner, msg, AntdUI.TType.Info, MessageBoxIcon.Information);

    public static void Warn(IWin32Window? owner, string msg) => Show(owner, msg, AntdUI.TType.Warn, MessageBoxIcon.Warning);

    public static void Error(IWin32Window? owner, string msg) => Show(owner, msg, AntdUI.TType.Error, MessageBoxIcon.Error);

    public static bool Confirm(IWin32Window? owner, string msg)
    {
        var form = FormOf(owner);
        if (form is null)
            return MessageBox.Show(owner, msg, Title, MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes;
        var cfg = Config(form, msg, AntdUI.TType.Info);
        cfg.OkText = "예";
        cfg.CancelText = "아니요";
        // [예] [아니요] 버튼 너비를 같게 (글자 길이대로 늘어나지 않게)
        cfg.OnButtonStyle = (id, btn) =>
        {
            btn.AutoSizeMode = AntdUI.TAutoSize.None;
            btn.Width = btn.LogicalToDeviceUnits(110);   // 화면 배율이 커도 글자가 잘리지 않게
        };
        return AntdUI.Modal.open(cfg) == DialogResult.OK;
    }

    /// <summary>
    /// 버튼 여러 개 중 고르기. 고른 버튼 순서(0부터)를 돌려주고, 창을 닫거나 [취소]면 -1.
    /// 마지막 버튼이 [취소] 역할(Esc). 버튼은 같은 너비.
    /// </summary>
    public static int Choose(IWin32Window? owner, string msg, params string[] buttons)
    {
        using var f = new Form
        {
            Text = Title, FormBorderStyle = FormBorderStyle.FixedDialog, MaximizeBox = false, MinimizeBox = false,
            StartPosition = FormStartPosition.CenterParent, ShowInTaskbar = false, BackColor = Color.White,
            Font = AppStyle.Font(11f), AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
        };
        if (AppStyle.AppIcon is { } icon) f.Icon = icon;
        // 여백은 root 안쪽에 둔다(Form.Padding은 도킹하지 않은 컨트롤에 안 먹어 글·버튼이 왼쪽 끝에 붙었음, 2026-12-13)
        var root = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false, Padding = new Padding(28, 22, 28, 20) };
        var text = new Label { Text = msg, AutoSize = true, MaximumSize = new Size(f.LogicalToDeviceUnits(520), 0), Margin = new Padding(0, 0, 0, 18) };
        root.Controls.Add(text);
        var bar = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0) };
        int result = -1;
        for (int i = 0; i < buttons.Length; i++)
        {
            int index = i;
            var b = i == buttons.Length - 1 ? AppStyle.SecondaryButton(buttons[i]) : AppStyle.PineButton(buttons[i]);
            b.Height = 44; b.Width = f.LogicalToDeviceUnits(150); b.Margin = new Padding(i == 0 ? 0 : 8, 0, 0, 0);
            b.Click += (_, _) => { result = index == buttons.Length - 1 ? -1 : index; f.Close(); };
            bar.Controls.Add(b);
        }
        root.Controls.Add(bar);
        // 버튼 묶음은 가운데 : 글이 더 넓으면 남는 너비의 절반만큼 왼쪽을 띄운다
        int gap = text.PreferredSize.Width - bar.PreferredSize.Width;
        if (gap > 0) bar.Margin = new Padding(gap / 2, 0, 0, 0);
        f.Controls.Add(root);
        f.KeyPreview = true;
        f.KeyDown += (_, e) => { if (e.KeyCode == Keys.Escape) f.Close(); };
        f.ShowDialog(FormOf(owner) ?? owner);
        return result;
    }

    private static void Show(IWin32Window? owner, string msg, AntdUI.TType icon, MessageBoxIcon fallback)
    {
        var form = FormOf(owner);
        if (form is null) { MessageBox.Show(owner, msg, Title, MessageBoxButtons.OK, fallback); return; }
        var cfg = Config(form, msg, icon);
        cfg.CancelText = null;   // [확인] 하나만
        AntdUI.Modal.open(cfg);
    }

    private static AntdUI.Modal.Config Config(Form form, string msg, AntdUI.TType icon)
    {
        Controls.AntdKit.EnsureTheme();
        return new AntdUI.Modal.Config(form, Title, msg, icon)
        {
            Font = AppStyle.Font(11f),
            OkFont = AppStyle.Font(11f, true),
            CancelFont = AppStyle.Font(11f),
            OkText = "확인",
            Width = 480,
            BtnHeight = 44,
            MaskClosable = false,   // 바깥을 눌러 실수로 닫히지 않게
        };
    }

    private static Form? FormOf(IWin32Window? owner) => owner switch
    {
        Form f when f.IsHandleCreated && f.Visible => f,
        Control c => c.FindForm() is { IsHandleCreated: true, Visible: true } f2 ? f2 : null,
        _ => Form.ActiveForm,
    };

    /// <summary>
    /// 작업을 실행하고, 알려진 안내용 예외는 쉬운 메시지로, 그 외는 일반 안내 + 로그로 처리한다.
    /// 성공하면 true.
    /// </summary>
    public static bool RunSafe(IWin32Window? owner, AppLog? log, string actionName, Action action)
    {
        try
        {
            action();
            return true;
        }
        // 안내용 예외도 사용자에게 어떤 안내가 나갔는지 로그에 남긴다
        catch (ReconcileException ex) { LogNotice(log, actionName, ex); Warn(owner, ex.Message); }
        catch (DbPullException ex) { LogNotice(log, actionName, ex); Warn(owner, ex.Message); }
        catch (PanmaeReadException ex) { LogNotice(log, actionName, ex); Warn(owner, ex.Message); }
        catch (SevenDataException ex) { LogNotice(log, actionName, ex); Warn(owner, ex.Message); }
        catch (OperationCanceledException) { log?.Info($"[{actionName}] 사용자가 취소"); }
        catch (Exception ex)
        {
            log?.Error($"[{actionName}] 오류", ex);
            Error(owner,
                $"{actionName} 중 문제가 발생했습니다.\n\n{ex.Message}\n\n" +
                "문제가 계속되면 개발자에게 logs 폴더의 기록을 전달해 주세요.");
        }
        return false;
    }

    private static void LogNotice(AppLog? log, string actionName, Exception ex) =>
        log?.Warn($"[{actionName}] 사용자 안내: {ex.Message.Replace('\n', ' ')}");

    public static void OpenFolder(string path)
    {
        try
        {
            Directory.CreateDirectory(path);
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
            {
                FileName = path,
                UseShellExecute = true,
            });
        }
        catch { /* 폴더 열기 실패는 무시 */ }
    }

    public static void OpenFile(string path)
    {
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
            {
                FileName = path,
                UseShellExecute = true,
            });
        }
        catch { /* 무시 */ }
    }
}
