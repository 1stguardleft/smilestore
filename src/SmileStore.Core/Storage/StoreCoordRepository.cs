using System.Globalization;
using SmileStore.Core.Address;

namespace SmileStore.Core.Storage;

/// <summary>매장 좌표 1곳 (프로그램 DB store_coord).</summary>
public sealed record StoreCoord(long StoreId, double Lat, double Lng, string BranchName, string BranchAddress, DateTime FetchedAt);

/// <summary>
/// 매장 좌표 저장 (2026-12-16) : 세븐 PC 홈페이지 지도 점포찾기에서 받은 좌표. 판매박사에는 좌표 칸이 없어 프로그램 DB에만 둔다.
/// 다시 받으면 짝지은 매장은 덮어쓰고, 이번에 못 짝지은 매장의 예전 좌표는 그대로 둔다(홈페이지에서 잠시 빠진 경우 등).
/// </summary>
public sealed class StoreCoordRepository
{
    private readonly SmileDatabase _db;

    public StoreCoordRepository(SmileDatabase db) => _db = db;

    public void Save(DateTime at, IEnumerable<StoreCoordRow> rows)
    {
        using var conn = _db.OpenConnection();
        using var tx = conn.BeginTransaction();
        foreach (var r in rows)
        {
            if (r.Pick is not { } b) continue;
            using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = """
                INSERT INTO store_coord (store_id, lat, lng, branch_name, branch_addr, fetched_at)
                VALUES ($id, $lat, $lng, $n, $a, $at)
                ON CONFLICT(store_id) DO UPDATE SET lat = $lat, lng = $lng, branch_name = $n, branch_addr = $a, fetched_at = $at
                """;
            cmd.Parameters.AddWithValue("$id", r.Store.Id);
            cmd.Parameters.AddWithValue("$lat", b.Lat);
            cmd.Parameters.AddWithValue("$lng", b.Lng);
            cmd.Parameters.AddWithValue("$n", b.Name);
            cmd.Parameters.AddWithValue("$a", b.Address);
            cmd.Parameters.AddWithValue("$at", at.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture));
            cmd.ExecuteNonQuery();
        }
        tx.Commit();
    }

    public IReadOnlyDictionary<long, StoreCoord> GetAll()
    {
        var map = new Dictionary<long, StoreCoord>();
        using var conn = _db.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT store_id, lat, lng, branch_name, branch_addr, fetched_at FROM store_coord";
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            var id = r.GetInt64(0);
            map[id] = new StoreCoord(id, r.GetDouble(1), r.GetDouble(2), r.IsDBNull(3) ? "" : r.GetString(3), r.IsDBNull(4) ? "" : r.GetString(4),
                DateTime.ParseExact(r.GetString(5), "yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture));
        }
        return map;
    }
}
