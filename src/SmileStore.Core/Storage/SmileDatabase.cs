using Microsoft.Data.Sqlite;

namespace SmileStore.Core.Storage;

/// <summary>
/// 프로그램 자체 데이터(SQLite) 접근의 중심. DB 파일 생성·스키마 보장·날짜별 자동 백업을 담당한다.
/// 스키마는 plan.txt 3.5의 테이블 구성을 따른다.
/// </summary>
public sealed class SmileDatabase
{
    private readonly string _dbPath;

    public SmileDatabase(string dbPath)
    {
        _dbPath = dbPath;
        var dir = Path.GetDirectoryName(Path.GetFullPath(dbPath));
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);
    }

    public string DbPath => _dbPath;

    public string ConnectionString =>
        new SqliteConnectionStringBuilder { DataSource = _dbPath }.ToString();

    public SqliteConnection OpenConnection()
    {
        var conn = new SqliteConnection(ConnectionString);
        conn.Open();
        using (var pragma = conn.CreateCommand())
        {
            pragma.CommandText = "PRAGMA foreign_keys = ON;";
            pragma.ExecuteNonQuery();
        }
        return conn;
    }

    /// <summary>테이블이 없으면 생성한다(여러 번 호출해도 안전).</summary>
    public void EnsureCreated()
    {
        using var conn = OpenConnection();
        using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = Schema;
            cmd.ExecuteNonQuery();
        }

        // 일정산 방식 변경(2026-12-06, 누적·행 매칭) : 기존 DB에 열 추가
        AddColumnIfMissing(conn, "close_run", "settle_date", "TEXT");   // 정산일(실행하는 날)
        AddColumnIfMissing(conn, "close_run", "pan_from", "TEXT");
        AddColumnIfMissing(conn, "close_run", "pan_to", "TEXT");
        AddColumnIfMissing(conn, "close_run", "sev_from", "TEXT");
        AddColumnIfMissing(conn, "close_run", "sev_to", "TEXT");
        AddColumnIfMissing(conn, "close_result", "pan_date", "TEXT");   // 출고일
        AddColumnIfMissing(conn, "close_result", "sev_date", "TEXT");   // 입고일
        AddColumnIfMissing(conn, "close_result", "memo_key", "TEXT");
        // 확인 완료 체크(2026-12-06) : 확인 필요 건을 사무원이 확인했다고 표시. 같은 건 키로 이어짐
        AddColumnIfMissing(conn, "close_item_memo", "confirmed", "INTEGER NOT NULL DEFAULT 0");
        MigrateItemMemoKeys(conn);
    }

    /// <summary>
    /// 확인메모 키 바꾸기(2026-12-06) : 예전 키 "점포|구분|출고일(yyyyMMdd 또는 -)|입고일|판매박사금액|세븐금액"을
    /// 판매박사 쪽 "점포|구분|P|yyyy-MM-dd", 세븐 쪽 "점포|구분|S|yyyy-MM-dd" 키로 옮긴다(이미 새 키가 있으면 새 키 유지).
    /// 예전 키가 없으면 아무 일도 하지 않으므로 매번 불러도 안전하다.
    /// </summary>
    private static void MigrateItemMemoKeys(SqliteConnection conn)
    {
        var old = new List<(string Key, string Store, string Kind, string Memo, string? CloseDate, string Updated, long Confirmed)>();
        using (var q = conn.CreateCommand())
        {
            q.CommandText = "SELECT memo_key, store_code, kind, COALESCE(memo, ''), close_date, updated_at, confirmed FROM close_item_memo";
            using var r = q.ExecuteReader();
            while (r.Read())
            {
                var key = r.GetString(0);
                if (key.Split('|').Length != 6) continue; // 새 키(4칸)는 건너뜀
                old.Add((key, r.GetString(1), r.GetString(2), r.GetString(3), r.IsDBNull(4) ? null : r.GetString(4), r.GetString(5), r.GetInt64(6)));
            }
        }
        if (old.Count == 0) return;

        using var tx = conn.BeginTransaction();
        foreach (var o in old)
        {
            var parts = o.Key.Split('|');
            foreach (var (side, raw) in new[] { ("P", parts[2]), ("S", parts[3]) })
            {
                if (!DateOnly.TryParseExact(raw, "yyyyMMdd", out var d)) continue;
                using var ins = conn.CreateCommand();
                ins.Transaction = tx;
                ins.CommandText = """
                    INSERT OR IGNORE INTO close_item_memo (memo_key, store_code, kind, memo, close_date, updated_at, confirmed)
                    VALUES ($k, $c, $kind, $m, $d, $u, $f)
                    """;
                ins.Parameters.AddWithValue("$k", $"{parts[0]}|{parts[1]}|{side}|{d:yyyy-MM-dd}");
                ins.Parameters.AddWithValue("$c", o.Store);
                ins.Parameters.AddWithValue("$kind", o.Kind);
                ins.Parameters.AddWithValue("$m", o.Memo);
                ins.Parameters.AddWithValue("$d", (object?)o.CloseDate ?? DBNull.Value);
                ins.Parameters.AddWithValue("$u", o.Updated);
                ins.Parameters.AddWithValue("$f", o.Confirmed);
                ins.ExecuteNonQuery();
            }
            using var del = conn.CreateCommand();
            del.Transaction = tx;
            del.CommandText = "DELETE FROM close_item_memo WHERE memo_key = $k";
            del.Parameters.AddWithValue("$k", o.Key);
            del.ExecuteNonQuery();
        }
        tx.Commit();
    }

    private static void AddColumnIfMissing(SqliteConnection conn, string table, string column, string type)
    {
        using (var check = conn.CreateCommand())
        {
            check.CommandText = $"SELECT COUNT(*) FROM pragma_table_info('{table}') WHERE name = $c";
            check.Parameters.AddWithValue("$c", column);
            if ((long)check.ExecuteScalar()! > 0) return;
        }
        using var alter = conn.CreateCommand();
        alter.CommandText = $"ALTER TABLE {table} ADD COLUMN {column} {type}";
        alter.ExecuteNonQuery();
    }

    /// <summary>
    /// 프로그램 실행 시 1회 호출. 오늘 날짜 백업이 아직 없으면 DB 파일을 백업 폴더에 복사하고,
    /// 보관 기간(일)을 넘긴 백업을 정리한다.
    /// </summary>
    public string? BackupDaily(string backupDir, int keepDays = 30)
    {
        if (!File.Exists(_dbPath)) return null;
        Directory.CreateDirectory(backupDir);

        var name = Path.GetFileNameWithoutExtension(_dbPath);
        var today = DateTime.Now.ToString("yyyyMMdd");
        var target = Path.Combine(backupDir, $"{name}_{today}.db");

        if (!File.Exists(target))
        {
            // 쓰기 중 손상을 피하기 위해 SQLite backup API 대신 WAL 체크포인트 후 파일 복사.
            using (var conn = OpenConnection())
            using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = "PRAGMA wal_checkpoint(FULL);";
                cmd.ExecuteNonQuery();
            }
            File.Copy(_dbPath, target, overwrite: false);
        }

        CleanupOldBackups(backupDir, name, keepDays);
        return File.Exists(target) ? target : null;
    }

    private static void CleanupOldBackups(string backupDir, string name, int keepDays)
    {
        var cutoff = DateTime.Now.Date.AddDays(-keepDays);
        foreach (var file in Directory.EnumerateFiles(backupDir, $"{name}_*.db"))
        {
            var stem = Path.GetFileNameWithoutExtension(file);
            var stamp = stem[(name.Length + 1)..];
            if (DateTime.TryParseExact(stamp, "yyyyMMdd", null,
                    System.Globalization.DateTimeStyles.None, out var d) && d < cutoff)
            {
                try { File.Delete(file); } catch { /* 정리 실패는 무시 */ }
            }
        }
    }

    private const string Schema = """
        CREATE TABLE IF NOT EXISTS settings (
            key   TEXT PRIMARY KEY,
            value TEXT
        );

        CREATE TABLE IF NOT EXISTS db_pull_log (
            id              INTEGER PRIMARY KEY AUTOINCREMENT,
            pulled_at       TEXT NOT NULL,
            remote_modified TEXT,
            remote_size     INTEGER,
            local_modified  TEXT,
            local_size      INTEGER,
            result          TEXT NOT NULL,   -- 성공 / 취소 / 실패
            message         TEXT
        );

        CREATE TABLE IF NOT EXISTS close_run (
            id             INTEGER PRIMARY KEY AUTOINCREMENT,
            close_date     TEXT NOT NULL,     -- 결과 관리 날짜 yyyy-MM-dd (누적 방식: 기준 출고일)
            ran_at         TEXT NOT NULL,     -- 실행 시각
            panmae_db_time TEXT,              -- 사용한 판매박사 DB 수정 시각
            total_count    INTEGER NOT NULL,
            ok_count       INTEGER NOT NULL,
            check_count    INTEGER NOT NULL,
            zero_count     INTEGER NOT NULL,
            pan_sum        INTEGER NOT NULL,
            sev_sum        INTEGER NOT NULL
        );

        CREATE TABLE IF NOT EXISTS close_result (
            id          INTEGER PRIMARY KEY AUTOINCREMENT,
            run_id      INTEGER NOT NULL REFERENCES close_run(id) ON DELETE CASCADE,
            close_date  TEXT NOT NULL,
            store_code  TEXT NOT NULL,
            store_name  TEXT,
            kind        TEXT NOT NULL,        -- 입고 / 반품
            status      TEXT NOT NULL,
            rank        INTEGER NOT NULL,
            pan_amount  INTEGER,
            sev_amount  INTEGER,
            diff        INTEGER,
            quantity    INTEGER,
            adjust_date TEXT,
            note        TEXT
        );

        CREATE TABLE IF NOT EXISTS close_memo (
            close_date TEXT NOT NULL,
            store_code TEXT NOT NULL,
            kind       TEXT NOT NULL,
            memo       TEXT,
            updated_at TEXT NOT NULL,
            PRIMARY KEY (close_date, store_code, kind)
        );

        -- 확인메모(누적 방식) : 기준 출고일이 아니라 "같은 건"(점포·구분·출고일·입고일·금액) 단위로 저장해
        -- 다음 기준 출고일 결과에 같은 건이 다시 나오면 메모를 이어서 보여 준다(요구사항 5.7)
        CREATE TABLE IF NOT EXISTS close_item_memo (
            memo_key   TEXT PRIMARY KEY,
            store_code TEXT NOT NULL,
            kind       TEXT NOT NULL,
            memo       TEXT,
            close_date TEXT,                  -- 메모를 적은 결과의 기준 출고일
            updated_at TEXT NOT NULL
        );

        CREATE TABLE IF NOT EXISTS home_event (
            id             INTEGER PRIMARY KEY AUTOINCREMENT,
            event_date     TEXT NOT NULL,     -- 기준 날짜 yyyy-MM-dd
            kind           TEXT NOT NULL,     -- 세무 / 메모 / 기타
            content        TEXT NOT NULL,
            repeat_monthly INTEGER NOT NULL DEFAULT 0,  -- 1이면 매달 같은 날 반복
            created_at     TEXT NOT NULL
        );
        CREATE INDEX IF NOT EXISTS ix_home_event_date ON home_event(event_date);

        -- 매장·코스·발주서 (2차, requirement 8장). 매장 기본 정보는 판매박사 거래처에서 읽고 여기엔 보완만 둔다
        CREATE TABLE IF NOT EXISTS store_extra (
            store_id     INTEGER PRIMARY KEY,   -- 판매박사 GOGAEKCOUNT
            display_name TEXT,                  -- 발주서 표시 이름 (비우면 점포코드 뺀 이름)
            updated_at   TEXT NOT NULL
        );

        -- 코스 = 배송기사 × 요일. seq 순서 = 발주서 위 → 아래 = 배송 순서
        CREATE TABLE IF NOT EXISTS course_store (
            driver     TEXT    NOT NULL,        -- 배송기사 이름 (판매박사 담당)
            weekday    INTEGER NOT NULL,        -- 0 = 일 … 6 = 토 (.NET DayOfWeek)
            store_id   INTEGER NOT NULL,        -- 판매박사 GOGAEKCOUNT
            seq        INTEGER NOT NULL,
            updated_at TEXT    NOT NULL,
            PRIMARY KEY (driver, weekday, store_id)
        );

        -- 발주서 품목 (모든 코스 공통 1벌). seq 순서 = 발주서 품목 순서
        CREATE TABLE IF NOT EXISTS order_item (
            seq          INTEGER PRIMARY KEY,
            name         TEXT    NOT NULL,
            in_use       INTEGER NOT NULL DEFAULT 1,
            pan_item_id  INTEGER                -- 판매박사 JAEPUMCOUNT (없으면 NULL)
        );
        """;
}
