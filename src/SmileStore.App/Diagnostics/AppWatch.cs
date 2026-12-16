using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;
using SmileStore.Core.Logging;

namespace SmileStore.App.Diagnostics;

/// <summary>
/// 멈춤·비정상 종료·자원 부족을 잡아 logs에 남긴다 (2026-12-16 사용자 요청 : 발주서 작성 중 화면이 멈췄는데 기록이 없었음).
/// <list type="bullet">
/// <item>화면 멈춤 : 뒤에서 0.5초마다 화면(UI 스레드)에 신호를 보내 5초 넘게 답이 없으면 [WARN]으로 그때 화면·하던 작업·
///       최근 동작·메모리·핸들 수를 남기고, 풀리면 몇 초 멈췄는지 남긴다. 20초 넘게 멈추면 한 번(실행마다)
///       logs\멈춤기록\*.dmp(개발자 분석용, 최근 2개만 보관)를 만든다.</item>
/// <item>비정상 종료 : 실행 중 표시 파일(logs\실행중.txt)을 두고 정상 종료 때 지운다. 다음 시작 때 남아 있으면
///       (작업 관리자로 끄기·멈춘 채 끄기·전원 꺼짐·프로그램 강제 종료) [WARN]으로 남긴다.</item>
/// <item>최근 동작 : 클릭·특수 키·화면 이동·작업 시작/끝을 메모리에만 40개 모아 두었다가 멈춤·오류 때 함께 적는다.
///       글자 키는 내용 없이 "글자 입력"으로만 적는다(비밀번호 등).</item>
/// </list>
/// </summary>
internal static class AppWatch
{
    private const int TickMs = 500;
    private const int HangWarnMs = 5000;
    private const int HangDumpMs = 20000;
    private const int KeepDumps = 2;
    private const int TrailMax = 40;

    private static readonly object Gate = new();
    private static readonly LinkedList<TrailItem> Trail = new();
    private static AppLog? _log;
    private static Control? _ui;
    private static Thread? _thread;
    private static volatile bool _stop;
    private static string _markerPath = "";
    private static string _dumpDir = "";
    private static DateTime _startedAt;
    private static string _screen = "(시작)";
    private static string? _action;

    // 멈춤 감시 상태 (Gate로 보호)
    private static bool _pending;
    private static long _pingSent;
    private static bool _warned;
    private static readonly Stopwatch Clock = Stopwatch.StartNew();

    private sealed class TrailItem(DateTime time, string text)
    {
        public DateTime Time = time;
        public readonly string Text = text;
        public int Count = 1;
    }

    // ------------------------------------------------------------------ 기록용 (어느 스레드에서나)

    /// <summary>최근 동작에 한 줄 더한다(같은 내용이 이어지면 "×n"으로 묶음). 파일에는 멈춤·오류 때만 적힌다.</summary>
    public static void Note(string text)
    {
        lock (Gate)
        {
            if (Trail.Last is { } last && last.Value.Text == text) { last.Value.Count++; last.Value.Time = DateTime.Now; return; }
            Trail.AddLast(new TrailItem(DateTime.Now, text));
            while (Trail.Count > TrailMax) Trail.RemoveFirst();
        }
    }

    public static void SetScreen(string caption)
    {
        _screen = caption;
        Note($"화면 이동: {caption}");
    }

    /// <summary>작업(Ui.RunSafe) 시작. 돌려받은 값을 <see cref="EndAction"/>에 넘긴다.</summary>
    public static (string? Prev, long Start) BeginAction(string name)
    {
        Note($"작업 시작: {name}");
        var prev = _action;
        _action = name;
        return (prev, Clock.ElapsedMilliseconds);
    }

    public static void EndAction(string name, (string? Prev, long Start) token)
    {
        _action = token.Prev;
        long ms = Clock.ElapsedMilliseconds - token.Start;
        if (ms >= 1000) Note($"작업 끝: {name} ({ms / 1000.0:0.0}초)");
    }

    /// <summary>멈춤·오류 기록에 붙이는 상황 설명(들여쓴 여러 줄 : 문제 기록 화면에서 '자세히'로 보임).</summary>
    public static string Context()
    {
        var sb = new StringBuilder();
        sb.Append("\n    화면: ").Append(_screen).Append(" / 하던 작업: ").Append(_action ?? "없음");
        sb.Append("\n    ").Append(Resources());
        lock (Gate)
        {
            if (Trail.Count > 0) sb.Append("\n    최근 동작 (오래된 것부터):");
            foreach (var t in Trail)
                sb.Append("\n      ").Append(t.Time.ToString("HH:mm:ss.f")).Append("  ").Append(t.Text)
                  .Append(t.Count > 1 ? $"  ×{t.Count}" : "");
        }
        return sb.ToString();
    }

