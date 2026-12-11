using SmileStore.Core.Portal;
using SmileStore.Core.Storage;

namespace SmileStore.Core.Course;

/// <summary>발주서 품목 → 포탈 상품코드 짝 (재고 채우기용). ItemCode가 null이면 Reason에 이유.</summary>
public sealed record OrderItemPortalLink(string ItemName, string? Barcode, string? ItemCode, string? PortalName, string? Reason);

/// <summary>재고 채우기 결과. Changes를 저장하면 된다.</summary>
public sealed record OrderStockFillResult(
    IReadOnlyList<(long StoreId, string Item, OrderEntryCell Cell)> Changes,
    int Filled,
    int Kept,
    int Zero,
    IReadOnlyList<(long StoreId, string Item, decimal Value)> Odd);

/// <summary>
/// 발주서 재고를 파트너포탈 직납 재고 현황(기말재고)으로 채우는 규칙 (requirement 8.6, 2026-12-11).
/// 발주서 품목 → 판매박사 상품(PanItemId) → 상품 바코드 표 → 받아 둔 포탈 상품(바코드 → 상품코드) → 재고 행(상품코드).
/// </summary>
public static class OrderStockFill
{
    /// <summary>쓰는 발주서 품목마다 포탈 상품코드를 찾는다. 두 품목이 같은 포탈 상품이면 둘 다 채우지 않는다(재고가 겹쳐 보이므로).</summary>
    public static IReadOnlyList<OrderItemPortalLink> Link(IEnumerable<OrderItem> items,
        IReadOnlyDictionary<long, string> barcodes, IReadOnlyDictionary<string, PortalItem> portalItems)
    {
        var links = items.Where(i => i.InUse).Select(i =>
        {
            if (i.PanItemId is not { } id) return new OrderItemPortalLink(i.Name, null, null, null, "판매박사 품목과 연결 안 됨");
            if (!barcodes.TryGetValue(id, out var b)) return new OrderItemPortalLink(i.Name, null, null, null, "상품 바코드를 넣지 않음");
            if (!portalItems.TryGetValue(b, out var p) || string.IsNullOrWhiteSpace(p.ItemCode))
                return new OrderItemPortalLink(i.Name, b, null, null, "포탈 상품 목록에 그 바코드가 없음");
            return new OrderItemPortalLink(i.Name, b, p.ItemCode, p.ItemName, null);
        }).ToList();

        var dup = links.Where(l => l.ItemCode is not null).GroupBy(l => l.ItemCode!).Where(g => g.Count() > 1)
                       .SelectMany(g => g).ToHashSet();
        return links.Select(l => dup.Contains(l)
            ? l with { ItemCode = null, Reason = $"다른 품목과 같은 포탈 상품({l.PortalName})" }
            : l).ToList();
    }

    /// <summary>
    /// 매장마다 재고를 채운다.
    /// - 재고 행이 있으면 기말재고, 없으면 0 (그달 기록이 없는 상품)
    /// - 기말재고가 음수이거나 정수가 아니거나 9999보다 크면 비워 두고 Odd로 알린다(사람이 확인)
    /// - 사람이 직접 적은 재고는 덮어쓰지 않는다. 자동으로 넣은 재고는 새 값으로 바꾼다
    /// stocks에 없는 매장(조회 못 한 매장)은 건드리지 않는다.
    /// </summary>
    public static OrderStockFillResult Fill(OrderEntrySheet entry, IEnumerable<long> storeIds,
        IReadOnlyList<OrderItemPortalLink> links, IReadOnlyDictionary<long, StockList> stocks)
    {
        var changes = new List<(long, string, OrderEntryCell)>();
        var odd = new List<(long, string, decimal)>();
        int filled = 0, kept = 0, zero = 0;
        foreach (var id in storeIds)
        {
            if (!stocks.TryGetValue(id, out var list)) continue;
            var byCode = list.Items.Where(i => i.ItemCode is not null).GroupBy(i => i.ItemCode!)
                             .ToDictionary(g => g.Key, g => g.Sum(i => i.End));
            foreach (var l in links.Where(l => l.ItemCode is not null))
            {
                var cur = entry.Get(id, l.ItemName);
                if (cur.Stock is not null && !cur.StockAuto) { kept++; continue; }   // 사람이 적은 재고는 그대로

                bool has = byCode.TryGetValue(l.ItemCode!, out var end);
                int? v = null;
                if (!has) { v = 0; zero++; }
                else if (end < 0 || end != decimal.Truncate(end) || end > 9999) odd.Add((id, l.ItemName, end));
                else v = (int)end;

                var next = cur with { Stock = v, StockAuto = v is not null };
                if (v is not null) filled++;
                if (next == cur) continue;
                changes.Add((id, l.ItemName, next));
            }
        }
        return new OrderStockFillResult(changes, filled, kept, zero, odd);
    }
}
