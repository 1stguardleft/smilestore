using System.Globalization;
using SmileStore.Core.Portal;

namespace SmileStore.Core.Storage;

/// <summary>
/// 세븐 포탈 입고 입력 기록 (requirement 5.8 "기록"). 넣을 때마다 시각·점포·입고일·상품·바꾸기 전/후 수량·결과를 남긴다.
/// 결과 화면 참고 칸의 "포탈에 입고 입력함 (M/D HH:mm)"도 여기서 읽는다.
/// </summary>
public sealed class PortalInputRepository
{
    public const string Success = "성공";
    public const string Failure = "실패";

    private readonly SmileDatabase _db;

    public PortalInputRepository(SmileDatabase db) => _db = db;

    /// <summary>한 건(점포 × 입고일)에서 넣은(또는 넣으려 한) 상품들을 한꺼번에 기록한다.</summary>
    public void Record(DateTime at, WarhQuery q, IReadOnlyList<WarhChange> changes, bool success, string? message, bool devMode)
    {
        if (changes.Count == 0) return;
        using var conn = _db.OpenConnection();
        using var tx = conn.BeginTransaction();
        foreach (var c in changes)
        {
            using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = """
                INSERT INTO portal_warh_input
                    (input_at, store_code, store_name, warh_date, barcode, item_code, item_name, old_qty, new_qty, result, message, dev_mode)
                VALUES ($at, $s, $sn, $d, $b, $ic, $in, $o, $n, $r, $m, $dev)
                """;
            cmd.Parameters.AddWithValue("$at", at.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture));
            cmd.Parameters.AddWithValue("$s", SevenWarhApi.NormalizeStore(q.StoreCode));
            cmd.Parameters.AddWithValue("$sn", q.StoreName);
            cmd.Parameters.AddWithValue("$d", q.WarhDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
            cmd.Parameters.AddWithValue("$b", c.Barcode);
            cmd.Parameters.AddWithValue("$ic", (object?)c.ItemCode ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$in", (object?)c.ItemName ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$o", c.OldQty);
            cmd.Parameters.AddWithValue("$n", c.NewQty);
            cmd.Parameters.AddWithValue("$r", success ? Success : Failure);
            cmd.Parameters.AddWithValue("$m", (object?)message ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$dev", devMode ? 1 : 0);
            cmd.ExecuteNonQuery();
        }
        tx.Commit();
    }

    /// <summary>넣은 뒤 다시 받은 포탈 입고 금액을 그 입력(같은 시각·점포·입고일) 줄들에 적는다.</summary>
    public void SetPortalAmount(DateTime at, WarhQuery q, decimal amount)
    {
        using var conn = _db.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "UPDATE portal_warh_input SET portal_amount = $a WHERE input_at = $at AND store_code = $s AND warh_date = $d";
        cmd.Parameters.AddWithValue("$a", (long)Math.Round(amount, MidpointRounding.AwayFromZero));
        cmd.Parameters.AddWithValue("$at", at.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture));
        cmd.Parameters.AddWithValue("$s", SevenWarhApi.NormalizeStore(q.StoreCode));
        cmd.Parameters.AddWithValue("$d", q.WarhDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        cmd.ExecuteNonQuery();
    }

    /// <summary>성공한 입력 한 건 : 마지막 시각과 그때 다시 받은 포탈 입고 금액(못 받았으면 null).</summary>
    public readonly record struct InputMark(DateTime At, long? PortalAmount);

    /// <summary>
    /// 입고일 기간 안에서 성공한 입력의 마지막 것 : (앞자리 0 뺀 점포코드, 입고일) → 시각·포탈 금액.
    /// 결과 화면 상태·참고 칸, 상세 창 표시용.
    /// </summary>
    public Dictionary<(string Store, DateOnly Date), InputMark> LastSuccess(DateOnly from, DateOnly to)
    {
        using var conn = _db.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT store_code, warh_date, input_at, MAX(portal_amount) FROM portal_warh_input
             WHERE result = $r AND warh_date BETWEEN $f AND $t
               AND input_at = (SELECT MAX(i2.input_at) FROM portal_warh_input i2
                                WHERE i2.result = $r AND i2.store_code = portal_warh_input.store_code AND i2.warh_date = portal_warh_input.warh_date)
             GROUP BY store_code, warh_date, input_at
            """;
        cmd.Parameters.AddWithValue("$r", Success);
        cmd.Parameters.AddWithValue("$f", from.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        cmd.Parameters.AddWithValue("$t", to.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        var map = new Dictionary<(string, DateOnly), InputMark>();
        using var r = cmd.ExecuteReader();
        while (r.Read())
            map[(r.GetString(0), DateOnly.ParseExact(r.GetString(1), "yyyy-MM-dd", CultureInfo.InvariantCulture))] =
                new InputMark(DateTime.ParseExact(r.GetString(2), "yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture),
                              r.IsDBNull(3) ? null : r.GetInt64(3));
        return map;
    }

    /// <summary>결과 참고 칸 글 : "포탈에 입고 입력함 (12/13 14:05 · 포탈 64,850원)".</summary>
    public static string NoteText(DateTime at, long? portalAmount = null) =>
        $"포탈에 입고 입력함 ({at:M/d HH:mm}" + (portalAmount is { } a ? $" · 포탈 {a:N0}원" : "") + ")";
}
