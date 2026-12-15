using SmileStore.Core;
using SmileStore.Core.Configuration;
using SmileStore.Core.Firebird;
using SmileStore.Core.Logging;
using SmileStore.Core.Storage;

namespace SmileStore.App;

/// <summary>
/// 프로그램 전역에서 쓰는 설정·로그·DB·경로를 한곳에 모은 구성 루트.
/// Program에서 1회 생성해 각 화면에 전달한다.
/// </summary>
public sealed class AppHost
{
    public AppConfig Config { get; }
    public AppLog Log { get; }
    public SmileDatabase Db { get; }
    public SettingsRepository Settings { get; }

    public string BaseDir { get; }
    public string DataRootDir { get; }
    public string InboxDir { get; }   // 넣는곳(엑셀 직접 넣기 비상용, 미리 만들지 않음)
    public string DoneDir { get; }    // 완료(결과·포탈 엑셀 저장 때 만들어짐)
    public string DbBackupDir { get; }

    public bool IsDevelopment => Config.IsDevelopment;

    /// <summary>앱 전체가 함께 쓰는 파트너포탈 로그인 세션(조회 API용).</summary>
    internal Portal.PortalSession Portal { get; }

    private AppHost(AppConfig config, AppLog log, SmileDatabase db, string baseDir, string dataRoot)
    {
        Config = config;
        Log = log;
        Db = db;
        Settings = new SettingsRepository(db);
        BaseDir = baseDir;
        DataRootDir = dataRoot;
        InboxDir = Path.Combine(dataRoot, "넣는곳");
        DoneDir = Path.Combine(dataRoot, "완료");
        DbBackupDir = Path.Combine(baseDir, "data", "backup");
        Portal = new Portal.PortalSession(Settings, log);
    }

    /// <summary>프로그램 시작 시 1회: 설정 로드, 폴더·DB 준비, SQLite 백업.</summary>
    public static AppHost Create()
    {
        CoreBootstrap.Initialize(); // CP949 등록

        var baseDir = AppContext.BaseDirectory;
        var config = AppConfigLoader.LoadDefault(baseDir);

        var log = new AppLog(Path.Combine(baseDir, "logs"));

        var db = new SmileDatabase(Path.Combine(baseDir, "data", "smilestore.db"));
        db.EnsureCreated();

        var settings = new SettingsRepository(db);
        var dataRoot = settings.Get(SettingsRepository.KeyDataRootDir) ?? baseDir;

        var host = new AppHost(config, log, db, baseDir, dataRoot);
        // SQLite 자동 백업(날짜별, 30일 보관)
        try { db.BackupDaily(host.DbBackupDir, keepDays: 30); }
        catch (Exception ex) { log.Error("SQLite 백업 실패", ex); }

        // 사진·로그만 보고도 어느 PC의 어느 배포본인지 알 수 있도록 시작 정보를 남긴다
        string built = "알 수 없음";
        try
        {
            if (Environment.ProcessPath is { } exe && File.Exists(exe))
                built = File.GetLastWriteTime(exe).ToString("yyyy-MM-dd HH:mm");
        }
        catch { /* 표시용 */ }
        log.Info($"========== 프로그램 시작 (환경={config.Environment}, 배포본 {built}) ==========");
        log.Info($"PC {Environment.MachineName} / 사용자 {Environment.UserName} / {Environment.OSVersion} / " +
                 $"{(Environment.Is64BitProcess ? "64" : "32")}비트 실행 / .NET {Environment.Version}");
        log.Info($"프로그램 폴더 {baseDir} / 자료 폴더 {dataRoot}");
        log.Info(host.UsesDevFile ? "판매박사 자료 : 개발 모드 db 폴더 파일" : $"판매박사 자료 : 서버 접속 {host.PanmaeServerFromSettings()} (접속 못 하면 비상 창)");
        return host;
    }

    /// <summary>개발 환경이면 appsettings의 고정 경로, 운영이면 설정값의 판매박사 DB 경로.</summary>
    public string? ResolvePanmaeDbPath()
    {
        if (IsDevelopment)
        {
            var p = Config.Development.PanmaeDbPath;
            var resolved = Path.IsPathRooted(p) ? p : Path.GetFullPath(Path.Combine(BaseDir, p));
            if (File.Exists(resolved)) return resolved;
            // 빌드 출력 위치에 따라 상대경로 깊이가 달라지므로, 상위로 올라가며 db 폴더를 찾는다.
            var fileName = Path.GetFileName(p);
            var dir = new DirectoryInfo(BaseDir);
            for (int i = 0; i < 8 && dir is not null; i++, dir = dir.Parent)
            {
                var candidate = Path.Combine(dir.FullName, "db", fileName);
                if (File.Exists(candidate)) return candidate;
            }
            return resolved;
        }
        return Settings.Get(SettingsRepository.KeyPanmaeDbPath);
    }

