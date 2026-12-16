using Microsoft.Data.Sqlite;
using SmileStore.Core.Course;

namespace SmileStore.Core.Storage;

/// <summary>
/// 코스(배송기사 × 요일 매장 순서)·발주서 품목·매장 표시 이름 저장소 (requirement 8장, plan 6.2).
/// 판매박사 DB는 건드리지 않고 프로그램 SQLite에만 저장한다.
/// </summary>
public sealed class CourseRepository
{
    private readonly SmileDatabase _db;

    public CourseRepository(SmileDatabase db) => _db = db;

    private static string Now => DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");

    // ---- 코스 ----

    /// <summary>저장된 코스가 하나라도 있는지 (처음 등록 안내용).</summary>
    public bool HasAnyCourse()
    {
        using var conn = _db.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT EXISTS (SELECT 1 FROM course_store)";
        return (long)cmd.ExecuteScalar()! != 0;
    }

    /// <summary>모든 코스 (기사 이름 → 요일(월~일) 순). 기사는 직원번호로 묶는다.</summary>
    public IReadOnlyList<CourseEntry> GetAllCourses()
    {
        var map = new Dictionary<(long, DayOfWeek), (string Name, List<long> Ids)>();
        using var conn = _db.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT driver_id, driver, weekday, store_id FROM course_store ORDER BY driver_id, weekday, seq";
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            var key = (r.GetInt64(0), (DayOfWeek)r.GetInt32(2));
            if (!map.TryGetValue(key, out var v)) map[key] = v = (r.GetString(1), []);
            v.Ids.Add(r.GetInt64(3));
        }
        return map.Select(kv => new CourseEntry(kv.Key.Item1, NameOr(kv.Key.Item1, kv.Value.Name), kv.Key.Item2, kv.Value.Ids))
                  .OrderBy(c => c.Driver, StringComparer.CurrentCulture).ThenBy(c => c.DriverId)
                  .ThenBy(c => Array.IndexOf(DayText.Week, c.Day))
                  .ToList();
    }

    private static string NameOr(long id, string name) =>
        name.Trim().Length > 0 ? name : id == PanDriver.None.Id ? PanDriver.None.Name : $"(직원 {id})";

    /// <summary>코스 1개의 매장 순서. 없으면 빈 목록.</summary>
    public IReadOnlyList<long> GetCourse(long driverId, DayOfWeek day)
    {
        using var conn = _db.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT store_id FROM course_store WHERE driver_id = $d AND weekday = $w ORDER BY seq";
        cmd.Parameters.AddWithValue("$d", driverId);
        cmd.Parameters.AddWithValue("$w", (int)day);
        var list = new List<long>();
        using var r = cmd.ExecuteReader();
        while (r.Read()) list.Add(r.GetInt64(0));
        return list;
    }

    /// <summary>코스 1개를 통째로 바꿔 저장 (빈 목록이면 그 코스를 지움). 같은 매장이 두 번 있으면 앞의 것만.</summary>
    public void SaveCourse(PanDriver driver, DayOfWeek day, IReadOnlyList<long> storeIds)
    {
        using var conn = _db.OpenConnection();
        using var tx = conn.BeginTransaction();
        WriteCourse(conn, tx, driver, day, storeIds);
        tx.Commit();
    }

    /// <summary>모든 코스를 한 번에 바꿔 저장 (처음 등록 때 제안 적용). 목록에 없는 기존 코스는 지운다.</summary>
    public void ReplaceAllCourses(IEnumerable<CourseEntry> courses)
    {
        using var conn = _db.OpenConnection();
        using var tx = conn.BeginTransaction();
        using (var del = conn.CreateCommand())
        {
            del.Transaction = tx;
            del.CommandText = "DELETE FROM course_store";
            del.ExecuteNonQuery();
        }
        foreach (var c in courses)
            WriteCourse(conn, tx, c.DriverInfo, c.Day, c.StoreIds);
        tx.Commit();
    }

    private static void WriteCourse(SqliteConnection conn, SqliteTransaction tx,
                                    PanDriver driver, DayOfWeek day, IReadOnlyList<long> storeIds)
    {
        using (var del = conn.CreateCommand())
        {
            del.Transaction = tx;
            del.CommandText = "DELETE FROM course_store WHERE driver_id = $d AND weekday = $w";
            del.Parameters.AddWithValue("$d", driver.Id);
            del.Parameters.AddWithValue("$w", (int)day);
            del.ExecuteNonQuery();
        }
        var now = Now;
        int seq = 0;
        foreach (var id in storeIds.Distinct())
        {
            using var ins = conn.CreateCommand();
            ins.Transaction = tx;
            ins.CommandText = """
                INSERT INTO course_store (driver_id, driver, weekday, store_id, seq, updated_at)
                VALUES ($d, $n, $w, $s, $q, $t)
                """;
            ins.Parameters.AddWithValue("$d", driver.Id);
            ins.Parameters.AddWithValue("$n", driver.Name);
            ins.Parameters.AddWithValue("$w", (int)day);
            ins.Parameters.AddWithValue("$s", id);
            ins.Parameters.AddWithValue("$q", ++seq);
            ins.Parameters.AddWithValue("$t", now);
            ins.ExecuteNonQuery();
        }
    }

    // ---- 기사 : 이름 → 직원번호 (2026-12-13) ----

    /// <summary>예전(기사 이름으로 저장하던) 표 → 직원번호로 옮길 때의 표와 옮길 칸.</summary>
    private static readonly (string Table, string Columns)[] DriverTables =
    [
        ("course_store", "weekday, store_id, seq, updated_at"),
        ("order_entry", "ship_date, store_id, item_name, stock, out_qty, out_auto, ret, stock_auto, updated_at"),
        ("order_memo", "ship_date, store_id, memo, updated_at"),
    ];

    /// <summary>
    /// 판매박사 직원 목록에 맞춘다(판매박사 자료를 읽을 때마다 부름, 여러 번 불러도 안전).
    /// <list type="number">
    /// <item>예전 표(기사 이름 키)가 있으면 "표_by_name"으로 이름을 바꾸고 새 표(직원번호 키)를 만든다</item>
    /// <item>"표_by_name"의 줄 중 이름이 직원 목록에 있는 줄을 직원번호로 옮긴다("(담당 없음)" = 0).
    ///       다 옮기면 예전 표를 지우고, 직원 목록에 없는 이름의 줄은 남겨 둔다(직원 등록 뒤 다시 열면 옮김)</item>
    /// <item>코스 표의 기사 이름을 지금 직원 이름으로 맞춘다(판매박사에서 이름을 고친 경우)</item>
    /// </list>
    /// </summary>
    public DriverSyncResult SyncDrivers(IReadOnlyList<PanDriver> drivers)
    {
        var map = DriverMap.Build(drivers);
        map.TryAdd(PanDriver.None.Name, PanDriver.None.Id);
        int moved = 0;
        var left = new SortedSet<string>(StringComparer.CurrentCulture);

        // 1) 예전 표 이름 바꾸기 → 새 표 만들기
        bool renamed = false;
        using (var conn = _db.OpenConnection())
        {
            foreach (var (table, _) in DriverTables)
            {
                if (!Exists(conn, table) || HasColumn(conn, table, "driver_id") || Exists(conn, table + "_by_name")) continue;
                using var cmd = conn.CreateCommand();
                cmd.CommandText = $"ALTER TABLE {table} RENAME TO {table}_by_name";
                cmd.ExecuteNonQuery();
                renamed = true;
            }
        }
        if (renamed) _db.EnsureCreated();

        // 2) 옮기기 3) 이름 맞추기
        using (var conn = _db.OpenConnection())
        using (var tx = conn.BeginTransaction())
        {
            using (var cmd = conn.CreateCommand())
            {
                cmd.Transaction = tx;
                cmd.CommandText = "CREATE TEMP TABLE IF NOT EXISTS driver_map (name TEXT PRIMARY KEY, id INTEGER NOT NULL); DELETE FROM driver_map;";
                cmd.ExecuteNonQuery();
            }
            foreach (var (name, id) in map)
            {
                using var cmd = conn.CreateCommand();
                cmd.Transaction = tx;
                cmd.CommandText = "INSERT INTO driver_map (name, id) VALUES ($n, $i)";
                cmd.Parameters.AddWithValue("$n", name);
                cmd.Parameters.AddWithValue("$i", id);
                cmd.ExecuteNonQuery();
            }
            foreach (var (table, cols) in DriverTables)
            {
                var old = table + "_by_name";
                if (!Exists(conn, old, tx)) continue;
                var nameCol = table == "course_store" ? "driver, " : "";
                var oCols = string.Join(", ", cols.Split(", ").Select(c => "o." + c));
                using (var cmd = conn.CreateCommand())
                {
                    cmd.Transaction = tx;
                    cmd.CommandText = $"""
                        INSERT OR IGNORE INTO {table} (driver_id, {nameCol}{cols})
                        SELECT m.id, {(nameCol.Length > 0 ? "o.driver, " : "")}{oCols}
                          FROM {old} o JOIN driver_map m ON m.name = TRIM(o.driver)
                        """;
                    moved += cmd.ExecuteNonQuery();
                }
                using (var cmd = conn.CreateCommand())
                {
                    cmd.Transaction = tx;
                    cmd.CommandText = $"DELETE FROM {old} WHERE TRIM(driver) IN (SELECT name FROM driver_map)";
                    cmd.ExecuteNonQuery();
                }
                using (var cmd = conn.CreateCommand())
                {
                    cmd.Transaction = tx;
                    cmd.CommandText = $"SELECT DISTINCT driver FROM {old}";
                    using var r = cmd.ExecuteReader();
                    while (r.Read()) left.Add(r.GetString(0));
                }
                if (!HasRows(conn, old, tx))
                {
                    using var cmd = conn.CreateCommand();
                    cmd.Transaction = tx;
                    cmd.CommandText = $"DROP TABLE {old}";
                    cmd.ExecuteNonQuery();
                }
            }
            foreach (var d in drivers)
            {
                using var cmd = conn.CreateCommand();
                cmd.Transaction = tx;
                cmd.CommandText = "UPDATE course_store SET driver = $n WHERE driver_id = $i AND driver <> $n";
                cmd.Parameters.AddWithValue("$n", d.Name);
                cmd.Parameters.AddWithValue("$i", d.Id);
                cmd.ExecuteNonQuery();
            }
            tx.Commit();
        }
        return new DriverSyncResult(moved, [.. left]);
    }

    private static bool Exists(SqliteConnection conn, string table, SqliteTransaction? tx = null)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name = $t";
        cmd.Parameters.AddWithValue("$t", table);
        return (long)cmd.ExecuteScalar()! > 0;
    }

    private static bool HasColumn(SqliteConnection conn, string table, string column)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = $"SELECT COUNT(*) FROM pragma_table_info('{table}') WHERE name = $c";
        cmd.Parameters.AddWithValue("$c", column);
        return (long)cmd.ExecuteScalar()! > 0;
    }

    private static bool HasRows(SqliteConnection conn, string table, SqliteTransaction tx)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = $"SELECT EXISTS (SELECT 1 FROM {table})";
        return (long)cmd.ExecuteScalar()! != 0;
    }

    // ---- 매장 표시 이름 ----

    /// <summary>프로그램에서 고친 발주서 표시 이름 (매장 번호 → 이름).</summary>
    public Dictionary<long, string> GetDisplayNames()
    {
        var map = new Dictionary<long, string>();
        using var conn = _db.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT store_id, display_name FROM store_extra WHERE COALESCE(display_name, '') <> ''";
        using var r = cmd.ExecuteReader();
        while (r.Read()) map[r.GetInt64(0)] = r.GetString(1);
        return map;
    }

    /// <summary>발주서 표시 이름 저장. 비우면 기본 이름(점포코드 뺀 이름)으로 돌아간다.</summary>
    public void SetDisplayName(long storeId, string? name)
    {
        using var conn = _db.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT INTO store_extra (store_id, display_name, updated_at) VALUES ($s, $n, $t)
            ON CONFLICT(store_id) DO UPDATE SET display_name = excluded.display_name, updated_at = excluded.updated_at
            """;
        cmd.Parameters.AddWithValue("$s", storeId);
        cmd.Parameters.AddWithValue("$n", string.IsNullOrWhiteSpace(name) ? DBNull.Value : name.Trim());
        cmd.Parameters.AddWithValue("$t", Now);
        cmd.ExecuteNonQuery();
    }

    /// <summary>프로그램에서 고친 발주서 연락처 (2026-12-16). 없는 매장은 판매박사 휴대폰을 쓴다.</summary>
    public Dictionary<long, string> GetContacts()
    {
        var map = new Dictionary<long, string>();
        using var conn = _db.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT store_id, contact FROM store_extra WHERE contact IS NOT NULL";
        using var r = cmd.ExecuteReader();
        while (r.Read()) map[r.GetInt64(0)] = r.GetString(1);
        return map;
    }

    /// <summary>발주서 연락처 저장. null이면 판매박사 값으로 돌아간다. 빈 문자열("")은 '연락처 없음'으로 저장.</summary>
    public void SetContact(long storeId, string? contact)
    {
        using var conn = _db.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT INTO store_extra (store_id, contact, updated_at) VALUES ($s, $c, $t)
            ON CONFLICT(store_id) DO UPDATE SET contact = excluded.contact, updated_at = excluded.updated_at
            """;
        cmd.Parameters.AddWithValue("$s", storeId);
        cmd.Parameters.AddWithValue("$c", contact is null ? DBNull.Value : contact.Trim());
        cmd.Parameters.AddWithValue("$t", Now);
        cmd.ExecuteNonQuery();
    }

    // ---- 발주서 품목 ----

    /// <summary>발주서 품목 (발주서 순서대로, 쓰지 않는 품목 포함).</summary>
    public IReadOnlyList<OrderItem> GetItems()
    {
        var list = new List<OrderItem>();
        using var conn = _db.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT name, in_use, pan_item_id FROM order_item ORDER BY seq";
        using var r = cmd.ExecuteReader();
        while (r.Read())
            list.Add(new OrderItem(r.GetString(0), r.GetInt32(1) != 0, r.IsDBNull(2) ? null : r.GetInt64(2)));
        return list;
    }

    /// <summary>발주서 품목 전체를 이 목록(순서 그대로)으로 바꿔 저장. 이름이 빈 줄은 빼고 저장.</summary>
    public void SaveItems(IReadOnlyList<OrderItem> items)
    {
        using var conn = _db.OpenConnection();
        using var tx = conn.BeginTransaction();
        using (var del = conn.CreateCommand())
        {
            del.Transaction = tx;
            del.CommandText = "DELETE FROM order_item";
            del.ExecuteNonQuery();
        }
        int seq = 0;
        foreach (var it in items.Where(i => !string.IsNullOrWhiteSpace(i.Name)))
        {
            using var ins = conn.CreateCommand();
            ins.Transaction = tx;
            ins.CommandText = "INSERT INTO order_item (seq, name, in_use, pan_item_id) VALUES ($q, $n, $u, $p)";
            ins.Parameters.AddWithValue("$q", ++seq);
            ins.Parameters.AddWithValue("$n", it.Name.Trim());
            ins.Parameters.AddWithValue("$u", it.InUse ? 1 : 0);
            ins.Parameters.AddWithValue("$p", (object?)it.PanItemId ?? DBNull.Value);
            ins.ExecuteNonQuery();
        }
        tx.Commit();
    }
}

/// <summary>기사 맞추기 결과 : 직원번호로 옮긴 줄 수, 직원 목록에 없어 옮기지 못한 기사 이름.</summary>
public sealed record DriverSyncResult(int Moved, IReadOnlyList<string> NotMoved);
