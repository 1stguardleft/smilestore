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

    public static void Info(IWin32Window? owner, string msg)
        => MessageBox.Show(owner, msg, Title, MessageBoxButtons.OK, MessageBoxIcon.Information);

    public static void Warn(IWin32Window? owner, string msg)
        => MessageBox.Show(owner, msg, Title, MessageBoxButtons.OK, MessageBoxIcon.Warning);

    public static void Error(IWin32Window? owner, string msg)
        => MessageBox.Show(owner, msg, Title, MessageBoxButtons.OK, MessageBoxIcon.Error);

    public static bool Confirm(IWin32Window? owner, string msg)
        => MessageBox.Show(owner, msg, Title, MessageBoxButtons.YesNo, MessageBoxIcon.Question)
           == DialogResult.Yes;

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