    /// <summary>
    /// 이 PC의 판매박사 DB 파일 읽기 설정 (DB 경로 + 프로그램 폴더의 fbembed.dll). 경로·파일이 없으면 쉬운 안내 예외.
    /// 운영에서는 비상(서버 접속 실패, requirement 5.3)일 때만, 개발 모드에서는 db 폴더 파일로 쓴다.
    /// </summary>
    public PanmaeDbOptions CreateLocalOptions(bool emergency)
    {
        var dbPath = ResolvePanmaeDbPath();
        if (string.IsNullOrWhiteSpace(dbPath) || !File.Exists(dbPath))
            throw new PanmaeReadException("이 PC의 판매박사 DB 경로가 설정되어 있지 않거나 파일이 없습니다.\n설정 화면에서 판매박사 DB 경로를 확인해 주세요.");
        var fbembed = Path.Combine(BaseDir, "fbembed.dll");
        if (!File.Exists(fbembed))
            throw new PanmaeReadException(
                "판매박사 DB를 여는 데 필요한 파일(fbembed.dll)이 프로그램 폴더에 없습니다.\n" +
                "프로그램을 다시 설치하거나 개발자에게 알려 주세요.\n" +
                "(logs 폴더의 기록도 함께 전달해 주세요.)");
        return new PanmaeDbOptions
        {
            SourceDbPath = dbPath, ClientLibrary = fbembed,
            Emergency = emergency, DataTime = emergency ? LocalDataTime() : null,
        };
    }

    /// <summary>
    /// 이 PC 판매박사 DB가 언제 자료인지 : 마지막으로 메인 PC에서 가져온 시각, 기록이 없으면 파일 수정 시각.
    /// (DB 파일 수정 시각은 DB를 열기만 해도 바뀌므로 가져온 기록을 먼저 본다)
    /// </summary>
    public DateTime? LocalDataTime()
    {
        if (!IsDevelopment)
        {
            try
            {
                var last = new DbPullLogRepository(Db).GetRecent(50).FirstOrDefault(e => e.Result == DbPullLogRepository.ResultSuccess);
                if (last is not null) return last.PulledAt;
            }
            catch (Exception ex) { Log.Warn($"가져오기 이력 읽기 실패: {ex.Message}"); }
        }
        var path = ResolvePanmaeDbPath();
        return !string.IsNullOrWhiteSpace(path) && File.Exists(path) ? File.GetLastWriteTime(path) : null;
    }

    /// <summary>
    /// 물어보지 않고 쓰는 기본 접속 (requirement 5.3) : 개발 모드 파일 또는 서버. 접속은 해 보지 않는다.
    /// 화면 작업은 <see cref="PanmaeGate.AcquireAsync"/>를 쓰고, 이것은 비상 창을 띄울 수 없는 곳(명령줄·창 여는 중 조용히 읽기)에만 쓴다.
    /// 서버 설정이 비어 있으면 PanmaeReadException.
    /// </summary>
    public PanmaeDbOptions CreateDefaultOptions()
    {
        if (UsesDevFile) return CreateLocalOptions(emergency: false);
        var sv = PanmaeServerFromSettings();
        if (PanmaeAccess.ServerSetupProblem(sv) is { } p) throw new PanmaeReadException(p);
        return ServerOptions(sv);
    }

    /// <summary>
    /// 개발 모드에서 시험 서버 접속을 켜지 않아 db 폴더 파일을 쓰는지 (2026-12-15). 운영은 항상 false(서버 접속).
    /// </summary>
    public bool UsesDevFile => PanmaeAccess.UseDevFile(IsDevelopment, Settings.Get(SettingsRepository.KeyPanmaeDevServer) == "server");

    /// <summary>
    /// 발주서에서 판매박사 전표를 넣을 수 있는지 (requirement 8.7 2단계) : 서버 접속 중(비상 아님) + 설정 '전표 넣기' 켜짐일 때만.
    /// </summary>
    public bool CanWritePanSlips(PanmaeDbOptions opt) => opt.CanWrite && Settings.Get(SettingsRepository.KeyPanmaeSlipWrite) == "1";

    /// <summary>설정에 저장된 서버 접속 정보 (비밀번호는 복호화, 없으면 빈 값).</summary>
    public PanmaeServer PanmaeServerFromSettings() => new(
        (Settings.Get(SettingsRepository.KeyPanmaeServerHost) ?? "").Trim(),
        int.TryParse(Settings.Get(SettingsRepository.KeyPanmaeServerPort), out var port) && port is > 0 and < 65536 ? port : 3050,
        (Settings.Get(SettingsRepository.KeyPanmaeServerDb) ?? "").Trim(),
        string.IsNullOrWhiteSpace(Settings.Get(SettingsRepository.KeyPanmaeServerUser)) ? "SYSDBA" : Settings.Get(SettingsRepository.KeyPanmaeServerUser)!.Trim(),
        Settings.GetPanmaeServerPassword() ?? "");

    public static PanmaeDbOptions ServerOptions(PanmaeServer sv) => new() { SourceDbPath = sv.ToString(), Server = sv };

    /// <summary>화면에 보일 판매박사 자료 설명 (홈 화면) : 접속은 해 보지 않고 설정만 본다.</summary>
    public string PanmaeModeText =>
        UsesDevFile ? "개발 모드 · db 폴더 파일 사용"
        : PanmaeAccess.ServerSetupProblem(PanmaeServerFromSettings()) is null ? $"서버에서 바로 읽음 ({PanmaeServerFromSettings().Host})"
        : "서버 설정 필요 (설정 › 판매박사 서버 접속)";

    /// <summary>
    /// 판매박사 상품번호 → 세븐 바코드(판매박사 품목코드, requirement 5.8 · 2026-12-12 변경).
    /// 판매박사 DB를 읽지 못하면 PanmaeReadException.
    /// </summary>
    public IReadOnlyDictionary<long, string> ReadPanBarcodes(PanmaeDbOptions options) =>
        new PanmaeItemReader(options, Log).ReadBarcodes();
}
