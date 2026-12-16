using Microsoft.Data.Sqlite;
using SmileStore.Core.Security;

namespace SmileStore.Core.Storage;

/// <summary>
/// SQLite settings 테이블(키/값) 접근. 운영에 필요한 경로·백업·포탈 설정을 보관한다.
/// 포탈 비밀번호는 DPAPI로 암호화해 저장하며 평문은 저장하지 않는다.
/// </summary>
public sealed class SettingsRepository
{
    private readonly SmileDatabase _db;

    public SettingsRepository(SmileDatabase db) => _db = db;

    // 설정 키
    public const string KeyPanmaeDbPath = "panmae_db_path";       // 사무 PC 판매박사 DB 경로
    public const string KeyMainPcSharePath = "main_pc_share_path"; // 메인 PC 공유 경로
    public const string KeyPanmaeProcess = "panmae_process_name";  // 판매박사 실행 파일 이름(.exe 제외)
    public const string KeyBackupDir = "db_backup_dir";            // 판매박사 DB 백업 폴더
    public const string KeyKeepBackups = "db_backup_keep";         // 백업 보관 개수
    public const string KeyOrderPrinter = "order_printer";           // 발주서 인쇄에 마지막으로 고른 프린터 이름(2026-12-13, 비어 있으면 Windows 기본 프린터)
    public const string KeyOrderSafetyStock = "order_safety_stock"; // 발주서 출고 계산의 최소 목표재고(품목마다, 기본 0. 2026-12-16 전에는 안전재고)
    public const string KeyOrderRaisePct = "order_raise_pct";       // 다 팔렸을 때 목표재고를 올리는 % (기본 10, 2026-12-16)
    public const string KeyOrderLeftPct = "order_left_pct";         // 많이 남았다고 보는 기준 % (지난주 목표 대비, 기본 30, 2026-12-16)
    // 2026-12-15 : 운영은 항상 판매박사 서버 접속(requirement 5.3). pull_fail_use_local_db는 없앰(비상 창이 대신함).
    // panmae_conn_mode는 개발 모드에서만 씀 : "server"면 시험 서버 접속, 아니면 db 폴더 파일
    public const string KeyPanmaeDevServer = "panmae_conn_mode";
    public const string KeyPanmaeServerHost = "panmae_server_host";   // 판매박사 서버 PC 주소(Tailscale IP·이름)
    public const string KeyPanmaeServerPort = "panmae_server_port";   // Firebird 포트(기본 3050)
    public const string KeyPanmaeServerDb = "panmae_server_db";       // 서버 PC 기준 DB 경로 또는 별칭
    public const string KeyPanmaeServerUser = "panmae_server_user";   // Firebird 사용자(기본 SYSDBA)
    public const string KeyPanmaeServerPassword = "panmae_server_password_enc"; // 암호화된 Firebird 비밀번호
    public const string KeyPanmaeSlipWrite = "panmae_slip_write";     // "1"이면 발주서 → 판매박사 전표 넣기 허용(서버 접속일 때만, 기본 꺼짐, 2026-12-13)
    public const string KeyRouteBase = "route_base";               // 배송 출발·도착 위치 "위도,경도"(스마일상회, 2026-12-16. 기사·코스 경로·거리)
    public const string KeyDataRootDir = "data_root_dir";          // 넣는곳/완료 상위 폴더
    public const string KeyPortalId = "portal_id";                 // 파트너포탈 아이디
    public const string KeyPortalPassword = "portal_password_enc"; // 암호화된 포탈 비밀번호

    // 파트너포탈 자동 다운로드(Playwright). 화면 구조(넥사크로 컴포넌트 이름)는 PlaywrightSevenDownloader에 고정.
    public const string KeyPortalLoginUrl = "portal_login_url";       // 로그인 페이지 URL
    public const string KeyPortalShowBrowser = "portal_show_browser"; // "1"이면 브라우저 창을 띄움(개발자 확인용)

    public string? Get(string key)
    {
        using var conn = _db.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT value FROM settings WHERE key = $k";
        cmd.Parameters.AddWithValue("$k", key);
        var result = cmd.ExecuteScalar();
        return result as string;
    }

    public string Get(string key, string defaultValue) => Get(key) ?? defaultValue;

    public int GetInt(string key, int defaultValue)
        => int.TryParse(Get(key), out var v) ? v : defaultValue;

    public void Set(string key, string? value)
    {
        using var conn = _db.OpenConnection();
        Set(conn, key, value);
    }

    private static void Set(SqliteConnection conn, string key, string? value)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT INTO settings (key, value) VALUES ($k, $v)
            ON CONFLICT(key) DO UPDATE SET value = $v;
            """;
        cmd.Parameters.AddWithValue("$k", key);
        cmd.Parameters.AddWithValue("$v", (object?)value ?? DBNull.Value);
        cmd.ExecuteNonQuery();
    }

    public void SetMany(IEnumerable<KeyValuePair<string, string?>> values)
    {
        using var conn = _db.OpenConnection();
        using var tx = conn.BeginTransaction();
        foreach (var kv in values)
        {
            using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = """
                INSERT INTO settings (key, value) VALUES ($k, $v)
                ON CONFLICT(key) DO UPDATE SET value = $v;
                """;
            cmd.Parameters.AddWithValue("$k", kv.Key);
            cmd.Parameters.AddWithValue("$v", (object?)kv.Value ?? DBNull.Value);
            cmd.ExecuteNonQuery();
        }
        tx.Commit();
    }

    // --- 포탈 비밀번호(DPAPI) ---

    /// <summary>포탈 비밀번호를 암호화해 저장한다.</summary>
    public void SetPortalPassword(string plainText)
        => Set(KeyPortalPassword, SecretProtector.Protect(plainText));

    /// <summary>저장된 포탈 비밀번호를 복호화해 반환한다. 없거나 실패 시 null.</summary>
    public string? GetPortalPassword()
        => SecretProtector.TryUnprotect(Get(KeyPortalPassword));

    public bool HasPortalPassword() => !string.IsNullOrEmpty(Get(KeyPortalPassword));

    // --- 판매박사 서버 비밀번호(DPAPI) ---

    public void SetPanmaeServerPassword(string plainText)
        => Set(KeyPanmaeServerPassword, SecretProtector.Protect(plainText));

    public string? GetPanmaeServerPassword()
        => SecretProtector.TryUnprotect(Get(KeyPanmaeServerPassword));

    public bool HasPanmaeServerPassword() => !string.IsNullOrEmpty(Get(KeyPanmaeServerPassword));
}
