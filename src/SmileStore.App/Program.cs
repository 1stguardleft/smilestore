using SmileStore.App.Forms;

namespace SmileStore.App;

internal static class Program
{
    private static AppHost? _host;

    // 한 번에 하나만 실행 : 같은 PC 사용자 세션 안에서 이 이름의 뮤텍스를 먼저 잡은 프로그램만 뜬다.
    // (두 개를 띄우면 같은 DB·결과 엑셀을 동시에 고쳐 꼬일 수 있음)
    private const string SingleInstanceName = @"Local\SmileStore.App.SingleInstance";

    [STAThread]
    private static int Main(string[] args)
    {
        // 개발자 확인용 : 포탈 [입고 및 조정] 목록 조회만 (plan 10-1, 개발 모드에서만, 화면 없이 끝남)
        if (args.Length > 0 && args[0] == Portal.PortalWarhCheckCommand.Arg)
        {
            try { return Portal.PortalWarhCheckCommand.Run(AppHost.Create(), args.Skip(1).ToList()); }
            catch { return 2; }
        }
        if (args.Length > 0 && args[0] == Portal.PortalWarhCheckCommand.StockArg)
        {
            try { return Portal.PortalWarhCheckCommand.RunStock(AppHost.Create(), args.Skip(1).ToList()); }
            catch { return 2; }
        }
        if (args.Length > 0 && args[0] == Portal.PortalWarhCheckCommand.CloseArg)
        {
            try { return Portal.PortalWarhCheckCommand.RunClose(AppHost.Create(), args.Skip(1).ToList()); }
            catch { return 2; }
        }
        if (args.Length > 0 && args[0] == Portal.PortalWarhCheckCommand.PreviewArg)
        {
            try { return Portal.PortalWarhCheckCommand.RunPreview(AppHost.Create(), args.Skip(1).ToList()); }
            catch { return 2; }
        }

        RunApp();
        return 0;
    }

    private static void RunApp()
    {
        using var single = new Mutex(initiallyOwned: true, SingleInstanceName, out bool createdNew);
        if (!createdNew)
        {
            ApplicationConfiguration.Initialize();
            bool shown = BringExistingToFront();
            MessageBox.Show(
                shown ? "스마일상회 프로그램이 이미 켜져 있어요.\n켜져 있는 창을 앞으로 가져왔어요."
                      : "스마일상회 프로그램이 이미 켜져 있어요.\n아래 작업 표시줄에서 켜져 있는 창을 눌러 주세요.",
                "스마일상회", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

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

        Application.ApplicationExit += (_, _) =>
        {
            _host?.Portal.Close();
            _host?.Log.Info("========== 프로그램 종료 ==========");
        };
        Application.Run(new MainForm(_host));
    }

    /// <summary>이미 켜져 있는 같은 프로그램 창을 앞으로 가져온다(최소화돼 있으면 되살림). 못 찾으면 false.</summary>
    private static bool BringExistingToFront()
    {
        try
        {
            using var me = System.Diagnostics.Process.GetCurrentProcess();
            foreach (var p in System.Diagnostics.Process.GetProcessesByName(me.ProcessName))
            {
                using (p)
                {
                    if (p.Id == me.Id || p.MainWindowHandle == IntPtr.Zero) continue;
                    if (IsIconic(p.MainWindowHandle)) ShowWindow(p.MainWindowHandle, 9); // SW_RESTORE
                    SetForegroundWindow(p.MainWindowHandle);
                    return true;
                }
            }
        }
        catch { /* 창을 못 가져와도 안내만 하면 된다 */ }
        return false;
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr hWnd);
    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);
    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern bool IsIconic(IntPtr hWnd);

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
