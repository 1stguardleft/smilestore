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
    /// 기존 하루치 방식은 그날 실행 결과. CheckCount는 대사 결과가 확인 필요이면서 처리가 "확인 전"인 건 수
    /// (요구사항 6.2·5.7, 결과 화면의 "확인할 건"과 같은 규칙 : 처리가 확인 완료·포탈에 넣음이면 뺌. 메모는 관계없음
    /// (2026-12-14 변경). 모두 빠지면 "정산 완료"). 처리가 없는 예전 하루치 방식만 메모가 있으면 뺌.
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
        // 기준 출고일 이후 날짜의 세븐 입고도 그 입고일 날짜로 센다(ReconcileResult.DayOf, 일정산 조회와 같은 규칙).
        using var latest = conn.CreateCommand();
        latest.CommandText = """
            SELECT COALESCE(x.pan_date, x.sev_date, x.close_date) AS day,
                   COUNT(*),
                   -- 확인할 건 = 확인 필요 × 처리 "확인 전" (메모는 세지 않음, 2026-12-14 변경)
                   SUM(CASE WHEN x.rank <= 3
                             -- 확인 완료 : 이 행의 모든 키가 확인 완료여야 함(ApplyMemos와 같은 규칙)
                             AND NOT ((x.pan_date IS NULL OR EXISTS (SELECT 1 FROM close_item_memo m
                                         WHERE m.memo_key = x.store_code || '|' || x.kind || '|P|' || x.pan_date AND m.confirmed <> 0))
                                  AND (x.sev_date IS NULL OR EXISTS (SELECT 1 FROM close_item_memo m
                                         WHERE m.memo_key = x.store_code || '|' || x.kind || '|S|' || x.sev_date AND m.confirmed <> 0))
                                  AND (x.pan_date IS NOT NULL OR x.sev_date IS NOT NULL))
                             -- 포탈에 넣음 (2026-12-13) : 세븐 미존재 × 입고 건을 그 정산 뒤에 포탈에 넣었으면 처리한 것
                             AND NOT (x.rank = 2 AND x.kind = '입고' AND x.pan_date IS NOT NULL
                                      AND EXISTS (SELECT 1 FROM portal_warh_input p
                                                   WHERE p.result = '성공' AND p.store_code = x.store_code
                                                     AND p.warh_date = x.pan_date AND p.input_at > run.ran_at))
                            THEN 1 ELSE 0 END)
              FROM close_result x
              JOIN close_run run ON run.id = x.run_id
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
    /// 결과 한 행의 확인메모를 지운다(확인 완료 체크는 그대로). 같은 건이 다음 정산에 다시 나와도 메모는 비어 있다.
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
            // 이 행의 모든 키(판매박사 쪽·세븐 쪽)에서 메모만 비운다. 확인 완료 체크는 남김
            cmd.CommandText = "UPDATE close_item_memo SET memo = '', updated_at = $u WHERE memo_key IN ($k1, $k2)";
            cmd.Parameters.AddWithValue("$u", DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
            cmd.Parameters.AddWithValue("$k1", (object?)row.PanKey ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$k2", (object?)row.SevKey ?? DBNull.Value);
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
        using var tx = conn.BeginTransaction();
        foreach (var key in row.MemoKeys) // 판매박사 쪽·세븐 쪽 모두에 저장 → 다음 정산에서 짝이 바뀌어도 이어짐
        {
            using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = """
                INSERT INTO close_item_memo (memo_key, store_code, kind, memo, close_date, updated_at)
                VALUES ($k, $c, $kind, $m, $d, $u)
                ON CONFLICT(memo_key) DO UPDATE SET memo = $m, close_date = $d, updated_at = $u;
                """;
            cmd.Parameters.AddWithValue("$k", key);
            cmd.Parameters.AddWithValue("$c", row.StoreCode);
            cmd.Parameters.AddWithValue("$kind", row.Kind.ToString());
            cmd.Parameters.AddWithValue("$m", memo);
            cmd.Parameters.AddWithValue("$d", date.ToString("yyyy-MM-dd"));
            cmd.Parameters.AddWithValue("$u", DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
            cmd.ExecuteNonQuery();
        }
        tx.Commit();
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
        var items = GetItemMemos(list.SelectMany(r => r.MemoKeys));
        foreach (var row in list)
        {
            var keys = row.MemoKeys;
            if (keys.Count > 0)
            {
                // 메모 : 판매박사 쪽 키부터, 없으면 세븐 쪽 키 (짝이 바뀌어도 메모는 이어짐)
                foreach (var k in keys)
                    if (items.TryGetValue(k, out var m) && m.Memo.Length > 0) { row.Memo = m.Memo; break; }
                // 확인 완료 : 이 행의 모든 키가 확인 완료일 때만. 짝이 바뀌어 새로 들어온 쪽은 아직 확인 안 한 것이므로
                // 상태(금액 불일치 등)가 다시 확인 필요로 보인다(상태는 메모와 관계없이 대사 결과 그대로).
                row.Confirmed = keys.All(k => items.TryGetValue(k, out var m) && m.Confirmed);
                // 내 확인건 : 어느 한쪽 키라도 표시돼 있으면 (짝이 바뀌어도 이어짐)
                row.Mine = keys.Any(k => items.TryGetValue(k, out var m) && m.Mine);
            }
            else if (legacy.TryGetValue(MemoKey(row.StoreCode, row.Kind.ToString()), out var m))
                row.Memo = m;
        }
    }

    private Dictionary<string, (string Memo, bool Confirmed, bool Mine)> GetItemMemos(IEnumerable<string> keys)
    {
        var want = keys.ToHashSet();
        var map = new Dictionary<string, (string, bool, bool)>();
        if (want.Count == 0) return map;
        using var conn = _db.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT memo_key, COALESCE(memo, ''), confirmed, mine FROM close_item_memo WHERE COALESCE(memo, '') <> '' OR confirmed <> 0 OR mine <> 0";
        using var r = cmd.ExecuteReader();
        while (r.Read())
            if (want.Contains(r.GetString(0))) map[r.GetString(0)] = (r.GetString(1), r.GetInt64(2) != 0, r.GetInt64(3) != 0);
        return map;
    }

    /// <summary>
    /// 확인 필요 건의 "확인 완료" 체크를 저장한다(같은 건 키). 출고일·입고일이 없는 예전 하루치 행은 지원하지 않는다.
    /// </summary>
    public void SetConfirmed(DateOnly date, ReconcileRow row, bool confirmed)
    {
        if (row.PanDate is null && row.SevDate is null)
            throw new InvalidOperationException("예전 방식 결과에는 확인 완료를 표시할 수 없습니다.");
        using var conn = _db.OpenConnection();
        using var tx = conn.BeginTransaction();
        foreach (var key in row.MemoKeys)
        {
            using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = """
                INSERT INTO close_item_memo (memo_key, store_code, kind, memo, close_date, updated_at, confirmed)
                VALUES ($k, $c, $kind, '', $d, $u, $f)
                ON CONFLICT(memo_key) DO UPDATE SET confirmed = $f, updated_at = $u;
                """;
            cmd.Parameters.AddWithValue("$k", key);
            cmd.Parameters.AddWithValue("$c", row.StoreCode);
            cmd.Parameters.AddWithValue("$kind", row.Kind.ToString());
            cmd.Parameters.AddWithValue("$d", date.ToString("yyyy-MM-dd"));
            cmd.Parameters.AddWithValue("$u", DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
            cmd.Parameters.AddWithValue("$f", confirmed ? 1 : 0);
            cmd.ExecuteNonQuery();
        }
        tx.Commit();
        row.Confirmed = confirmed;
    }

    /// <summary>
    /// "내 확인건" 표시를 저장한다(2026-12-17 사용자 요청, 같은 건 키, 판매박사 쪽·세븐 쪽 모두). 기사별 보고서에서 따로 묶는다.
    /// </summary>
    public void SetMine(DateOnly date, ReconcileRow row, bool mine)
    {
        if (row.PanDate is null && row.SevDate is null)
            throw new InvalidOperationException("예전 방식 결과에는 내 확인건을 표시할 수 없습니다.");
        using var conn = _db.OpenConnection();
        using var tx = conn.BeginTransaction();
        foreach (var key in row.MemoKeys)
        {
            using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = """
                INSERT INTO close_item_memo (memo_key, store_code, kind, memo, close_date, updated_at, mine)
                VALUES ($k, $c, $kind, '', $d, $u, $f)
                ON CONFLICT(memo_key) DO UPDATE SET mine = $f, updated_at = $u;
                """;
            cmd.Parameters.AddWithValue("$k", key);
            cmd.Parameters.AddWithValue("$c", row.StoreCode);
            cmd.Parameters.AddWithValue("$kind", row.Kind.ToString());
            cmd.Parameters.AddWithValue("$d", date.ToString("yyyy-MM-dd"));
            cmd.Parameters.AddWithValue("$u", DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
            cmd.Parameters.AddWithValue("$f", mine ? 1 : 0);
            cmd.ExecuteNonQuery();
        }
        tx.Commit();
        row.Mine = mine;
    }

    // ---- 다른 날 건과 직접 연결 (2026-12-16) ----

    /// <summary>저장된 직접 연결 전부.</summary>
    public List<ReconcileLink> GetLinks()
    {
        using var conn = _db.OpenConnection();
        return GetLinks(conn);
    }

    private static List<ReconcileLink> GetLinks(SqliteConnection conn)
    {
        var list = new List<ReconcileLink>();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT pan_key, sev_key, kind FROM close_link ORDER BY created_at";
        using var r = cmd.ExecuteReader();
        while (r.Read()) list.Add(new ReconcileLink(r.GetString(0), r.GetString(1), r.GetString(2) is "서로지움" or "세븐끼리"));
        return list;
    }

    /// <summary>
    /// 짝 없는 판매박사 건과 세븐 건을 직접 연결한다 : 연결을 저장하고, 두 건 모두 확인 완료로 표시하고 메모를 적는다.
    /// 두 건 중 하나라도 다른 건과 연결돼 있었으면 그 연결은 지운다. 묶인 한 건을 돌려준다.
    /// </summary>
    public ReconcileRow Link(DateOnly date, ReconcileRow pan, ReconcileRow sev, string memo)
    {
        var linked = ReconcileLinks.Combine(pan, sev);
        using (var conn = _db.OpenConnection())
        using (var tx = conn.BeginTransaction())
        {
            DeleteLinks(conn, tx, pan.PanKey!, sev.SevKey!);   // 세븐끼리 연결 자리에 있던 세븐 키도 지움
            using (var ins = conn.CreateCommand())
            {
                ins.Transaction = tx;
                ins.CommandText = "INSERT INTO close_link (pan_key, sev_key, store_code, kind, created_at) VALUES ($p, $s, $c, $k, $t)";
                ins.Parameters.AddWithValue("$p", pan.PanKey!);
                ins.Parameters.AddWithValue("$s", sev.SevKey!);
                ins.Parameters.AddWithValue("$c", pan.StoreCode);
                ins.Parameters.AddWithValue("$k", pan.Kind.ToString());
                ins.Parameters.AddWithValue("$t", DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
                ins.ExecuteNonQuery();
            }
            tx.Commit();
        }
        SetConfirmed(date, linked, true);
        SaveMemo(date, linked, memo);
        linked.Memo = memo;
        linked.Confirmed = true;
        return linked;
    }

    /// <summary>
    /// 서로 지우기 연결 (2026-12-17) : 같은 점포의 차이가 서로 지워지는 입고 건 ↔ 반품 건. 연결을 저장하고 두 건 모두 확인 완료·메모.
    /// 두 건 중 하나라도 다른 건과 연결돼 있었으면 그 연결은 지운다. '연결함'이 된 두 줄을 돌려준다.
    /// </summary>
    public (ReconcileRow A, ReconcileRow B) LinkOffset(DateOnly date, ReconcileRow a, ReconcileRow b, string memo)
    {
        var (la, lb) = ReconcileLinks.Offset(a, b);
        string ka = ReconcileLinks.OffsetKey(a)!, kb = ReconcileLinks.OffsetKey(b)!;
        using (var conn = _db.OpenConnection())
        using (var tx = conn.BeginTransaction())
        {
            DeleteLinks(conn, tx, ka, kb);
            using (var ins = conn.CreateCommand())
            {
                ins.Transaction = tx;
                ins.CommandText = "INSERT INTO close_link (pan_key, sev_key, store_code, kind, created_at) VALUES ($p, $s, $c, $k, $t)";
                ins.Parameters.AddWithValue("$p", ka);
                ins.Parameters.AddWithValue("$s", kb);
                ins.Parameters.AddWithValue("$c", a.StoreCode);
                ins.Parameters.AddWithValue("$k", "서로지움");
                ins.Parameters.AddWithValue("$t", DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
                ins.ExecuteNonQuery();
            }
            tx.Commit();
        }
        foreach (var r in new[] { la, lb })
        {
            SetConfirmed(date, r, true);
            SaveMemo(date, r, memo);
            r.Memo = memo;
        }
        return (la, lb);
    }

    /// <summary>서로 지우기 연결을 푼다 : 연결을 지우고 두 건의 확인 완료를 푼다(메모는 남김). 되돌린 줄과 상대 건의 대표 키를 돌려준다.</summary>
    public (ReconcileRow Row, string? PartnerKey) UnlinkOffset(DateOnly date, ReconcileRow linked)
    {
        var row = ReconcileLinks.RevertOffset(linked);
        var key = ReconcileLinks.OffsetKey(row)!;
        string? partner = null;
        using (var conn = _db.OpenConnection())
        {
            using (var q = conn.CreateCommand())
            {
                q.CommandText = "SELECT pan_key, sev_key FROM close_link WHERE pan_key = $k OR sev_key = $k LIMIT 1";
                q.Parameters.AddWithValue("$k", key);
                using var r = q.ExecuteReader();
                if (r.Read()) partner = r.GetString(0) == key ? r.GetString(1) : r.GetString(0);
            }
            using var tx = conn.BeginTransaction();
            DeleteLinks(conn, tx, key, partner ?? key);
            tx.Commit();
        }
        SetConfirmed(date, row, false);
        if (partner is not null && ReconcileLinks.RowFromKey(partner) is { } other) SetConfirmed(date, other, false);
        row.Memo = linked.Memo;
        return (row, partner);
    }

    /// <summary>두 키 중 하나라도 들어 있는 연결을 지운다(판매박사·세븐 어느 자리든).</summary>
    private static void DeleteLinks(SqliteConnection conn, SqliteTransaction tx, string k1, string k2)
    {
        using var del = conn.CreateCommand();
        del.Transaction = tx;
        del.CommandText = "DELETE FROM close_link WHERE pan_key IN ($a, $b) OR sev_key IN ($a, $b)";
        del.Parameters.AddWithValue("$a", k1);
        del.Parameters.AddWithValue("$b", k2);
        del.ExecuteNonQuery();
    }

    /// <summary>직접 연결을 푼다 : 연결을 지우고 두 건의 확인 완료를 푼다(메모는 남김). 다시 나뉜 두 건을 돌려준다.</summary>
    public (ReconcileRow Pan, ReconcileRow Sev) Unlink(DateOnly date, ReconcileRow linked)
    {
        var (pan, sev) = ReconcileLinks.Split(linked);
        using (var conn = _db.OpenConnection())
        using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = "DELETE FROM close_link WHERE pan_key = $p OR sev_key = $s";
            cmd.Parameters.AddWithValue("$p", pan.PanKey!);
            cmd.Parameters.AddWithValue("$s", sev.SevKey!);
            cmd.ExecuteNonQuery();
        }
        SetConfirmed(date, pan, false);
        SetConfirmed(date, sev, false);
        pan.Memo = sev.Memo = linked.Memo;
        return (pan, sev);
    }

    // ---- 일정산 조회 (요구사항 5.7, 2026-12-11 : 결과 엑셀 대신 SQLite에서 읽음) ----

    /// <summary>날짜 하나의 저장된 결과 : 그 날짜 건, 정산에 쓴 판매박사 DB 시각, 정산한 시각.</summary>
    public sealed record StoredDay(DateOnly Date, ReconcileResult Result, DateTime? PanmaeDbTime, DateTime RanAt)
    {
        /// <summary>판매박사 서버에 접속하지 못해 비상으로 이 PC DB로 정산했는지 (2026-12-15).</summary>
        public bool PanmaeEmergency { get; init; }
    }

    /// <summary>
    /// 기간 안의 날짜별 결과(건이 있는 날과 기준 출고일만, 날짜 순). 홈 달력과 같은 규칙 :
    /// 누적 방식은 그달 가장 최근 결과(가장 늦은 기준 출고일)를 출고일(없으면 입고일)별로 나누고,
    /// 그 결과에 없는 날은 예전 하루치 방식 결과를 쓴다. 확인메모·확인 완료는 채우지 않는다(ApplyMemos).
    /// </summary>
    public List<StoredDay> LoadDays(DateOnly from, DateOnly to)
    {
        var list = new List<StoredDay>();
        for (var m = new DateOnly(from.Year, from.Month, 1); m <= to; m = m.AddMonths(1))
            list.AddRange(LoadMonth(m.Year, m.Month).Values.Where(d => d.Date >= from && d.Date <= to));
        return list.OrderBy(d => d.Date).ToList();
    }

    /// <summary>결과가 있는 가장 최근 날짜(upTo까지). 없으면 null.</summary>
    public DateOnly? LatestDay(DateOnly upTo)
    {
        using (var conn = _db.OpenConnection())
        using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = "SELECT MIN(close_date) FROM close_run";
            if (cmd.ExecuteScalar() is not string s || !DateOnly.TryParse(s, out var oldest)) return null;
            for (var m = new DateOnly(upTo.Year, upTo.Month, 1); m >= new DateOnly(oldest.Year, oldest.Month, 1); m = m.AddMonths(-1))
            {
                var days = LoadMonth(m.Year, m.Month).Keys.Where(d => d <= upTo).ToList();
                if (days.Count > 0) return days.Max();
            }
        }
        return null;
    }

    private sealed record RunInfo(long Id, DateOnly CloseDate, DateTime RanAt, DateTime? DbTime, ClosePeriod? Period, bool Emergency = false);

    /// <summary>그달의 날짜별 결과(건이 있는 날 + 가장 최근 결과의 기준 출고일).</summary>
    private Dictionary<DateOnly, StoredDay> LoadMonth(int year, int month)
    {
        var first = new DateOnly(year, month, 1);
        var last = first.AddMonths(1).AddDays(-1);
        var map = new Dictionary<DateOnly, StoredDay>();
        using var conn = _db.OpenConnection();

        var runs = new List<RunInfo>();
        using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = """
                SELECT id, close_date, ran_at, panmae_db_time, settle_date, panmae_emergency
                  FROM close_run WHERE close_date BETWEEN $s AND $e ORDER BY id
                """;
            cmd.Parameters.AddWithValue("$s", first.ToString("yyyy-MM-dd"));
            cmd.Parameters.AddWithValue("$e", last.ToString("yyyy-MM-dd"));
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                var close = DateOnly.Parse(r.GetString(1));
                ClosePeriod? period = null;
                if (!r.IsDBNull(4) && DateOnly.TryParse(r.GetString(4), out var settle) && close < settle)
                    period = new ClosePeriod(settle, close);
                runs.Add(new RunInfo(r.GetInt64(0), close, ParseTime(r.GetString(2)) ?? DateTime.MinValue,
                    r.IsDBNull(3) ? null : ParseTime(r.GetString(3)), period, !r.IsDBNull(5) && r.GetInt64(5) == 1));
            }
        }
        if (runs.Count == 0) return map;

        // 예전 하루치 방식 : 그 날짜 실행 결과 그대로(뒤 실행이 앞을 덮음)
        foreach (var run in runs.Where(x => x.Period is null))
            map[run.CloseDate] = Day(run.CloseDate, run, ReadRows(conn, run.Id));

        // 누적 방식 : 그달 가장 최근 결과를 날짜별로 나눔(GetMonthStatuses와 같은 규칙)
        var latest = runs.Where(x => x.Period is not null).OrderBy(x => x.CloseDate).ThenBy(x => x.Id).LastOrDefault();
        if (latest is null) return map;
        // 직접 연결 (2026-12-16) : 정산 뒤에 연결한 건도 조회에서 한 건으로 보이게
        var latestRows = ReconcileLinks.Apply(ReconcileLinks.Unapply(ReadRows(conn, latest.Id)), GetLinks(conn));
        var whole = new ReconcileResult { CloseDate = latest.CloseDate, Period = latest.Period, Rows = latestRows, Summary = new() };
        foreach (var day in whole.SplitByDay())
            if (day.CloseDate >= first && day.CloseDate <= last)
                map[day.CloseDate] = new StoredDay(day.CloseDate, day, latest.DbTime, latest.RanAt) { PanmaeEmergency = latest.Emergency };
        if (!map.ContainsKey(latest.CloseDate))   // 건이 없어도 기준 출고일은 '정산한 날'로 보여 줌
            map[latest.CloseDate] = Day(latest.CloseDate, latest, []);
        return map;
    }

    private static StoredDay Day(DateOnly date, RunInfo run, List<ReconcileRow> rows)
    {
        var result = new ReconcileResult { CloseDate = date, Period = run.Period, Rows = rows, Summary = new() };
        var split = result.SplitByDay().FirstOrDefault(x => x.CloseDate == date);
        return new StoredDay(date, split ?? result, run.DbTime, run.RanAt) { PanmaeEmergency = run.Emergency };
    }

    private static List<ReconcileRow> ReadRows(SqliteConnection conn, long runId)
    {
        var rows = new List<ReconcileRow>();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT rank, store_code, COALESCE(store_name, ''), kind, pan_date, sev_date,
                   pan_amount, sev_amount, COALESCE(diff, 0), quantity, adjust_date, COALESCE(note, '')
              FROM close_result WHERE run_id = $r ORDER BY id
            """;
        cmd.Parameters.AddWithValue("$r", runId);
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            if (!Enum.IsDefined(typeof(ReconcileStatus), r.GetInt32(0))) continue;
            if (!Enum.TryParse<TradeKind>(r.GetString(3), out var kind)) continue;
            rows.Add(new ReconcileRow
            {
                Status = (ReconcileStatus)r.GetInt32(0),
                StoreCode = r.GetString(1),
                StoreName = r.GetString(2),
                Kind = kind,
                PanDate = Date(r, 4),
                SevDate = Date(r, 5),
                PanAmount = r.IsDBNull(6) ? null : r.GetInt64(6),
                SevAmount = r.IsDBNull(7) ? null : r.GetInt64(7),
                Diff = r.GetInt64(8),
                Quantity = r.IsDBNull(9) ? null : r.GetInt64(9),
                AdjustDate = Date(r, 10),
                Note = r.GetString(11),
            });
        }
        return rows;
    }

    private static DateOnly? Date(SqliteDataReader r, int i) =>
        !r.IsDBNull(i) && DateOnly.TryParse(r.GetString(i), out var d) ? d : null;

    private static DateTime? ParseTime(string s) => DateTime.TryParse(s, out var t) ? t : null;

    /// <summary>정산 결과를 저장한다(같은 날짜의 기존 결과는 교체, 메모는 유지). run_id 반환.</summary>
    public long SaveResult(ReconcileResult result, DateTime? panmaeDbTime, bool panmaeEmergency = false)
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
                     settle_date, pan_from, pan_to, sev_from, sev_to, panmae_emergency)
                VALUES ($d, $ran, $dbt, $total, $ok, $chk, $zero, $psum, $ssum,
                        $settle, $pf, $pt, $sf, $st, $emg);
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
            ins.Parameters.AddWithValue("$emg", panmaeEmergency ? 1 : 0);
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
