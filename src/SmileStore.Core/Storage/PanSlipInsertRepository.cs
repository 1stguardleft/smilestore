using System.Globalization;
using SmileStore.Core.Firebird;

namespace SmileStore.Core.Storage;

/// <summary>
/// 판매박사 전표 넣기 기록 (requirement 8.7 2단계, 2026-12-13). 넣은 전표마다 번호·금액·넣은 DB를 남기고,
/// 판매박사에서 지워진 것을 확인하면 undone_at만 채움(기록은 지우지 않음). 2026-12-13부터 프로그램에서 지우는 버튼은 없고 판매박사에서 직접 지움.
/// </summary>
public sealed class PanSlipInsertRepository
{
    private readonly SmileDatabase _db;

    public PanSlipInsertRepository(SmileDatabase db) => _db = db;

    public sealed record Entry(long Id, DateTime At, DateOnly ShipDate, long DriverId, string StoreName, string Kind,
                               long SlipId, long StoreId, int LineCount, decimal Total, string Target);

    private const string TimeFmt = "yyyy-MM-dd HH:mm:ss";

    public void Record(DateTime at, DateOnly shipDate, long driverId, string courseName, string target, string? backupFile,
                       IReadOnlyList<PanSlipInserted> slips)
    {
        using var conn = _db.OpenConnection();
        using var tx = conn.BeginTransaction();
        foreach (var s in slips)
        {
            using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = """
                INSERT INTO pan_slip_insert (insert_at, ship_date, driver_id, course_name, store_id, store_name, kind, slip_id,
                    line_from, line_to, line_count, total_qty, total_amount, target, backup_file)
                VALUES ($at, $d, $drv, $cn, $sid, $sn, $k, $slip, $lf, $lt, $lc, $q, $a, $tg, $bk)
                """;
            cmd.Parameters.AddWithValue("$at", at.ToString(TimeFmt, CultureInfo.InvariantCulture));
            cmd.Parameters.AddWithValue("$d", shipDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
            cmd.Parameters.AddWithValue("$drv", driverId);
            cmd.Parameters.AddWithValue("$cn", courseName);
            cmd.Parameters.AddWithValue("$sid", s.Slip.StoreId);
            cmd.Parameters.AddWithValue("$sn", s.Slip.StoreName);
            cmd.Parameters.AddWithValue("$k", s.Slip.Kind.ToString());
            cmd.Parameters.AddWithValue("$slip", s.TopId);
            cmd.Parameters.AddWithValue("$lf", s.FirstLineId);
            cmd.Parameters.AddWithValue("$lt", s.LastLineId);
            cmd.Parameters.AddWithValue("$lc", s.Slip.Lines.Count);
            cmd.Parameters.AddWithValue("$q", s.Slip.TotalQty);
            cmd.Parameters.AddWithValue("$a", (long)Math.Round(s.Slip.Total, MidpointRounding.AwayFromZero));
            cmd.Parameters.AddWithValue("$tg", target);
            cmd.Parameters.AddWithValue("$bk", (object?)backupFile ?? DBNull.Value);
            cmd.ExecuteNonQuery();
        }
        tx.Commit();
    }

    /// <summary>그 날짜·코스에 넣고 아직 지우지 않은 전표 (같은 DB에 넣은 것만).</summary>
    public List<Entry> Active(DateOnly shipDate, long driverId, string target)
    {
        using var conn = _db.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT id, insert_at, ship_date, driver_id, store_name, kind, slip_id, store_id, line_count, total_amount, target
              FROM pan_slip_insert
             WHERE ship_date = $d AND driver_id = $drv AND target = $tg AND undone_at IS NULL
             ORDER BY slip_id
            """;
        cmd.Parameters.AddWithValue("$d", shipDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        cmd.Parameters.AddWithValue("$drv", driverId);
        cmd.Parameters.AddWithValue("$tg", target);
        using var r = cmd.ExecuteReader();
        var list = new List<Entry>();
        while (r.Read())
            list.Add(new Entry(r.GetInt64(0), DateTime.ParseExact(r.GetString(1), TimeFmt, CultureInfo.InvariantCulture),
                DateOnly.ParseExact(r.GetString(2), "yyyy-MM-dd", CultureInfo.InvariantCulture), r.GetInt64(3),
                r.IsDBNull(4) ? "" : r.GetString(4), r.GetString(5), r.GetInt64(6), r.GetInt64(7), r.GetInt32(8), r.GetInt64(9), r.GetString(10)));
        return list;
    }

    /// <summary>판매박사에 그 전표가 없어진 것을 확인한 때를 남긴다(Active에서 빠짐).</summary>
    public void MarkUndone(IEnumerable<long> ids, DateTime at)
    {
        using var conn = _db.OpenConnection();
        using var tx = conn.BeginTransaction();
        foreach (var id in ids)
        {
            using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = "UPDATE pan_slip_insert SET undone_at = $at WHERE id = $id";
            cmd.Parameters.AddWithValue("$at", at.ToString(TimeFmt, CultureInfo.InvariantCulture));
            cmd.Parameters.AddWithValue("$id", id);
            cmd.ExecuteNonQuery();
        }
        tx.Commit();
    }
}
