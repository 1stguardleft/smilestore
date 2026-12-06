using Microsoft.Data.Sqlite;
using SmileStore.Core.Reconcile;

namespace SmileStore.Core.Storage;

/// <summary>
/// 일정산 결과·확인메모 저장. 같은 날짜(기준 출고일)를 다시 정산하면 결과(close_run/close_result)는
/// 새로 쓰지만 확인메모는 유지한다(요구사항 5.7). 누적 방식의 메모는 close_item_memo에 "같은 건" 단위로 둔다.
/// </summary>
public sealed class CloseRepository
{
    private readonly SmileDatabase _db;

    public CloseRepository(SmileDatabase db) => _db = db;

    /// <summary>날짜별 정산 현황(달력 표시용).</summary>
    public readonly record struct CloseStatus(bool Ran, int CheckCount, int Total);

    /// <summary>
    /// 해당 월의 날짜별 정산 현황. 누적 방식은 그달 최근 결과를 출고일(없으면 입고일)별로 나눈 건수,
    /// 기존 하루치 방식은 그날 실행 결과. CheckCount는 확인메모가 아직 비어 있는 확인 필요 건 수
    /// (요구사항 6.2 : 확인 필요 건의 메모가 모두 입력되면 "정산 완료").
    /// </summary>
    public Dictionary<DateOnly, CloseStatus> GetMonthStatuses(int year, int month)
    {
        var map = new Dictionary<DateOnly, CloseStatus>();
        var first = new DateOnly(year, month, 1);
        var last = first.AddMonths(1).AddDays(-1);
        using var conn = _db.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT r.close_date,
                   (SELECT COUNT(*) FROM close_result x
                     WHERE x.run_id = r.id AND x.rank <= 3
                       AND COALESCE(
                             CASE WHEN x.memo_key IS NOT NULL
                                  THEN (SELECT m.memo FROM close_item_memo m WHERE m.memo_key = x.memo_key)
                                  ELSE (SELECT m.memo FROM close_memo m
                                         WHERE m.close_date = x.close_date AND m.store_code = x.store_code AND m.kind = x.kind)
                             END, '') = ''),
                   r.total_count,
                   r.settle_date IS NOT NULL
              FROM close_run r
             WHERE r.close_date BETWEEN $s AND $e
             ORDER BY r.id
            """;
        cmd.Parameters.AddWithValue("$s", first.ToString("yyyy-MM-dd"));
        cmd.Parameters.AddWithValue("$e", last.ToString("yyyy-MM-dd"));
        bool anyCumulative = false;
        using (var r = cmd.ExecuteReader())
        {
            while (r.Read())
            {
                var d = DateOnly.Parse(r.GetString(0)); // 뒤 레코드가 앞을 덮어 최신 실행이 남음
                bool cumulative = r.GetBoolean(3);
                anyCumulative |= cumulative;
                // 누적 방식 실행은 아래에서 날짜별로 다시 센다. 여기서는 "정산한 날"만 표시
                map[d] = cumulative ? new CloseStatus(true, 0, 0) : new CloseStatus(true, r.GetInt32(1), r.GetInt32(2));
            }
        }
        if (!anyCumulative) return map;

        // 누적 방식(요구사항 5장) : 그달의 가장 최근 결과(가장 늦은 기준 출고일)가 그달 1일부터 모두 다시 맞춘 것이므로,
        // 그 결과의 행을 출고일(없으면 입고일) 날짜별로 나눠 센다. 앞선 결과의 건수를 그대로 쓰면 날마다 누적되어 보인다.
        // 기준 출고일 이후 날짜의 세븐 입고도 그 입고일 날짜로 센다(ReconcileResult.DayOf, 날짜별 결과 엑셀과 같은 규칙).
        using var latest = conn.CreateCommand();
        latest.CommandText = """
            SELECT COALESCE(x.pan_date, x.sev_date, x.close_date) AS day,
                   COUNT(*),
                   SUM(CASE WHEN x.rank <= 3
                             AND COALESCE((SELECT m.memo FROM close_item_memo m WHERE m.memo_key = x.memo_key), '') = ''
                            THEN 1 ELSE 0 END)
              FROM close_result x
             WHERE x.run_id = (SELECT r.id FROM close_run r
                                WHERE r.close_date BETWEEN $s AND $e AND r.settle_date IS NOT NULL
                                ORDER BY r.close_date DESC, r.id DESC LIMIT 1)
             GROUP BY day
            """;
        latest.Parameters.AddWithValue("$s", first.ToString("yyyy-MM-dd"));
        latest.Parameters.AddWithValue("$e", last.ToString("yyyy-MM-dd"));
        using var lr = latest.ExecuteReader();
        while (lr.Read())
        {
            var d = DateOnly.Parse(lr.GetString(0));
            if (d < first || d > last) continue;
            map[d] = new CloseStatus(true, lr.GetInt32(2), lr.GetInt32(1));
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

    /// <summary>
    /// 결과 한 행의 확인메모를 저장한다. 누적 방식 행(출고일·입고일이 있음)은 "같은 건" 키로 저장해
    /// 다음 기준 출고일 결과에도 이어지게 하고, 기존 하루치 행은 날짜·점포·구분으로 저장한다.
    /// </summary>
    /// <summary>
    /// 결과 한 행의 확인메모를 삭제한다(저장된 기록 자체를 지움). 같은 건이 다음 정산에 다시 나와도 메모는 비어 있다.
    /// </summary>
    public void DeleteMemo(DateOnly date, ReconcileRow row)
    {
        using var conn = _db.OpenConnection();
        using var cmd = conn.CreateCommand();
        if (row.PanDate is null && row.SevDate is null)
        {
            cmd.CommandText = "DELETE FROM close_memo WHERE close_date = $d AND store_code = $c AND kind = $k";
            cmd.Parameters.AddWithValue("$d", date.ToString("yyyy-MM-dd"));
            cmd.Parameters.AddWithValue("$c", row.StoreCode);
            cmd.Parameters.AddWithValue("$k", row.Kind.ToString());
        }
        else
        {
            cmd.CommandText = "DELETE FROM close_item_memo WHERE memo_key = $k";
            cmd.Parameters.AddWithValue("$k", row.MemoKey);
        }
        cmd.ExecuteNonQuery();
        row.Memo = "";
    }

    public void SaveMemo(DateOnly date, ReconcileRow row, string memo)
    {
        if (row.PanDate is null && row.SevDate is null)
        {
            SaveMemo(date, row.StoreCode, row.Kind, memo);
            return;
        }
        using var conn = _db.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT INTO close_item_memo (memo_key, store_code, kind, memo, close_date, updated_at)
            VALUES ($k, $c, $kind, $m, $d, $u)
            ON CONFLICT(memo_key) DO UPDATE SET memo = $m, close_date = $d, updated_at = $u;
            """;
        cmd.Parameters.AddWithValue("$k", row.MemoKey);
        cmd.Parameters.AddWithValue("$c", row.StoreCode);
        cmd.Parameters.AddWithValue("$kind", row.Kind.ToString());
        cmd.Parameters.AddWithValue("$m", memo);
        cmd.Parameters.AddWithValue("$d", date.ToString("yyyy-MM-dd"));
        cmd.Parameters.AddWithValue("$u", DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
        cmd.ExecuteNonQuery();
    }

    /// <summary>확인메모 1건을 저장(또는 갱신)한다(기존 하루치 방식).</summary>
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

    /// <summary>
    /// 결과 행에 저장된 확인메모를 채워 넣는다. 누적 방식 행은 "같은 건" 메모(이전 결과에서 적은 것 포함),
    /// 기존 하루치 행은 그 날짜의 메모.
    /// </summary>
    public void ApplyMemos(DateOnly date, IEnumerable<ReconcileRow> rows)
    {
        var list = rows.ToList();
        var legacy = GetMemos(date);
        var items = GetItemMemos(list.Where(r => r.PanDate is not null || r.SevDate is not null).Select(r => r.MemoKey));
        foreach (var row in list)
        {
            if (row.PanDate is not null || row.SevDate is not null)
            {
                if (items.TryGetValue(row.MemoKey, out var m)) row.Memo = m;
            }
            else if (legacy.TryGetValue(MemoKey(row.StoreCode, row.Kind.ToString()), out var m))
                row.Memo = m;
        }
    }

    private Dictionary<string, string> GetItemMemos(IEnumerable<string> keys)
    {
        var want = keys.ToHashSet();
        var map = new Dictionary<string, string>();
        if (want.Count == 0) return map;
        using var conn = _db.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT memo_key, memo FROM close_item_memo WHERE memo IS NOT NULL AND memo <> ''";
        using var r = cmd.ExecuteReader();
        while (r.Read())
            if (want.Contains(r.GetString(0))) map[r.GetString(0)] = r.GetString(1);
        return map;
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
                    (close_date, ran_at, panmae_db_time, total_count, ok_count, check_count, zero_count, pan_sum, sev_sum,
                     settle_date, pan_from, pan_to, sev_from, sev_to)
                VALUES ($d, $ran, $dbt, $total, $ok, $chk, $zero, $psum, $ssum,
                        $settle, $pf, $pt, $sf, $st);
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
            var per = result.Period;
            ins.Parameters.AddWithValue("$settle", (object?)per?.SettleDate.ToString("yyyy-MM-dd") ?? DBNull.Value);
            ins.Parameters.AddWithValue("$pf", (object?)per?.PanFrom.ToString("yyyy-MM-dd") ?? DBNull.Value);
            ins.Parameters.AddWithValue("$pt", (object?)per?.PanTo.ToString("yyyy-MM-dd") ?? DBNull.Value);
            ins.Parameters.AddWithValue("$sf", (object?)per?.SevFrom.ToString("yyyy-MM-dd") ?? DBNull.Value);
            ins.Parameters.AddWithValue("$st", (object?)per?.SevTo.ToString("yyyy-MM-dd") ?? DBNull.Value);
            runId = (long)ins.ExecuteScalar()!;
        }

        foreach (var row in result.Rows)
        {
            using var ins = conn.CreateCommand();
            ins.Transaction = tx;
            ins.CommandText = """
                INSERT INTO close_result
                    (run_id, close_date, store_code, store_name, kind, status, rank,
                     pan_amount, sev_amount, diff, quantity, adjust_date, note, pan_date, sev_date, memo_key)
                VALUES ($run, $d, $code, $name, $kind, $status, $rank,
                        $pan, $sev, $diff, $qty, $adj, $note, $pd, $sd, $mk);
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
            ins.Parameters.AddWithValue("$pd", (object?)row.PanDate?.ToString("yyyy-MM-dd") ?? DBNull.Value);
            ins.Parameters.AddWithValue("$sd", (object?)row.SevDate?.ToString("yyyy-MM-dd") ?? DBNull.Value);
            bool dated = row.PanDate is not null || row.SevDate is not null;
            ins.Parameters.AddWithValue("$mk", dated ? row.MemoKey : DBNull.Value);
            ins.ExecuteNonQuery();
        }

        tx.Commit();
        return runId;
    }

    private static string MemoKey(string code, string kind) => code + "|" + kind;
}
