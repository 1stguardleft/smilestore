using SmileStore.Core.Portal;

namespace SmileStore.Core.Storage;

/// <summary>판매박사 상품에 입력한 세븐 바코드.</summary>
public sealed record ProductBarcode(long PanItemId, string PanItemName, string Barcode, DateTime UpdatedAt);

/// <summary>받아 둔 포탈 상품(바코드 확인용).</summary>
public sealed record PortalItem(string Barcode, string? ItemCode, string? ItemName, int? CostPrice);

/// <summary>
/// 세븐 포탈 입고 입력(requirement 5.8)의 상품 바코드 표 저장소.
/// 판매박사 DB는 고치지 않고 프로그램 SQLite에만 저장한다.
/// </summary>
public sealed class ProductBarcodeRepository
{
    private readonly SmileDatabase _db;

    public ProductBarcodeRepository(SmileDatabase db) => _db = db;

    private static string Now => DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");

    /// <summary>바코드 형식 : 숫자 13자리. 앞뒤 공백·중간 공백·하이픈은 빼고 본다.</summary>
    public static string? Normalize(string? input)
    {
        if (input is null) return null;
        var s = new string(input.Where(c => !char.IsWhiteSpace(c) && c != '-').ToArray());
        return s.Length == 0 ? null : s;
    }

    public static bool IsValid(string? barcode) => barcode is { Length: 13 } b && b.All(char.IsAsciiDigit);

    /// <summary>판매박사 상품 번호 → 바코드.</summary>
    public IReadOnlyDictionary<long, ProductBarcode> GetAll()
    {
        using var conn = _db.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT pan_item_id, pan_item_name, barcode, updated_at FROM product_barcode";
        var map = new Dictionary<long, ProductBarcode>();
        using var r = cmd.ExecuteReader();
        while (r.Read())
            map[r.GetInt64(0)] = new ProductBarcode(r.GetInt64(0), r.GetString(1), r.GetString(2), DateTime.Parse(r.GetString(3)));
        return map;
    }

    /// <summary>바코드를 저장한다(13자리 숫자만). 형식이 틀리면 ArgumentException.</summary>
    public void Set(long panItemId, string panItemName, string barcode)
    {
        var b = Normalize(barcode);
        if (!IsValid(b)) throw new ArgumentException("바코드는 숫자 13자리여야 해요.", nameof(barcode));
        using var conn = _db.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT INTO product_barcode (pan_item_id, pan_item_name, barcode, updated_at) VALUES ($id, $name, $b, $now)
            ON CONFLICT(pan_item_id) DO UPDATE SET pan_item_name = $name, barcode = $b, updated_at = $now
            """;
        cmd.Parameters.AddWithValue("$id", panItemId);
        cmd.Parameters.AddWithValue("$name", panItemName);
        cmd.Parameters.AddWithValue("$b", b);
        cmd.Parameters.AddWithValue("$now", Now);
        cmd.ExecuteNonQuery();
    }

    public void Remove(long panItemId)
    {
        using var conn = _db.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "DELETE FROM product_barcode WHERE pan_item_id = $id";
        cmd.Parameters.AddWithValue("$id", panItemId);
        cmd.ExecuteNonQuery();
    }

    // ---- 받아 둔 포탈 상품 목록 ----

    /// <summary>포탈 상품 목록을 통째로 바꿔 저장한다(바코드 있는 행만).</summary>
    public void SavePortalItems(IEnumerable<WarhItem> items)
    {
        using var conn = _db.OpenConnection();
        using var tx = conn.BeginTransaction();
        using (var del = conn.CreateCommand())
        {
            del.Transaction = tx;
            del.CommandText = "DELETE FROM portal_item";
            del.ExecuteNonQuery();
        }
        var now = Now;
        foreach (var i in items.Where(i => i.Barcode is not null).GroupBy(i => i.Barcode!).Select(g => g.First()))
        {
            using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = "INSERT INTO portal_item (barcode, item_code, item_name, cost_price, fetched_at) VALUES ($b, $c, $n, $p, $t)";
            cmd.Parameters.AddWithValue("$b", i.Barcode);
            cmd.Parameters.AddWithValue("$c", (object?)i.ItemCode ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$n", (object?)i.ItemName ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$p", (object?)i.CostPrice ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$t", now);
            cmd.ExecuteNonQuery();
        }
        tx.Commit();
    }

    /// <summary>받아 둔 포탈 상품(바코드 → 상품)과 받은 시각. 받은 적 없으면 빈 목록·null.</summary>
    public (IReadOnlyDictionary<string, PortalItem> Items, DateTime? FetchedAt) GetPortalItems()
    {
        using var conn = _db.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT barcode, item_code, item_name, cost_price, fetched_at FROM portal_item";
        var map = new Dictionary<string, PortalItem>();
        DateTime? at = null;
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            map[r.GetString(0)] = new PortalItem(r.GetString(0),
                r.IsDBNull(1) ? null : r.GetString(1), r.IsDBNull(2) ? null : r.GetString(2),
                r.IsDBNull(3) ? null : r.GetInt32(3));
            at ??= DateTime.Parse(r.GetString(4));
        }
        return (map, at);
    }
}
