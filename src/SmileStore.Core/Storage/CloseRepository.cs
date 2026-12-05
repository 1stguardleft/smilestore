using Microsoft.Data.Sqlite;
using SmileStore.Core.Reconcile;

namespace SmileStore.Core.Storage;

/// <summary>
/// 일정산 결과·확인메모 저장. 같은 날짜를 다시 정산하면 결과(close_run/close_result)는
/// 새로 쓰지만 확인메모(close_memo)는 유지한다(요구사항 5.7).
/// </summary>
public sealed class CloseRepository
{
    private readonly SmileDatabase _db;

    public CloseRepository(SmileDatabase db) => _db = db;

    /// <summary>날짜별 정산 현황(달력 표시용).</summary>
    public readonly record struct CloseStatus(bool Ran, int CheckCount, int Total);

    /// <summary>해당 월의 날짜별 정산 현황(최근 실행 기준).</summary>
    public Dictionary<DateOnly, CloseStatus> GetMonthStatuses(int year, int month)
    {
        var map = new Dictionary<DateOnly, CloseStatus>();
        var first = new DateOnly(year, month, 1);
        var last = first.AddMonths(1).AddDays(-1);
        using var conn = _db.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT close_date, check_count, total_count FROM close_run
            WHERE close_date BETWEEN $s AND $e
            ORDER BY id
            """;
        cmd.Parameters.AddWithValue("$s", first.ToString("yyyy-MM-dd"));
        cmd.Parameters.AddWithValue("$e", last.ToString("yyyy-MM-dd"));
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            var d = DateOnly.Parse(r.GetString(0)); // 뒤 레코드가 앞을 덮어 최신 실행이 남음
            map[d] = new CloseStatus(true, r.GetInt32(1), r.GetInt32(2));
        }
        return map;
    }

    /// <summary>해당 날짜의 저장된 확인메모를 (점포코드|구분 → 메모)로 돌려준다.</summary>
    public Dictionary<string, string> GetMemos(DateOnly date)
    {
        var map = new Dictionary<string, string>();
        using var conn = _db.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT store_code, kind, memo FROM close_memo WHERE close_date = $d";
        cmd.Parameters.AddWithValue("$d", date.ToString("yyyy-MM-dd"));
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            var memo = r.IsDBNull(2) ? "" : r.GetString(2);
            if (!string.IsNullOrEmpty(memo))
                map[MemoKey(r.GetString(0), r.GetString(1))] = memo;
        }
        return map;
    }

    /// <summary>확인메모 1건을 저장(또는 갱신)한다.</summary>
    public void SaveMemo(DateOnly date, string storeCode, TradeKind kind, string memo)
    {
        using var conn = _db.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT INTO close_memo (close_date, store_code, kind, memo, updated_at)
            VALUES ($d, $c, $k, $m, $u)
            ON CONFLICT(close_date, store_code, kind)
            DO UPDATE SET memo = $m, updated_at = $u;
            """;
        cmd.Parameters.AddWithValue("$d", date.ToString("yyyy-MM-dd"));
        cmd.Parameters.AddWithValue("$c", storeCode);
        cmd.Parameters.AddWithValue("$k", kind.ToString());
        cmd.Parameters.AddWithValue("$m", memo);
        cmd.Parameters.AddWithValue("$u", DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
        cmd.ExecuteNonQuery();
    }

    /// <summary>결과 행에 저장된 확인메모를 채워 넣는다.</summary>
    public void ApplyMemos(DateOnly date, IEnumerable<ReconcileRow> rows)
    {
        var memos = GetMemos(date);
        foreach (var row in rows)
            if (memos.TryGetValue(MemoKey(row.StoreCode, row.Kind.ToString()), out var m))
                row.Memo = m;
    }

    /// <summary>정산 결과를 저장한다(같은 날짜의 기존 결과는 교체, 메모는 유지). run_id 반환.</summary>
    public long SaveResult(ReconcileResult result, DateTime? panmaeDbTime)
    {
        var dateStr = result.CloseDate.ToString("yyyy-MM-dd");
        using var conn = _db.OpenConnection();
        using var tx = conn.BeginTransaction();

        // 같은 날짜의 기존 결과 삭제(메모 테이블은 건드리지 않음).
        using (var del = conn.CreateCommand())
        {
            del.Transaction = tx;
            del.CommandText = "DELETE FROM close_run WHERE close_date = $d;"; // close_result는 CASCADE
            del.Parameters.AddWithValue("$d", dateStr);
            del.ExecuteNonQuery();
        }

        long runId;
        using (var ins = conn.CreateCommand())
        {
            ins.Transaction = tx;
            ins.CommandText = """
                INSERT INTO close_run
                    (close_date, ran_at, panmae_db_time, total_count, ok_count, check_count, zero_count, pan_sum, sev_sum)
                VALUES ($d, $ran, $dbt, $total, $ok, $chk, $zero, $psum, $ssum);
                SELECT last_insert_rowid();
                """;
            ins.Parameters.AddWithValue("$d", dateStr);
            ins.Parameters.AddWithValue("$ran", DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
            ins.Parameters.AddWithValue("$dbt",
                (object?)panmaeDbTime?.ToString("yyyy-MM-dd HH:mm:ss") ?? DBNull.Value);
            ins.Parameters.AddWithValue("$total", result.Summary.Total);
            ins.Parameters.AddWithValue("$ok", result.Summary.OkCount);
            ins.Parameters.AddWithValue("$chk", result.Summary.CheckCount);
            ins.Parameters.AddWithValue("$zero", result.Summary.ZeroCount);
            ins.Parameters.AddWithValue("$psum", (long)result.Summary.PanSum);
            ins.Parameters.AddWithValue("$ssum", (long)result.Summary.SevSum);
            runId = (long)ins.ExecuteScalar()!;
        }

        foreach (var row in result.Rows)
        {
            using var ins = conn.CreateCommand();
            ins.Transaction = tx;
            ins.CommandText = """
                INSERT INTO close_result
                    (run_id, close_date, store_code, store_name, kind, status, rank,
                     pan_amount, sev_amount, diff, quantity, adjust_date, note)
                VALUES ($run, $d, $code, $name, $kind, $status, $rank,
                        $pan, $sev, $diff, $qty, $adj, $note);
                """;
            ins.Parameters.AddWithValue("$run", runId);
            ins.Parameters.AddWithValue("$d", dateStr);
            ins.Parameters.AddWithValue("$code", row.StoreCode);
            ins.Parameters.AddWithValue("$name", row.StoreName);
            ins.Parameters.AddWithValue("$kind", row.Kind.ToString());
            ins.Parameters.AddWithValue("$status", row.Status.ToDisplay());
            ins.Parameters.AddWithValue("$rank", row.Rank);
            ins.Parameters.AddWithValue("$pan", (object?)(row.PanAmount is { } p ? (long)p : (long?)null) ?? DBNull.Value);
            ins.Parameters.AddWithValue("$sev", (object?)(row.SevAmount is { } s ? (long)s : (long?)null) ?? DBNull.Value);
            ins.Parameters.AddWithValue("$diff", (long)row.Diff);
            ins.Parameters.AddWithValue("$qty", (object?)(row.Quantity is { } q ? (long)q : (long?)null) ?? DBNull.Value);
            ins.Parameters.AddWithValue("$adj",
                (object?)row.AdjustDate?.ToString("yyyy-MM-dd") ?? DBNull.Value);
            ins.Parameters.AddWithValue("$note", row.Note);
            ins.ExecuteNonQuery();
        }

        tx.Commit();
        return runId;
    }

    private static string MemoKey(string code, string kind) => code + "|" + kind;
}
