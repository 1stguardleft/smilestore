using SmileStore.Core.Course;

namespace SmileStore.Core.Storage;

/// <summary>
/// 발주서 작성 내용 저장소 (requirement 8.6) : 배송 날짜 × 코스 기사(판매박사 직원번호, 2026-12-13)별 재고·출고·반품·메모.
/// 칸을 고칠 때마다 바로 저장한다. 판매박사 DB는 건드리지 않는다.
/// </summary>
public sealed class OrderEntryRepository
{
    private readonly SmileDatabase _db;

    public OrderEntryRepository(SmileDatabase db) => _db = db;

    private static string Now => DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
    private static string Key(DateOnly d) => d.ToString("yyyy-MM-dd");

    /// <summary>코스 1개 × 날짜의 작성 내용. 없으면 빈 묶음.</summary>
    public OrderEntrySheet Get(DateOnly date, long driverId)
    {
        var sheet = new OrderEntrySheet();
        using var conn = _db.OpenConnection();
        using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = "SELECT store_id, item_name, stock, out_qty, out_auto, ret, stock_auto FROM order_entry WHERE ship_date = $d AND driver_id = $v";
            cmd.Parameters.AddWithValue("$d", Key(date));
            cmd.Parameters.AddWithValue("$v", driverId);
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                int? N(int i) => r.IsDBNull(i) ? null : r.GetInt32(i);
                sheet.Set(r.GetInt64(0), r.GetString(1), new OrderEntryCell(N(2), N(3), r.GetInt32(4) != 0, N(5)) { StockAuto = r.GetInt32(6) != 0 });
            }
        }
        using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = "SELECT store_id, memo FROM order_memo WHERE ship_date = $d AND driver_id = $v";
            cmd.Parameters.AddWithValue("$d", Key(date));
            cmd.Parameters.AddWithValue("$v", driverId);
            using var r = cmd.ExecuteReader();
            while (r.Read()) sheet.Memos[r.GetInt64(0)] = r.GetString(1);
        }
        return sheet;
    }

    /// <summary>
    /// 긴급 발주로 그 날짜에만 더한 매장 (2026-12-16) : 코스 기사 직원번호 → 매장과 자리(바로 앞 매장).
    /// 목록 순서대로 넣으면 앞서 넣은 긴급 매장 뒤에 오는 자리도 맞게 들어간다.
    /// </summary>
    public Dictionary<long, List<ExtraStore>> GetExtraStores(DateOnly date)
    {
        var map = new Dictionary<long, List<ExtraStore>>();
        using var conn = _db.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT driver_id, store_id, after_id FROM order_extra_store WHERE ship_date = $d ORDER BY driver_id, seq";
        cmd.Parameters.AddWithValue("$d", Key(date));
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            if (!map.TryGetValue(r.GetInt64(0), out var list)) map[r.GetInt64(0)] = list = [];
            list.Add(new ExtraStore(r.GetInt64(1), r.IsDBNull(2) ? null : r.GetInt64(2)));
        }
        return map;
    }

    /// <summary>그 날짜 그 코스 발주서에만 매장을 더한다. afterId = 바로 앞 매장(0 = 맨 앞, null = 맨 뒤). 이미 있으면 그대로.</summary>
    public void AddExtraStore(DateOnly date, long driverId, long storeId, long? afterId = null)
    {
        using var conn = _db.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "INSERT OR IGNORE INTO order_extra_store (ship_date, driver_id, store_id, seq, after_id, updated_at) " +
                          "VALUES ($d, $v, $s, (SELECT COALESCE(MAX(seq), 0) + 1 FROM order_extra_store WHERE ship_date = $d AND driver_id = $v), $a, $t)";
        cmd.Parameters.AddWithValue("$d", Key(date));
        cmd.Parameters.AddWithValue("$v", driverId);
        cmd.Parameters.AddWithValue("$s", storeId);
        cmd.Parameters.AddWithValue("$a", (object?)afterId ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$t", Now);
        cmd.ExecuteNonQuery();
    }

    /// <summary>긴급 매장의 자리를 다시 저장한다 (순서 바꾸기). extras 순서가 넣는 순서(seq).</summary>
    public void SetExtraOrder(DateOnly date, long driverId, IReadOnlyList<ExtraStore> extras)
    {
        using var conn = _db.OpenConnection();
        using var tx = conn.BeginTransaction();
        // 목록에 없는 긴급 매장 줄(코스에 이미 있는 매장 등)은 지운다 : 화면 순서가 기준
        using (var del = conn.CreateCommand())
        {
            del.Transaction = tx;
            del.CommandText = "DELETE FROM order_extra_store WHERE ship_date = $d AND driver_id = $v" +
                              (extras.Count == 0 ? "" : $" AND store_id NOT IN ({string.Join(",", extras.Select(e => e.StoreId))})");
            del.Parameters.AddWithValue("$d", Key(date));
            del.Parameters.AddWithValue("$v", driverId);
            del.ExecuteNonQuery();
        }
        for (int i = 0; i < extras.Count; i++)
        {
            using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = "UPDATE order_extra_store SET seq = $q, after_id = $a, updated_at = $t WHERE ship_date = $d AND driver_id = $v AND store_id = $s";
            cmd.Parameters.AddWithValue("$d", Key(date));
            cmd.Parameters.AddWithValue("$v", driverId);
            cmd.Parameters.AddWithValue("$s", extras[i].StoreId);
            cmd.Parameters.AddWithValue("$q", i + 1);
            cmd.Parameters.AddWithValue("$a", (object?)extras[i].AfterId ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$t", Now);
            cmd.ExecuteNonQuery();
        }
        tx.Commit();
    }

    /// <summary>더한 매장을 뺀다. 그 매장에 그 날짜 그 코스로 적은 재고·반품·출고·메모도 함께 지운다.</summary>
    public void RemoveExtraStore(DateOnly date, long driverId, long storeId)
    {
        using var conn = _db.OpenConnection();
        using var tx = conn.BeginTransaction();
        foreach (var table in new[] { "order_extra_store", "order_entry", "order_memo" })
        {
            using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = $"DELETE FROM {table} WHERE ship_date = $d AND driver_id = $v AND store_id = $s";
            cmd.Parameters.AddWithValue("$d", Key(date));
            cmd.Parameters.AddWithValue("$v", driverId);
            cmd.Parameters.AddWithValue("$s", storeId);
            cmd.ExecuteNonQuery();
        }
        tx.Commit();
    }

    /// <summary>
    /// 지난 배송 날짜들의 칸 (출고량 산정용) : (날짜, 매장, 품목 이름) → 칸. 코스 기사와 상관없이 매장으로 찾는다.
    /// 같은 날 같은 매장이 두 코스에 있으면 재고를 적은 쪽을 쓴다.
    /// </summary>
    public Dictionary<(DateOnly Date, long StoreId, string Item), OrderEntryCell> GetCells(IEnumerable<(DateOnly Date, long StoreId)> keys)
    {
        var result = new Dictionary<(DateOnly, long, string), OrderEntryCell>();
        var want = keys.Distinct().ToList();
        if (want.Count == 0) return result;
        using var conn = _db.OpenConnection();
        foreach (var date in want.Select(k => k.Date).Distinct())
        {
            var stores = want.Where(k => k.Date == date).Select(k => k.StoreId).ToHashSet();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT store_id, item_name, stock, out_qty, out_auto, ret, stock_auto FROM order_entry WHERE ship_date = $d";
            cmd.Parameters.AddWithValue("$d", Key(date));
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                long id = r.GetInt64(0);
                if (!stores.Contains(id)) continue;
                int? N(int i) => r.IsDBNull(i) ? null : r.GetInt32(i);
                var cell = new OrderEntryCell(N(2), N(3), r.GetInt32(4) != 0, N(5)) { StockAuto = r.GetInt32(6) != 0 };
                var key = (date, id, r.GetString(1));
                if (!result.TryGetValue(key, out var had) || had.Stock is null) result[key] = cell;
            }
        }
        return result;
    }

    /// <summary>한 칸 저장. 칸이 모두 비면 지운다.</summary>
    public void SaveCell(DateOnly date, long driverId, long storeId, string item, OrderEntryCell cell)
    {
        using var conn = _db.OpenConnection();
        SaveCell(conn, null, date, driverId, storeId, item, cell);
    }

    /// <summary>여러 칸을 한 번에 저장 (출고·재고 자동 채우기).</summary>
    public void SaveCells(DateOnly date, long driverId, IEnumerable<(long StoreId, string Item, OrderEntryCell Cell)> cells)
    {
        using var conn = _db.OpenConnection();
        using var tx = conn.BeginTransaction();
        foreach (var (id, item, cell) in cells) SaveCell(conn, tx, date, driverId, id, item, cell);
        tx.Commit();
    }

    private static void SaveCell(Microsoft.Data.Sqlite.SqliteConnection conn, Microsoft.Data.Sqlite.SqliteTransaction? tx,
                                 DateOnly date, long driverId, long storeId, string item, OrderEntryCell cell)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.Parameters.AddWithValue("$d", Key(date));
        cmd.Parameters.AddWithValue("$v", driverId);
        cmd.Parameters.AddWithValue("$s", storeId);
        cmd.Parameters.AddWithValue("$i", item);
        if (cell.IsEmpty)
        {
            cmd.CommandText = "DELETE FROM order_entry WHERE ship_date = $d AND driver_id = $v AND store_id = $s AND item_name = $i";
        }
        else
        {
            cmd.CommandText = """
                INSERT INTO order_entry (ship_date, driver_id, store_id, item_name, stock, out_qty, out_auto, ret, stock_auto, updated_at)
                VALUES ($d, $v, $s, $i, $st, $o, $a, $r, $sa, $t)
                ON CONFLICT(ship_date, driver_id, store_id, item_name) DO UPDATE SET
                    stock = excluded.stock, out_qty = excluded.out_qty, out_auto = excluded.out_auto,
                    ret = excluded.ret, stock_auto = excluded.stock_auto, updated_at = excluded.updated_at
                """;
            cmd.Parameters.AddWithValue("$st", (object?)cell.Stock ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$o", (object?)cell.Out ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$a", cell.OutAuto ? 1 : 0);
            cmd.Parameters.AddWithValue("$r", (object?)cell.Return ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$sa", cell.StockAuto ? 1 : 0);
            cmd.Parameters.AddWithValue("$t", Now);
        }
        cmd.ExecuteNonQuery();
    }

    /// <summary>날짜의 코스(직원번호)별 채운 칸 수 (재고·출고·반품 지우기 안내용).</summary>
    public Dictionary<long, int> CountCells(DateOnly date)
    {
        var map = new Dictionary<long, int>();
        using var conn = _db.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT driver_id, COUNT(*) FROM order_entry WHERE ship_date = $d GROUP BY driver_id";
        cmd.Parameters.AddWithValue("$d", Key(date));
        using var r = cmd.ExecuteReader();
        while (r.Read()) map[r.GetInt64(0)] = r.GetInt32(1);
        return map;
    }

    /// <summary>날짜의 코스(기사)별 출고가 적힌 칸 수 (발주서 작성 [출고 지우기], 2026-12-16).</summary>
    public Dictionary<long, int> CountOuts(DateOnly date)
    {
        var map = new Dictionary<long, int>();
        using var conn = _db.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT driver_id, COUNT(*) FROM order_entry WHERE ship_date = $d AND out_qty IS NOT NULL GROUP BY driver_id";
        cmd.Parameters.AddWithValue("$d", Key(date));
        using var r = cmd.ExecuteReader();
        while (r.Read()) map[r.GetInt64(0)] = r.GetInt32(1);
        return map;
    }

    /// <summary>
    /// 날짜의 출고만 지운다 (발주서 작성 [출고 지우기], 2026-12-16 사용자 요청). 재고·반품·메모는 남긴다.
    /// 자동으로 채운 출고와 직접 적은 출고 모두. 출고를 지워 재고·반품도 없는 칸은 줄을 없앤다.
    /// driverId가 있으면 그 코스만, 없으면 그 날짜 모든 코스. 지운 출고 칸 수를 돌려준다.
    /// </summary>
    public int ClearOuts(DateOnly date, long? driverId = null)
    {
        using var conn = _db.OpenConnection();
        using var tx = conn.BeginTransaction();
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        string where = "ship_date = $d" + (driverId is null ? "" : " AND driver_id = $v");
        cmd.Parameters.AddWithValue("$d", Key(date));
        if (driverId is not null) cmd.Parameters.AddWithValue("$v", driverId.Value);
        cmd.CommandText = $"UPDATE order_entry SET out_qty = NULL, out_auto = 0, updated_at = $t WHERE {where} AND out_qty IS NOT NULL";
        cmd.Parameters.AddWithValue("$t", Now);
        int n = cmd.ExecuteNonQuery();
        cmd.CommandText = $"DELETE FROM order_entry WHERE {where} AND stock IS NULL AND out_qty IS NULL AND ret IS NULL";
        cmd.ExecuteNonQuery();
        tx.Commit();
        return n;
    }

    /// <summary>
    /// 날짜의 재고·출고·반품을 모두 지운다 (발주서 작성 [모두 지우기], requirement 8.6). 매장 메모는 남긴다.
    /// driverId가 있으면 그 코스만, 없으면 그 날짜 모든 코스. 지운 칸 수를 돌려준다.
    /// </summary>
    public int ClearCells(DateOnly date, long? driverId = null)
    {
        using var conn = _db.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = driverId is null
            ? "DELETE FROM order_entry WHERE ship_date = $d"
            : "DELETE FROM order_entry WHERE ship_date = $d AND driver_id = $v";
        cmd.Parameters.AddWithValue("$d", Key(date));
        if (driverId is not null) cmd.Parameters.AddWithValue("$v", driverId.Value);
        return cmd.ExecuteNonQuery();
    }

    /// <summary>매장 메모 저장. 비우면 지운다.</summary>
    public void SaveMemo(DateOnly date, long driverId, long storeId, string? memo)
    {
        using var conn = _db.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.Parameters.AddWithValue("$d", Key(date));
        cmd.Parameters.AddWithValue("$v", driverId);
        cmd.Parameters.AddWithValue("$s", storeId);
        if (string.IsNullOrWhiteSpace(memo))
        {
            cmd.CommandText = "DELETE FROM order_memo WHERE ship_date = $d AND driver_id = $v AND store_id = $s";
        }
        else
        {
            cmd.CommandText = """
                INSERT INTO order_memo (ship_date, driver_id, store_id, memo, updated_at) VALUES ($d, $v, $s, $m, $t)
                ON CONFLICT(ship_date, driver_id, store_id) DO UPDATE SET memo = excluded.memo, updated_at = excluded.updated_at
                """;
            cmd.Parameters.AddWithValue("$m", memo.Trim());
            cmd.Parameters.AddWithValue("$t", Now);
        }
        cmd.ExecuteNonQuery();
    }
}
