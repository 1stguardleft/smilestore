using SmileStore.App.Diagnostics;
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

        // 세븐 매장 주소 넣기 일괄 작업 (2026-12-16, 화면 없이 끝남)
        if (args.Length > 0 && args[0] == Batch.StoreAddressCommand.Arg)
        {
            try { return Batch.StoreAddressCommand.Run(AppHost.Create(), args.Skip(1).ToList()); }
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
        AppDomain.CurrentDomain.UnhandledException += (_, e) => HandleGlobal(e.ExceptionObject as Exception, e.IsTerminating);

        try
        {
            _host = AppHost.Create();
        }
        catch (Exception ex)
        {
            // 아직 로그가 없을 때라 시작 오류는 exe 옆 logs 폴더에 따로 남긴다(UI 점검 2026-12-15)
            string? saved = null;
            try
            {
                var dir = Path.Combine(AppContext.BaseDirectory, "logs");
                Directory.CreateDirectory(dir);
                saved = Path.Combine(dir, "시작오류.txt");
                File.AppendAllText(saved, $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] 시작 실패\r\n{ex}\r\n\r\n");
            }
            catch { saved = null; }
            MessageBox.Show(
                "프로그램을 시작하지 못했어요.\n\n컴퓨터를 다시 켠 뒤 한 번 더 열어 보고, 또 안 되면 개발자에게 알려 주세요." +
                (saved is null ? "" : $"\n\n(기록 : {saved})"),
                "스마일상회", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return;
        }

        Application.ApplicationExit += (_, _) =>
        {
            AppWatch.Stop();
            _host?.Portal.Close();
            _host?.Log.Info("========== 프로그램 종료 ==========");
        };
        var main = new MainForm(_host);
        // 화면 멈춤·비정상 종료·자원 부족 감시 (2026-12-16)
        try { AppWatch.Start(_host.Log, main); }
        catch (Exception ex) { _host.Log.Error("멈춤 감시 시작 실패(프로그램은 계속)", ex); }
        Application.Run(main);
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

    // 기술 메시지(ex.Message)는 로그에만 남기고 창에는 할 일만 쓴다(UI 점검 2026-12-15)
    private static void HandleGlobal(Exception? ex, bool terminating = false)
    {
        try { _host?.Log.Error((terminating ? "처리되지 않은 오류(프로그램 종료)" : "처리되지 않은 오류") + AppWatch.Context(), ex); } catch { }
        MessageBox.Show(
            terminating
                ? "예상치 못한 문제가 생겨 프로그램이 꺼져요.\n\n다시 켠 뒤 하던 작업을 한 번 더 해 주세요.\n또 생기면 [문제 기록] 화면을 사진 찍어 보내 주세요."
                : "예상치 못한 문제가 생겼어요.\n\n하던 작업을 한 번 더 해 보고,\n또 생기면 왼쪽 메뉴 [문제 기록] 화면을 사진 찍어 보내 주세요.",
            "스마일상회", MessageBoxButtons.OK, MessageBoxIcon.Warning);
    }
}
