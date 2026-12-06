using SmileStore.App.Forms;

namespace SmileStore.App;

internal static class Program
{
    private static AppHost? _host;

    [STAThread]
    private static void Main()
    {
        ApplicationConfiguration.Initialize();

        // 전역 예외 처리: 오류가 나도 프로그램이 죽지 않고 쉬운 안내 + 로그 기록.
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
        Application.ThreadException += (_, e) => HandleGlobal(e.Exception);
        AppDomain.CurrentDomain.UnhandledException += (_, e) => HandleGlobal(e.ExceptionObject as Exception);

        try
        {
            _host = AppHost.Create();
        }
        catch (Exception ex)
        {
            MessageBox.Show(
                "프로그램을 시작하지 못했습니다.\n\n" + ex.Message,
                "스마일상회", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return;
        }

        Application.ApplicationExit += (_, _) => _host?.Log.Info("========== 프로그램 종료 ==========");
        Application.Run(new MainForm(_host));
    }

    private static void HandleGlobal(Exception? ex)
    {
        try { _host?.Log.Error("처리되지 않은 오류", ex); } catch { }
        MessageBox.Show(
            "예상치 못한 오류가 발생했습니다.\n잠시 후 다시 시도해 주세요.\n\n" +
            (ex?.Message ?? "알 수 없는 오류") +
            "\n\n문제가 계속되면 개발자에게 logs 폴더의 기록을 전달해 주세요.",
            "스마일상회", MessageBoxButtons.OK, MessageBoxIcon.Warning);
    }
}
