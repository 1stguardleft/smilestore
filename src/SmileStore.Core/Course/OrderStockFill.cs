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
    IReadOnlyList<(long StoreId, string Item, decimal Value)> Odd,
    IReadOnlyList<(long StoreId, string Item, decimal Basic)> BasicZeroed);

/// <summary>
/// 발주서 재고를 파트너포탈 직납 재고 현황(기말재고)으로 채우는 규칙 (requirement 8.6, 2026-12-11).
/// 발주서 품목 → 판매박사 상품(PanItemId) → 판매박사 품목코드(바코드) → 받아 둔 포탈 상품(바코드 → 상품코드) → 재고 행(상품코드).
/// </summary>
public static class OrderStockFill
{
    /// <summary>
    /// 쓰는 발주서 품목마다 포탈 상품코드를 찾는다. 두 품목이 같은 포탈 상품이면(예 : 감귤·한라봉 = 야채/과일_6)
    /// 최근에 팔린(recentlySold) 품목이 하나뿐이면 그 품목에 재고를 주고, 아니면 둘 다 채우지 않는다(재고가 겹쳐 보이므로).
    /// </summary>
    public static IReadOnlyList<OrderItemPortalLink> Link(IEnumerable<OrderItem> items,
        IReadOnlyDictionary<long, string> barcodes, IReadOnlyDictionary<string, PortalItem> portalItems,
        Func<long, bool>? recentlySold = null)
    {
        var inUse = items.Where(i => i.InUse).ToList();
        var links = inUse.Select(i =>
        {
            if (i.PanItemId is not { } id) return new OrderItemPortalLink(i.Name, null, null, null, "판매박사 품목과 연결 안 됨");
            if (!barcodes.TryGetValue(id, out var b)) return new OrderItemPortalLink(i.Name, null, null, null, "판매박사 품목코드(바코드)가 비어 있음");
            if (!portalItems.TryGetValue(b, out var p) || string.IsNullOrWhiteSpace(p.ItemCode))
                return new OrderItemPortalLink(i.Name, b, null, null, "포탈 상품 목록에 그 바코드가 없음");
            return new OrderItemPortalLink(i.Name, b, p.ItemCode, p.ItemName, null);
        }).ToList();

        var pan = inUse.ToDictionary(i => i.Name, i => i.PanItemId);
        bool Recent(OrderItemPortalLink l) => recentlySold is not null && pan.GetValueOrDefault(l.ItemName) is { } id && recentlySold(id);
        var lose = new HashSet<OrderItemPortalLink>();
        foreach (var g in links.Where(l => l.ItemCode is not null).GroupBy(l => l.ItemCode!).Where(g => g.Count() > 1))
        {
            var recent = g.Where(Recent).ToList();
            foreach (var l in g) if (recent.Count != 1 || l != recent[0]) lose.Add(l);
        }
        return links.Select(l => lose.Contains(l)
            ? l with { ItemCode = null, Reason = $"다른 품목과 같은 포탈 상품({l.PortalName})" }
            : l).ToList();
    }

    /// <summary>
    /// 매장마다 재고를 채운다.
    /// - 재고 행이 있으면 기말재고, 없으면 0 (그달 기록이 없는 상품)
    /// - 기초재고가 음수면(지난달 오류가 넘어온 것) 기초를 0으로 보고 기말재고를 다시 계산한다(End − Basic).
    ///   실제 매장 재고는 음수일 수 없으므로. 그런 품목은 BasicZeroed로 알린다(2026-12-13 사용자 요청)
    /// - 다시 계산한 기말재고가 음수면 0으로 채우고 Odd로 알린다(발주서에서 노랗게, 출고는 0 재고로 계산. 2026-12-13 사용자 요청)
    /// - 정수가 아니거나 9999보다 크면 비워 두고 Odd로 알린다(사람이 확인)
    /// - 사람이 직접 적은 재고는 덮어쓰지 않는다. 자동으로 넣은 재고는 새 값으로 바꾼다
    /// stocks에 없는 매장(조회 못 한 매장)은 건드리지 않는다.
    /// </summary>
    public static OrderStockFillResult Fill(OrderEntrySheet entry, IEnumerable<long> storeIds,
        IReadOnlyList<OrderItemPortalLink> links, IReadOnlyDictionary<long, StockList> stocks)
    {
        var changes = new List<(long, string, OrderEntryCell)>();
        var odd = new List<(long, string, decimal)>();
        var basicZeroed = new List<(long, string, decimal)>();
        int filled = 0, kept = 0, zero = 0;
        foreach (var id in storeIds)
        {
            if (!stocks.TryGetValue(id, out var list)) continue;
            var byCode = list.Items.Where(i => i.ItemCode is not null).GroupBy(i => i.ItemCode!)
                             .ToDictionary(g => g.Key, g => g.Sum(EndWithBasicZero));
            var negBasic = list.Items.Where(i => i.ItemCode is not null && i.Basic < 0).GroupBy(i => i.ItemCode!)
                               .ToDictionary(g => g.Key, g => g.Sum(i => i.Basic));
            foreach (var l in links.Where(l => l.ItemCode is not null))
            {
                if (negBasic.TryGetValue(l.ItemCode!, out var nb)) basicZeroed.Add((id, l.ItemName, nb));
                var cur = entry.Get(id, l.ItemName);
                if (cur.Stock is not null && !cur.StockAuto) { kept++; continue; }   // 사람이 적은 재고는 그대로

                bool has = byCode.TryGetValue(l.ItemCode!, out var end);
                int? v = null;
                if (!has) { v = 0; zero++; }
                else if (end < 0) { v = 0; odd.Add((id, l.ItemName, end)); }   // 음수는 0으로 채우고 알림(발주서에서 노랗게, 2026-12-13 사용자 요청)
                else if (end != decimal.Truncate(end) || end > 9999) odd.Add((id, l.ItemName, end));   // 이상한 값은 비움
                else v = (int)end;

                var next = cur with { Stock = v, StockAuto = v is not null };
                if (v is not null) filled++;
                if (next == cur) continue;
                changes.Add((id, l.ItemName, next));
            }
        }
        return new OrderStockFillResult(changes, filled, kept, zero, odd, basicZeroed);
    }

    /// <summary>기초재고가 음수면 0으로 본 기말재고 (기초 − 8, 매입 3, 판매 2 → 포탈 −7 → 1).</summary>
    public static decimal EndWithBasicZero(StockItem i) => i.Basic < 0 ? i.End - i.Basic : i.End;
}
