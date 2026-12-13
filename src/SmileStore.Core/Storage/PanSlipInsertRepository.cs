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

    public void Record(DateTime at, DateOnly shipDate, long driverId, string courseName, string target,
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
            cmd.Parameters.AddWithValue("$bk", DBNull.Value);   // 백업은 2026-12-13에 뺌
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

    // ---- 넣기 시도 (2026-12-13) ----

    public const string Success = "성공", Failed = "실패", Cancelled = "취소", Changed = "자료 바뀜";

    public sealed record Attempt(DateTime At, DateOnly ShipDate, string CourseName, string Target, int SlipCount, long Total,
                                 string Result, string SlipIds, string Message, bool DevMode);

    /// <summary>[판매박사에 넣기] 한 번의 결과를 남긴다 (성공·실패·취소·자료 바뀜).</summary>
    public void RecordAttempt(DateTime at, DateOnly shipDate, long driverId, string courseName, string target,
                              int slipCount, decimal total, string result, IEnumerable<long>? slipIds, string? message, bool devMode)
    {
        using var conn = _db.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT INTO pan_slip_attempt (attempt_at, ship_date, driver_id, course_name, target, slip_count, total_amount, result, slip_ids, message, dev_mode)
            VALUES ($at, $d, $drv, $cn, $tg, $n, $a, $r, $ids, $m, $dev)
            """;
        cmd.Parameters.AddWithValue("$at", at.ToString(TimeFmt, CultureInfo.InvariantCulture));
        cmd.Parameters.AddWithValue("$d", shipDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        cmd.Parameters.AddWithValue("$drv", driverId);
        cmd.Parameters.AddWithValue("$cn", courseName);
        cmd.Parameters.AddWithValue("$tg", target);
        cmd.Parameters.AddWithValue("$n", slipCount);
        cmd.Parameters.AddWithValue("$a", (long)Math.Round(total, MidpointRounding.AwayFromZero));
        cmd.Parameters.AddWithValue("$r", result);
        var ids = slipIds is null ? "" : string.Join(", ", slipIds);
        cmd.Parameters.AddWithValue("$ids", ids.Length == 0 ? DBNull.Value : ids);
        cmd.Parameters.AddWithValue("$m", string.IsNullOrWhiteSpace(message) ? DBNull.Value : message.Trim());
        cmd.Parameters.AddWithValue("$dev", devMode ? 1 : 0);
        cmd.ExecuteNonQuery();
    }

    /// <summary>시도 기록 (시도한 날 from~to, 최근 것부터).</summary>
    public List<Attempt> Attempts(DateOnly from, DateOnly to)
    {
        using var conn = _db.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT attempt_at, ship_date, course_name, target, slip_count, total_amount, result, slip_ids, message, dev_mode
              FROM pan_slip_attempt WHERE attempt_at >= $f AND attempt_at < $t ORDER BY attempt_at DESC, id DESC
            """;
        cmd.Parameters.AddWithValue("$f", from.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        cmd.Parameters.AddWithValue("$t", to.AddDays(1).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        using var r = cmd.ExecuteReader();
        var list = new List<Attempt>();
        while (r.Read())
            list.Add(new Attempt(DateTime.ParseExact(r.GetString(0), TimeFmt, CultureInfo.InvariantCulture),
                DateOnly.ParseExact(r.GetString(1), "yyyy-MM-dd", CultureInfo.InvariantCulture), r.IsDBNull(2) ? "" : r.GetString(2),
                r.GetString(3), r.GetInt32(4), r.GetInt64(5), r.GetString(6), r.IsDBNull(7) ? "" : r.GetString(7),
                r.IsDBNull(8) ? "" : r.GetString(8), r.GetInt32(9) != 0));
        return list;
    }

    public sealed record Inserted(DateTime At, DateOnly ShipDate, string CourseName, string StoreName, long StoreId, string Kind,
                                  long SlipId, int LineCount, int TotalQty, long Total, string Target, DateTime? GoneAt);

    /// <summary>넣은 전표 (넣은 날 from~to, 최근 것부터). GoneAt = 판매박사에서 지워진 것을 확인한 때.</summary>
    public List<Inserted> InsertedBetween(DateOnly from, DateOnly to)
    {
        using var conn = _db.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT insert_at, ship_date, course_name, store_name, store_id, kind, slip_id, line_count, total_qty, total_amount, target, undone_at
              FROM pan_slip_insert WHERE insert_at >= $f AND insert_at < $t ORDER BY insert_at DESC, slip_id
            """;
        cmd.Parameters.AddWithValue("$f", from.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        cmd.Parameters.AddWithValue("$t", to.AddDays(1).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        using var r = cmd.ExecuteReader();
        var list = new List<Inserted>();
        while (r.Read())
            list.Add(new Inserted(DateTime.ParseExact(r.GetString(0), TimeFmt, CultureInfo.InvariantCulture),
                DateOnly.ParseExact(r.GetString(1), "yyyy-MM-dd", CultureInfo.InvariantCulture), r.IsDBNull(2) ? "" : r.GetString(2),
                r.IsDBNull(3) ? "" : r.GetString(3), r.GetInt64(4), r.GetString(5), r.GetInt64(6), r.GetInt32(7), r.GetInt32(8), r.GetInt64(9),
                r.GetString(10), r.IsDBNull(11) ? null : DateTime.ParseExact(r.GetString(11), TimeFmt, CultureInfo.InvariantCulture)));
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
