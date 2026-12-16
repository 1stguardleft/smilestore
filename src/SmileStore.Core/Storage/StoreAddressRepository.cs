using System.Globalization;
using SmileStore.Core.Firebird;

namespace SmileStore.Core.Storage;

/// <summary>
/// 판매박사 매장 주소 넣기 기록 (2026-12-16). 바꾼 매장마다 원래 주소·새 주소·고친 DB를 남긴다(되돌릴 때 씀).
/// </summary>
public sealed class StoreAddressRepository
{
    private readonly SmileDatabase _db;

    public StoreAddressRepository(SmileDatabase db) => _db = db;

    public void Record(DateTime at, string target, IReadOnlyList<PanAddressChange> changes, bool devMode)
    {
        using var conn = _db.OpenConnection();
        using var tx = conn.BeginTransaction();
        foreach (var c in changes)
        {
            using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = """
                INSERT INTO pan_addr_update (update_at, target, store_id, store_name, old_addr1, old_addr2, new_addr1, new_addr2, source, dev_mode)
                VALUES ($at, $tg, $id, $n, $o1, $o2, $n1, $n2, $src, $dev)
                """;
            cmd.Parameters.AddWithValue("$at", at.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture));
            cmd.Parameters.AddWithValue("$tg", target);
            cmd.Parameters.AddWithValue("$id", c.StoreId);
            cmd.Parameters.AddWithValue("$n", c.StoreName);
            cmd.Parameters.AddWithValue("$o1", c.OldAddr1);
            cmd.Parameters.AddWithValue("$o2", c.OldAddr2);
            cmd.Parameters.AddWithValue("$n1", c.NewAddr1);
            cmd.Parameters.AddWithValue("$n2", c.NewAddr2);
            cmd.Parameters.AddWithValue("$src", c.Source);
            cmd.Parameters.AddWithValue("$dev", devMode ? 1 : 0);
            cmd.ExecuteNonQuery();
        }
        tx.Commit();
    }

    /// <summary>기록 줄 수 (시험용).</summary>
    public int Count()
    {
        using var conn = _db.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT COUNT(*) FROM pan_addr_update";
        return Convert.ToInt32(cmd.ExecuteScalar(), CultureInfo.InvariantCulture);
    }
}
