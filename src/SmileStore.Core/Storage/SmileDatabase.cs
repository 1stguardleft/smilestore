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
        // 판매박사 서버 접속 기본(2026-12-15) : 1이면 서버에 접속하지 못해 비상으로 이 PC DB로 정산
        AddColumnIfMissing(conn, "close_run", "panmae_emergency", "INTEGER NOT NULL DEFAULT 0");
        AddColumnIfMissing(conn, "close_result", "pan_date", "TEXT");   // 출고일
        AddColumnIfMissing(conn, "close_result", "sev_date", "TEXT");   // 입고일
        AddColumnIfMissing(conn, "close_result", "memo_key", "TEXT");
        // 확인 완료 체크(2026-12-06) : 확인 필요 건을 사무원이 확인했다고 표시. 같은 건 키로 이어짐
        AddColumnIfMissing(conn, "close_item_memo", "confirmed", "INTEGER NOT NULL DEFAULT 0");
        // 내 확인건(2026-12-17 사용자 요청) : 기사가 아니라 사무원이 직접 확인할 건. 기사별 보고서에서 따로 묶음
        AddColumnIfMissing(conn, "close_item_memo", "mine", "INTEGER NOT NULL DEFAULT 0");
        // 발주서 연락처 (2026-12-16 사용자 요청) : 비어 있으면 판매박사 휴대폰, 적으면 이 값
        AddColumnIfMissing(conn, "store_extra", "contact", "TEXT");
        // 발주서 재고 채우기(2026-12-11) : 1이면 파트너포탈 재고 현황으로 자동 채운 재고(사람이 안 고침)
        AddColumnIfMissing(conn, "order_entry", "stock_auto", "INTEGER NOT NULL DEFAULT 0");
        AddColumnIfMissing(conn, "close_sev_line", "slip_no", "TEXT NOT NULL DEFAULT ''");   // 포탈 입고 전표번호(같은 상품 되풀이 행 세기)
        // 포탈 입고 입력 뒤 [조회] 탭 합계로 다시 받은 포탈 입고 금액(2026-12-13). 못 받았으면 NULL
        AddColumnIfMissing(conn, "portal_warh_input", "portal_amount", "INTEGER");
        // 긴급 매장 자리(2026-12-16) : 이 매장 바로 앞 매장(0 = 맨 앞, NULL = 맨 뒤)
        AddColumnIfMissing(conn, "order_extra_store", "after_id", "INTEGER");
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

        -- 다른 날 건과 직접 연결 (2026-12-16) : 짝 없는 판매박사 건(pan_key)과 세븐 건(sev_key)을 사람이 묶은 것.
        -- 정산·조회 때 두 건이 모두 짝 없이 남아 있으면 "직접 연결(확인 완료)" 한 건으로 보여 준다
        CREATE TABLE IF NOT EXISTS close_link (
            pan_key    TEXT NOT NULL,
            sev_key    TEXT NOT NULL,
            store_code TEXT NOT NULL,
            kind       TEXT NOT NULL,
            created_at TEXT NOT NULL,
            PRIMARY KEY (pan_key, sev_key)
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
        -- 기사는 판매박사 직원번호(JIKWON_COUNT)로 저장(2026-12-13, 전에는 이름). 예전 표는 CourseRepository.SyncDrivers가 옮김
        CREATE TABLE IF NOT EXISTS course_store (
            driver_id  INTEGER NOT NULL,        -- 판매박사 직원번호 JIKWON_COUNT (0 = 담당 없음)
            driver     TEXT    NOT NULL DEFAULT '',  -- 그 직원 이름(판매박사 자료를 읽을 때마다 맞춤, 직원이 지워졌을 때 표시용)
            weekday    INTEGER NOT NULL,        -- 0 = 일 … 6 = 토 (.NET DayOfWeek)
            store_id   INTEGER NOT NULL,        -- 판매박사 GOGAEKCOUNT
            seq        INTEGER NOT NULL,
            updated_at TEXT    NOT NULL,
            PRIMARY KEY (driver_id, weekday, store_id)
        );

        -- 발주서 품목 (모든 코스 공통 1벌). seq 순서 = 발주서 품목 순서
        CREATE TABLE IF NOT EXISTS order_item (
            seq          INTEGER PRIMARY KEY,
            name         TEXT    NOT NULL,
            in_use       INTEGER NOT NULL DEFAULT 1,
            pan_item_id  INTEGER                -- 판매박사 JAEPUMCOUNT (없으면 NULL)
        );

        -- 발주서 작성(requirement 8.6, 2026-12-11) : 배송 날짜 × 코스 기사 × 매장 × 품목의 재고·출고·반품
        -- 코스 기사는 판매박사 직원번호(2026-12-13, 전에는 이름)
        CREATE TABLE IF NOT EXISTS order_entry (
            ship_date  TEXT    NOT NULL,      -- 배송 날짜 yyyy-MM-dd
            driver_id  INTEGER NOT NULL,      -- 코스 기사 직원번호 (요일은 날짜에서 나옴)
            store_id   INTEGER NOT NULL,      -- 판매박사 GOGAEKCOUNT
            item_name  TEXT    NOT NULL,      -- 발주서 품목 이름
            stock      INTEGER,
            out_qty    INTEGER,
            out_auto   INTEGER NOT NULL DEFAULT 0,  -- 1이면 지난 배송 수량으로 자동 채운 값(사람이 안 고침)
            ret        INTEGER,
            stock_auto INTEGER NOT NULL DEFAULT 0,  -- 1이면 파트너포탈 재고 현황으로 자동 채운 재고
            updated_at TEXT    NOT NULL,
            PRIMARY KEY (ship_date, driver_id, store_id, item_name)
        );
        -- 긴급 발주로 그 날짜 발주서에만 더한 매장 (2026-12-16 사용자 요청). 코스(course_store)는 바꾸지 않음.
        -- 발주서에서는 코스 매장 뒤에 seq 순서로 붙음
        CREATE TABLE IF NOT EXISTS order_extra_store (
            ship_date  TEXT    NOT NULL,      -- 배송 날짜 yyyy-MM-dd
            driver_id  INTEGER NOT NULL,      -- 코스 기사 직원번호
            store_id   INTEGER NOT NULL,      -- 판매박사 GOGAEKCOUNT
            seq        INTEGER NOT NULL,
            updated_at TEXT    NOT NULL,
            after_id   INTEGER,               -- 바로 앞 매장 GOGAEKCOUNT (0 = 맨 앞, NULL = 맨 뒤). 순서 바꾸기(2026-12-16)
            PRIMARY KEY (ship_date, driver_id, store_id)
        );
        CREATE TABLE IF NOT EXISTS order_memo (
            ship_date  TEXT    NOT NULL,
            driver_id  INTEGER NOT NULL,
            store_id   INTEGER NOT NULL,
            memo       TEXT    NOT NULL,
            updated_at TEXT    NOT NULL,
            PRIMARY KEY (ship_date, driver_id, store_id)
        );

        -- 세븐 포탈 입고 입력(requirement 5.8) : 판매박사 상품 → 세븐 상품 바코드 (예전에 프로그램에서 입력하던 표)
        -- 2026-12-12부터 쓰지 않음 : 바코드는 판매박사 품목코드(JAEPUMCODE)에서 읽는다. 예전 자료 보존용으로 표만 남김
        -- 판매박사 상품 여러 개가 같은 바코드일 수 있음(예 : 야채/과일_13(청포도)·(샤인머스캣) → 야채/과일_13)
        CREATE TABLE IF NOT EXISTS product_barcode (
            pan_item_id    INTEGER PRIMARY KEY,   -- 판매박사 JAEPUMCOUNT
            pan_item_name  TEXT    NOT NULL,      -- 입력할 때의 판매박사 상품명(표시용)
            barcode        TEXT    NOT NULL,      -- 세븐 상품 바코드 13자리
            updated_at     TEXT    NOT NULL
        );

        -- 포탈 [입고 및 조정] 상품 목록을 받아 둔 것 (바코드 화면에서 입력한 바코드가 맞는지 보여 주는 용도, 조회만)
        CREATE TABLE IF NOT EXISTS portal_item (
            barcode     TEXT PRIMARY KEY,
            item_code   TEXT,
            item_name   TEXT,
            cost_price  INTEGER,
            fetched_at  TEXT NOT NULL
        );

        -- 일정산 확인 필요 건의 품목 (2026-12-11, 결과 화면 상세 창). 같은 키는 가장 최근 정산 때 받은 값으로 교체
        CREATE TABLE IF NOT EXISTS close_pan_detail (
            store_code  TEXT    NOT NULL,
            kind        TEXT    NOT NULL,      -- 입고 / 반품
            ship_date   TEXT    NOT NULL,      -- 출고일
            store_name  TEXT,
            slip_count  INTEGER NOT NULL,
            slip_total  INTEGER NOT NULL,
            fetched_at  TEXT    NOT NULL,
            PRIMARY KEY (store_code, kind, ship_date)
        );
        CREATE TABLE IF NOT EXISTS close_pan_line (
            store_code  TEXT    NOT NULL,
            kind        TEXT    NOT NULL,
            ship_date   TEXT    NOT NULL,
            line_no     INTEGER NOT NULL,
            slip_id     INTEGER NOT NULL,
            product_id  INTEGER,
            name        TEXT    NOT NULL,
            qty         REAL    NOT NULL,
            unit_price  REAL    NOT NULL,
            amount      REAL    NOT NULL,
            PRIMARY KEY (store_code, kind, ship_date, line_no)
        );
        CREATE TABLE IF NOT EXISTS close_sev_detail (
            store_code  TEXT    NOT NULL,
            warh_date   TEXT    NOT NULL,      -- 입고일 (점포 × 입고일 목록 1번에 입고·반품 품목 모두)
            ok          INTEGER NOT NULL,      -- 0이면 받지 못함(message에 이유)
            message     TEXT,
            fetched_at  TEXT    NOT NULL,
            PRIMARY KEY (store_code, warh_date)
        );
        CREATE TABLE IF NOT EXISTS close_sev_line (
            store_code  TEXT    NOT NULL,
            warh_date   TEXT    NOT NULL,
            line_no     INTEGER NOT NULL,
            barcode     TEXT,
            item_code   TEXT,
            item_name   TEXT,
            warh_qty    INTEGER NOT NULL,
            djs_qty     INTEGER NOT NULL,
            rt_qty      INTEGER NOT NULL,
            status      TEXT    NOT NULL,
            cost_price  INTEGER,
            PRIMARY KEY (store_code, warh_date, line_no)
        );

        -- 세븐 포탈 입고 입력 기록 (requirement 5.8, 2026-12-13). 넣을 때마다 상품 한 줄씩 남김(지우지 않음)
        CREATE TABLE IF NOT EXISTS portal_warh_input (
            id          INTEGER PRIMARY KEY AUTOINCREMENT,
            input_at    TEXT    NOT NULL,      -- yyyy-MM-dd HH:mm:ss
            store_code  TEXT    NOT NULL,      -- 앞자리 0 뺀 점포코드
            store_name  TEXT,
            warh_date   TEXT    NOT NULL,      -- 포탈 입고일 (= 판매박사 출고일)
            barcode     TEXT    NOT NULL,
            item_code   TEXT,
            item_name   TEXT,
            old_qty     INTEGER NOT NULL,      -- 바꾸기 전 입고수량
            new_qty     INTEGER NOT NULL,      -- 넣은 입고수량
            result      TEXT    NOT NULL,      -- 성공 / 실패
            message     TEXT,                  -- 실패 이유
            dev_mode    INTEGER NOT NULL DEFAULT 0,
            portal_amount INTEGER                -- 넣은 뒤 [조회] 탭 합계로 다시 받은 포탈 입고 금액
        );
        CREATE INDEX IF NOT EXISTS ix_portal_warh_input_day ON portal_warh_input (store_code, warh_date);

        -- 판매박사 전표 넣기 기록 (requirement 8.7 2단계, 2026-12-13). 넣은 전표 1장에 한 줄. 기록은 지우지 않음
        CREATE TABLE IF NOT EXISTS pan_slip_insert (
            id            INTEGER PRIMARY KEY AUTOINCREMENT,
            insert_at     TEXT    NOT NULL,      -- yyyy-MM-dd HH:mm:ss
            ship_date     TEXT    NOT NULL,      -- 판매박사 전표 날짜(출고일)
            driver_id     INTEGER NOT NULL,      -- 코스(기사)
            course_name   TEXT,
            store_id      INTEGER NOT NULL,      -- 판매박사 거래처 번호
            store_name    TEXT,
            kind          TEXT    NOT NULL,      -- 입고 / 반품
            slip_id       INTEGER NOT NULL,      -- 판매박사 전표 번호 (PANMAETOP)
            line_from     INTEGER NOT NULL,      -- 품목 줄 번호 범위 (PANMAE)
            line_to       INTEGER NOT NULL,
            line_count    INTEGER NOT NULL,
            total_qty     INTEGER NOT NULL,
            total_amount  INTEGER NOT NULL,
            target        TEXT    NOT NULL,      -- 넣은 판매박사 DB (서버 주소:경로)
            backup_file   TEXT,                  -- 넣기 전 백업 파일 (2026-12-13 백업을 뺌 : 늘 비어 있음)
            undone_at     TEXT                   -- 판매박사에서 지워진 것을 확인한 시각 (비어 있으면 판매박사에 있음)
        );
        CREATE INDEX IF NOT EXISTS ix_pan_slip_insert_day ON pan_slip_insert (ship_date, driver_id);

        -- 판매박사 전표 넣기 시도 (2026-12-13) : [판매박사에 넣기]를 누를 때마다 한 줄. 성공·실패·취소·자료 바뀜 모두 남김
        CREATE TABLE IF NOT EXISTS pan_slip_attempt (
            id            INTEGER PRIMARY KEY AUTOINCREMENT,
            attempt_at    TEXT    NOT NULL,      -- yyyy-MM-dd HH:mm:ss
            ship_date     TEXT    NOT NULL,      -- 판매박사 전표 날짜(출고일)
            driver_id     INTEGER NOT NULL,
            course_name   TEXT,
            target        TEXT    NOT NULL,      -- 넣을 판매박사 DB (서버 주소:경로)
            slip_count    INTEGER NOT NULL,      -- 넣으려 한(성공이면 넣은) 전표 수
            total_amount  INTEGER NOT NULL,
            result        TEXT    NOT NULL,      -- 성공 / 실패 / 취소 / 자료 바뀜
            slip_ids      TEXT,                  -- 넣은 전표 번호들 (성공일 때)
            message       TEXT,                  -- 실패 이유 등
            dev_mode      INTEGER NOT NULL DEFAULT 0
        );
        CREATE INDEX IF NOT EXISTS ix_pan_slip_attempt_at ON pan_slip_attempt (attempt_at);

        -- 판매박사 매장 주소 넣기 (2026-12-16) : 바꾼 매장마다 한 줄. 원래 주소를 남겨 두어 되돌릴 수 있게
        CREATE TABLE IF NOT EXISTS pan_addr_update (
            id          INTEGER PRIMARY KEY AUTOINCREMENT,
            update_at   TEXT    NOT NULL,      -- yyyy-MM-dd HH:mm:ss
            target      TEXT    NOT NULL,      -- 고친 판매박사 DB
            store_id    INTEGER NOT NULL,      -- GOGAEKCOUNT
            store_name  TEXT,
            old_addr1   TEXT,
            old_addr2   TEXT,
            new_addr1   TEXT,
            new_addr2   TEXT,
            source      TEXT,                  -- 짝지은 세븐 홈페이지 지점 이름
            dev_mode    INTEGER NOT NULL DEFAULT 0
        );
        CREATE INDEX IF NOT EXISTS ix_pan_addr_update_store ON pan_addr_update (store_id);

        -- 매장 좌표 (2026-12-16) : 세븐 PC 홈페이지 지도 점포찾기에서 받은 위도·경도. 판매박사에는 좌표 칸이 없어 여기에만 둠
        CREATE TABLE IF NOT EXISTS store_coord (
            store_id    INTEGER PRIMARY KEY,   -- GOGAEKCOUNT
            lat         REAL    NOT NULL,
            lng         REAL    NOT NULL,
            branch_name TEXT,                  -- 짝지은 홈페이지 지점 이름
            branch_addr TEXT,                  -- 그 지점 주소 (홈페이지)
            fetched_at  TEXT    NOT NULL       -- yyyy-MM-dd HH:mm:ss
        );
        """;
}
