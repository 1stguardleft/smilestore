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

    /// <summary>고르기 창 버튼 종류 : 보통(흰색) / 권장(초록) / 위험(빨강, 지우기·데이터 바꾸기).</summary>
    public enum ChoiceKind { Normal, Recommended, Danger }

    /// <summary>고르기 창 버튼 하나.</summary>
    public readonly record struct Choice(string Text, ChoiceKind Kind = ChoiceKind.Normal);

    /// <summary>
    /// 버튼 여러 개 중 고르기(옛 모양 호환). 마지막 버튼이 [취소] 역할, 나머지는 권장(초록).
    /// 새 코드는 제목·버튼 종류를 받는 아래 함수를 쓴다.
    /// </summary>
    public static int Choose(IWin32Window? owner, string msg, params string[] buttons)
        => Choose(owner, Title, msg, buttons[^1],
            buttons[..^1].Select(b => new Choice(b, ChoiceKind.Recommended)).ToArray());

    /// <summary>
    /// 고르기 창(UI 점검 2026-12-15). 제목에 질문 요지, 위험한 선택지는 빨강, 처음 포커스와 Esc·Enter 기본은 [취소].
    /// 고른 선택지 순서(0부터)를 돌려주고, [취소]·창 닫기면 -1.
    /// 크기는 모두 픽셀 고정(글꼴도 픽셀 고정이라 화면 배율과 관계없이 비율이 같음, AppStyle.Font).
    /// </summary>
    public static int Choose(IWin32Window? owner, string title, string msg, string cancelText, params Choice[] choices)
    {
        using var f = new Form
        {
            Text = string.IsNullOrWhiteSpace(title) ? Title : title,
            FormBorderStyle = FormBorderStyle.FixedDialog, MaximizeBox = false, MinimizeBox = false,
            StartPosition = FormStartPosition.CenterParent, ShowInTaskbar = false, BackColor = Color.White,
            Font = AppStyle.Font(11f), AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
        };
        if (AppStyle.AppIcon is { } icon) f.Icon = icon;
        // 여백은 root 안쪽에 둔다(Form.Padding은 도킹하지 않은 컨트롤에 안 먹음, 2026-12-13)
        var root = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false, Padding = new Padding(28, 24, 28, 22) };
        // 첫 줄은 질문(굵게), 나머지는 설명
        var lines = msg.Split('\n', 2);
        var head = new Label { Text = lines[0], AutoSize = true, MaximumSize = new Size(560, 0), Font = AppStyle.Font(12.5f, true), ForeColor = AppStyle.TextPrimary, Margin = new Padding(0, 0, 0, 10) };
        root.Controls.Add(head);
        if (lines.Length > 1 && lines[1].Trim().Length > 0)
            root.Controls.Add(new Label { Text = lines[1].Trim('\n'), AutoSize = true, MaximumSize = new Size(560, 0), Font = AppStyle.Font(11f), ForeColor = AppStyle.TextSecondary, Margin = new Padding(0, 0, 0, 6) });

        var bar = new FlowLayoutPanel { AutoSize = true, WrapContents = false, FlowDirection = FlowDirection.LeftToRight, Margin = new Padding(0, 16, 0, 0) };
        int result = -1;
        var cancel = AppStyle.SecondaryButton(cancelText);
        cancel.Font = AppStyle.Font(11f);
        cancel.Click += (_, _) => { result = -1; f.Close(); };
        for (int i = 0; i < choices.Length; i++)
        {
            int index = i;
            var c = choices[i];
            var b = c.Kind switch
            {
                ChoiceKind.Danger => AppStyle.DangerButton(c.Text),
                ChoiceKind.Recommended => AppStyle.PineButton(c.Text),
                _ => AppStyle.SecondaryButton(c.Text),
            };
            b.Font = AppStyle.Font(11f, c.Kind != ChoiceKind.Normal);
            b.Height = 44; AppStyle.FitWidth(b, 40, 120); b.Margin = new Padding(8, 0, 0, 0);
            b.Click += (_, _) => { result = index; f.Close(); };
            bar.Controls.Add(b);
        }
        cancel.Height = 44; AppStyle.FitWidth(cancel, 40, 100); cancel.Margin = new Padding(8, 0, 0, 0);
        bar.Controls.Add(cancel);   // [취소]는 맨 오른쪽(윈도우 관례), 처음 포커스
        root.Controls.Add(bar);
        // 버튼 묶음은 오른쪽 정렬 : 글이 더 넓으면 남는 너비만큼 왼쪽을 띄운다
        int textW = root.Controls.Cast<Control>().Where(c => c != bar).Max(c => c.PreferredSize.Width);
        int gap = textW - bar.PreferredSize.Width;
        if (gap > 0) bar.Margin = new Padding(gap, 16, 0, 0);
        f.Controls.Add(root);
        f.KeyPreview = true;
        f.KeyDown += (_, e) => { if (e.KeyCode == Keys.Escape) { result = -1; f.Close(); } };
        f.Shown += (_, _) => cancel.Focus();   // 잘못 Enter를 눌러도 아무 일 없게
        f.ShowDialog(FormOf(owner) ?? owner);
        return result;
    }

    /// <summary>되돌리기 어려운 일(지우기·데이터 바꾸기) 확인 : 빨간 실행 버튼 + [취소](기본). 고르면 true.</summary>
    public static bool ConfirmDanger(IWin32Window? owner, string title, string msg, string okText, string cancelText = "취소")
        => Choose(owner, title, msg, cancelText, new Choice(okText, ChoiceKind.Danger)) == 0;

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
        var watch = Diagnostics.AppWatch.BeginAction(actionName);   // 멈춤·오류 때 "하던 작업"으로 적힘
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
            log?.Error($"[{actionName}] 오류" + Diagnostics.AppWatch.Context(), ex);
            Error(owner,
                $"{actionName} 중 문제가 생겼어요.\n\n" +
                "한 번 더 해 보고, 또 생기면 왼쪽 메뉴 [문제 기록] 화면을 사진 찍어 보내 주세요.");
        }
        finally { Diagnostics.AppWatch.EndAction(actionName, watch); }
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
