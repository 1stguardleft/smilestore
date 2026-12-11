using System.Text;

namespace SmileStore.Core.Portal;

/// <summary>
/// 10-1단계 확인용 : 포탈 [입고 및 조정] 목록으로 바코드 짝짓기가 되는지 점검한다 (plan 10-1, analysis 4.7).
/// 조건 : 모든 행에 바코드가 있고, 바코드마다 1행일 것.
/// </summary>
public sealed record WarhListCheckResult(
    WarhQuery Query,
    int RowCount,
    IReadOnlyList<WarhItem> NoBarcode,
    IReadOnlyList<WarhItem> OddBarcode,                       // 13자리 숫자가 아님(참고)
    IReadOnlyList<IGrouping<string, WarhItem>> DupBarcode,
    IReadOnlyList<IGrouping<string, WarhItem>> DupItemCode,
    IReadOnlyList<WarhItem> NonZeroQty)
{
    /// <summary>바코드로 짝짓기에 문제없는지 (바코드 빈 행·중복 바코드가 없음).</summary>
    public bool BarcodeOk => NoBarcode.Count == 0 && DupBarcode.Count == 0;
}

public static class WarhListCheck
{
    public static WarhListCheckResult Check(WarhList list)
    {
        var items = list.Items;
        return new WarhListCheckResult(
            list.Query,
            items.Count,
            items.Where(i => i.Barcode is null).ToList(),
            items.Where(i => i.Barcode is { } b && !(b.Length == 13 && b.All(char.IsAsciiDigit))).ToList(),
            items.Where(i => i.Barcode is not null).GroupBy(i => i.Barcode!).Where(g => g.Count() > 1).ToList(),
            items.Where(i => i.ItemCode is not null).GroupBy(i => i.ItemCode!).Where(g => g.Count() > 1).ToList(),
            items.Where(i => i.HasAnyEntry).ToList());
    }

    /// <summary>사람이 읽는 보고서(로그·파일용). 상품 전체 목록을 붙인다.</summary>
    public static string Report(WarhListCheckResult r, WarhList list)
    {
        var q = r.Query;
        var sb = new StringBuilder();
        sb.AppendLine($"[{q.StoreCode} {q.StoreName}] 입고일 {q.WarhDate:yyyy-MM-dd} (조회기간 {q.PeriodFrom:yyyy-MM-dd}~{q.PeriodTo:yyyy-MM-dd})");
        sb.AppendLine($"  상품 {r.RowCount}행, 입고·조정·반품 있는 행 {r.NonZeroQty.Count}, 바코드 짝짓기 {(r.BarcodeOk ? "가능" : "문제 있음")}");
        if (r.NoBarcode.Count > 0)
            sb.AppendLine($"  바코드 빈 행 {r.NoBarcode.Count} : " + string.Join(", ", r.NoBarcode.Select(Name)));
        if (r.OddBarcode.Count > 0)
            sb.AppendLine($"  13자리 숫자가 아닌 바코드 {r.OddBarcode.Count} : " + string.Join(", ", r.OddBarcode.Select(i => $"{Name(i)}={i.Barcode}")));
        foreach (var g in r.DupBarcode)
            sb.AppendLine($"  같은 바코드 {g.Key} {g.Count()}행 : " + string.Join(", ", g.Select(Name)));
        foreach (var g in r.DupItemCode)
            sb.AppendLine($"  같은 상품코드 {g.Key} {g.Count()}행 : " + string.Join(", ", g.Select(Name)));
        sb.AppendLine("  행 | 바코드 | 상품코드 | 상품명 | 입고수량 | 원가단가 | 매가단가");
        foreach (var i in list.Items)
            sb.AppendLine($"  {i.RowIndex + 1} | {i.Barcode} | {i.ItemCode} | {i.ItemName} | 입고 {i.WarhQty} 조정 {i.DjsQty} 반품 {i.RtQty} 상태 {i.Status} 최종 {i.FinalQty} | {i.CostPrice} | {i.SalePrice}");
        return sb.ToString();
    }

    private static string Name(WarhItem i) => $"{i.ItemName}({i.ItemCode})";
}