    // ------------------------------------------------------------------ 시작·끝

    public static void Start(AppLog log, Control ui)
    {
        _log = log;
        _ui = ui;
        _startedAt = DateTime.Now;
        _markerPath = Path.Combine(log.LogDirectory, "실행중.txt");
        _dumpDir = Path.Combine(log.LogDirectory, "멈춤기록");

        try
        {
            if (File.Exists(_markerPath))
            {
                var before = File.ReadAllText(_markerPath).Trim().Replace("\r", "").Replace("\n", "\n    ");
                log.Warn("지난번 프로그램이 정상으로 끝나지 않았어요 (작업 관리자로 끄기·멈춘 채 끄기·전원 꺼짐·갑자기 꺼짐 중 하나)" +
                         $"\n    지난 실행: {before}");
            }
        }
        catch { /* 표시 파일을 못 읽어도 계속 */ }
        WriteMarker("정상");

        Application.AddMessageFilter(new InputTrail());
        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            try { log.Error("뒤에서 하던 작업의 오류(처리되지 않음)" + Context(), e.Exception); } catch { }
            e.SetObserved();
        };

        _thread = new Thread(Loop) { IsBackground = true, Name = "AppWatch" };
        _thread.Start();
    }

    /// <summary>정상 종료 : 감시를 멈추고 실행 중 표시를 지운다.</summary>
    public static void Stop()
    {
        _stop = true;
        try { if (_markerPath.Length > 0) File.Delete(_markerPath); } catch { }
    }

    private static void WriteMarker(string state)
    {
        try
        {
            File.WriteAllText(_markerPath,
                $"시작 {_startedAt:yyyy-MM-dd HH:mm:ss} / 마지막 확인 {DateTime.Now:yyyy-MM-dd HH:mm:ss} / 상태 {state} / 화면 {_screen} / 하던 작업 {_action ?? "없음"}",
                new UTF8Encoding(false));
        }
        catch { }
    }

    // ------------------------------------------------------------------ 감시 스레드

    private static void Loop()
    {
        long lastTick = Clock.ElapsedMilliseconds;
        long lastMinute = lastTick;
        bool dumpedThisRun = false;
        var resWarned = new HashSet<string>();

        while (!_stop)
        {
            Thread.Sleep(TickMs);
            try
            {
                long now = Clock.ElapsedMilliseconds;
                bool slept = now - lastTick > 5000;   // 절전·최대 절전에서 깬 것 : 그동안은 멈춤으로 보지 않는다
                lastTick = now;

                bool warnNow = false, dumpNow = false;
                long waited = 0;
                lock (Gate)
                {
                    if (slept && _pending) _pingSent = now;
                    if (!_pending)
                    {
                        if (_ui is { IsHandleCreated: true, IsDisposed: false } ui)
                        {
                            _pending = true;
                            _pingSent = now;
                            try { ui.BeginInvoke(Pong); }
                            catch { _pending = false; }   // 끝나는 중
                        }
                    }
                    else
                    {
                        waited = now - _pingSent;
                        if (!_warned && waited >= HangWarnMs) { _warned = true; warnNow = true; }
                        if (_warned && !dumpedThisRun && waited >= HangDumpMs) { dumpedThisRun = true; dumpNow = true; }
                    }
                }

                if (warnNow)
                {
                    _log?.Warn($"화면 멈춤 : {waited / 1000}초 넘게 화면이 응답하지 않아요 (풀리면 다시 적어요)" + Context());
                    WriteMarker("화면 멈춤 중");
                }
                if (dumpNow) WriteDump(waited);

                if (now - lastMinute >= 60_000)
                {
                    lastMinute = now;
                    bool hung;
                    lock (Gate) hung = _warned;
                    if (!hung) WriteMarker("정상");
                    CheckResources(resWarned);
                }
            }
            catch { /* 감시가 프로그램을 멈추게 하지 않는다 */ }
        }
    }

    /// <summary>화면(UI 스레드)에서 실행됨 : 신호에 답함.</summary>
    private static void Pong()
    {
        long waited;
        bool wasHung;
        lock (Gate)
        {
            waited = Clock.ElapsedMilliseconds - _pingSent;
            wasHung = _warned;
            _pending = false;
            _warned = false;
        }
        if (wasHung)
        {
            _log?.Warn($"화면 멈춤 풀림 : 약 {waited / 1000.0:0.0}초 동안 응답하지 않았어요 (화면 {_screen})");
            WriteMarker("정상");
        }
    }

    // ------------------------------------------------------------------ 자원

    private static string Resources()
    {
        try
        {
            using var p = Process.GetCurrentProcess();
            int gdi = GetGuiResources(p.Handle, 0), user = GetGuiResources(p.Handle, 1);
            return $"메모리 {p.PrivateMemorySize64 / (1024 * 1024)}MB (관리 {GC.GetTotalMemory(false) / (1024 * 1024)}MB) / " +
                   $"GDI {gdi} · USER {user} (한도 10000) / 핸들 {p.HandleCount} / 스레드 {p.Threads.Count}";
        }
        catch (Exception ex) { return $"자원 정보 못 읽음: {ex.Message}"; }
    }

    /// <summary>창 자원(GDI·USER)이나 메모리가 한도에 가까우면 한 번씩만 알린다(한도를 넘으면 화면이 안 그려지거나 멈춤).</summary>
    private static void CheckResources(HashSet<string> warned)
    {
        using var p = Process.GetCurrentProcess();
        int gdi = GetGuiResources(p.Handle, 0), user = GetGuiResources(p.Handle, 1);
        long mb = p.PrivateMemorySize64 / (1024 * 1024);
        void Warn(string key, bool hit, string text)
        {
            if (hit && warned.Add(key)) _log?.Warn(text + Context());
        }
        Warn("gdi5", gdi >= 5000, $"창 자원(GDI)이 많아요 : {gdi}개 (한도 10000)");
        Warn("gdi8", gdi >= 8000, $"창 자원(GDI)이 한도에 가까워요 : {gdi}개 (한도 10000)");
        Warn("user5", user >= 5000, $"창 자원(USER)이 많아요 : {user}개 (한도 10000)");
        Warn("user8", user >= 8000, $"창 자원(USER)이 한도에 가까워요 : {user}개 (한도 10000)");
        Warn("mem1", mb >= 1200, $"메모리를 많이 써요 : {mb}MB (32비트 프로그램)");
    }

    // ------------------------------------------------------------------ 멈춤 덤프

    /// <summary>
    /// 멈춘 그 순간의 프로그램 상태(어느 코드에서 멈췄는지)를 파일로 남긴다. 개발자가 Visual Studio·dotnet-dump로 연다.
    /// procdump -mp 와 같은 종류(이미지 제외, 관리 힙 포함). 디스크가 2GB 미만이면 만들지 않음.
    /// </summary>
    private static void WriteDump(long waited)
    {
        if (Debugger.IsAttached) return;
        try
        {
            Directory.CreateDirectory(_dumpDir);
            if (new DriveInfo(Path.GetPathRoot(Path.GetFullPath(_dumpDir))!).AvailableFreeSpace < 2L * 1024 * 1024 * 1024)
            {
                _log?.Warn("화면 멈춤 덤프를 만들지 않았어요 : 디스크 남은 공간이 2GB보다 적어요");
                return;
            }
            var path = Path.Combine(_dumpDir, $"멈춤_{DateTime.Now:yyyyMMdd_HHmmss}.dmp");
            const uint type = 0x00000001 /* DataSegs */ | 0x00000004 /* HandleData */ | 0x00000020 /* UnloadedModules */
                              | 0x00000200 /* PrivateReadWriteMemory */ | 0x00000800 /* FullMemoryInfo */ | 0x00001000 /* ThreadInfo */;
            bool ok;
            using (var p = Process.GetCurrentProcess())
            using (var fs = new FileStream(path, FileMode.Create, FileAccess.ReadWrite, FileShare.None))
                ok = MiniDumpWriteDump(p.Handle, (uint)p.Id, fs.SafeFileHandle, type, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
            if (!ok)
            {
                int err = Marshal.GetLastWin32Error();
                try { File.Delete(path); } catch { }
                _log?.Warn($"화면 멈춤 덤프를 만들지 못했어요 (오류 {err})");
                return;
            }
            _log?.Warn($"화면 멈춤 덤프를 남겼어요 ({waited / 1000}초째 멈춤) : {path} ({new FileInfo(path).Length / (1024 * 1024)}MB, 개발자에게 이 파일을 보내 주세요)");
            foreach (var old in new DirectoryInfo(_dumpDir).GetFiles("*.dmp").OrderByDescending(f => f.CreationTime).Skip(KeepDumps))
                try { old.Delete(); } catch { }
        }
        catch (Exception ex) { _log?.Error("화면 멈춤 덤프 만들기 실패", ex); }
    }

    // ------------------------------------------------------------------ 입력 기록

    /// <summary>클릭·특수 키를 최근 동작에 적는다(메시지를 막지 않음).</summary>
    private sealed class InputTrail : IMessageFilter
    {
        private const int WM_KEYDOWN = 0x100, WM_SYSKEYDOWN = 0x104, WM_LBUTTONDOWN = 0x201, WM_RBUTTONDOWN = 0x204, WM_LBUTTONDBLCLK = 0x203;

        public bool PreFilterMessage(ref Message m)
        {
            try
            {
                switch (m.Msg)
                {
                    case WM_LBUTTONDOWN or WM_RBUTTONDOWN or WM_LBUTTONDBLCLK:
                        Note($"{(m.Msg == WM_RBUTTONDOWN ? "오른쪽 클릭" : m.Msg == WM_LBUTTONDBLCLK ? "두 번 클릭" : "클릭")}: {Describe(m.HWnd, m.LParam)}");
                        break;
                    case WM_KEYDOWN or WM_SYSKEYDOWN:
                        var key = (Keys)(int)(long)m.WParam & Keys.KeyCode;
                        var mods = Control.ModifierKeys;
                        if (key is Keys.ControlKey or Keys.ShiftKey or Keys.Menu or Keys.ProcessKey or Keys.HanguelMode) break;
                        bool special = (mods & (Keys.Control | Keys.Alt)) != 0
                                       || key is Keys.Enter or Keys.Tab or Keys.Escape or Keys.Delete or Keys.Back
                                       || key is >= Keys.F1 and <= Keys.F12
                                       || key is Keys.Up or Keys.Down or Keys.Left or Keys.Right or Keys.PageUp or Keys.PageDown or Keys.Home or Keys.End;
                        var where = Describe(m.HWnd, IntPtr.Zero);
                        Note(special ? $"키 {(mods != Keys.None ? mods.ToString().Replace(", ", "+") + "+" : "")}{key}: {where}" : $"글자 입력: {where}");
                        break;
                }
            }
            catch { }
            return false;
        }

        /// <summary>"화면 › 컨트롤(글자)" 모양. 입력칸 내용은 적지 않는다.</summary>
        private static string Describe(IntPtr hwnd, IntPtr lParam)
        {
            var c = Control.FromChildHandle(hwnd);
            if (c is null) return "(다른 창)";
            string what = c.GetType().Name;
            if (c is ButtonBase or Label || what.Contains("Button") || what.Contains("NavItem") || what.Contains("Tabs") || what.Contains("Checkbox"))
            {
                var t = c.Text.Replace("\n", " ").Trim();
                if (t.Length > 0) what += $"({(t.Length > 30 ? t[..30] + "…" : t)})";
            }
            if (c is DataGridView g && lParam != IntPtr.Zero)
            {
                int v = (int)(long)lParam;
                var hit = g.HitTest((short)(v & 0xFFFF), (short)((v >> 16) & 0xFFFF));
                if (hit.RowIndex >= 0 || hit.ColumnIndex >= 0) what += $"[줄 {hit.RowIndex + 1}, 칸 {hit.ColumnIndex + 1}]";
            }
            // 어느 화면·창인지 : 가장 가까운 화면(UserControl)이나 창(Form)
            string? owner = null;
            for (var p = c.Parent; p is not null; p = p.Parent)
            {
                if (p is UserControl || p is Form) { owner = p is Form f ? $"창 '{f.Text}'" : p.GetType().Name; break; }
            }
            return owner is null ? what : $"{owner} › {what}";
        }
    }

    [DllImport("user32.dll")] private static extern int GetGuiResources(IntPtr hProcess, int uiFlags);

    [DllImport("dbghelp.dll", SetLastError = true)]
    private static extern bool MiniDumpWriteDump(IntPtr hProcess, uint processId, SafeFileHandle hFile, uint dumpType,
                                                 IntPtr exceptionParam, IntPtr userStreamParam, IntPtr callbackParam);
}
