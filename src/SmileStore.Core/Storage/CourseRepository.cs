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

    /// <summary>모든 코스 (기사 이름 → 요일(월~일) 순).</summary>
    public IReadOnlyList<CourseEntry> GetAllCourses()
    {
        var map = new Dictionary<(string, DayOfWeek), List<long>>();
        using var conn = _db.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT driver, weekday, store_id FROM course_store ORDER BY driver, weekday, seq";
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            var key = (r.GetString(0), (DayOfWeek)r.GetInt32(1));
            if (!map.TryGetValue(key, out var list)) map[key] = list = [];
            list.Add(r.GetInt64(2));
        }
        return map.Select(kv => new CourseEntry(kv.Key.Item1, kv.Key.Item2, kv.Value))
                  .OrderBy(c => c.Driver, StringComparer.CurrentCulture)
                  .ThenBy(c => Array.IndexOf(DayText.Week, c.Day))
                  .ToList();
    }

    /// <summary>코스 1개의 매장 순서. 없으면 빈 목록.</summary>
    public IReadOnlyList<long> GetCourse(string driver, DayOfWeek day)
    {
        using var conn = _db.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT store_id FROM course_store WHERE driver = $d AND weekday = $w ORDER BY seq";
        cmd.Parameters.AddWithValue("$d", driver);
        cmd.Parameters.AddWithValue("$w", (int)day);
        var list = new List<long>();
        using var r = cmd.ExecuteReader();
        while (r.Read()) list.Add(r.GetInt64(0));
        return list;
    }

    /// <summary>코스 1개를 통째로 바꿔 저장 (빈 목록이면 그 코스를 지움). 같은 매장이 두 번 있으면 앞의 것만.</summary>
    public void SaveCourse(string driver, DayOfWeek day, IReadOnlyList<long> storeIds)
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
            WriteCourse(conn, tx, c.Driver, c.Day, c.StoreIds);
        tx.Commit();
    }

    private static void WriteCourse(Microsoft.Data.Sqlite.SqliteConnection conn, Microsoft.Data.Sqlite.SqliteTransaction tx,
                                    string driver, DayOfWeek day, IReadOnlyList<long> storeIds)
    {
        using (var del = conn.CreateCommand())
        {
            del.Transaction = tx;
            del.CommandText = "DELETE FROM course_store WHERE driver = $d AND weekday = $w";
            del.Parameters.AddWithValue("$d", driver);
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
                INSERT INTO course_store (driver, weekday, store_id, seq, updated_at)
                VALUES ($d, $w, $s, $q, $t)
                """;
            ins.Parameters.AddWithValue("$d", driver);
            ins.Parameters.AddWithValue("$w", (int)day);
            ins.Parameters.AddWithValue("$s", id);
            ins.Parameters.AddWithValue("$q", ++seq);
            ins.Parameters.AddWithValue("$t", now);
            ins.ExecuteNonQuery();
        }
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
