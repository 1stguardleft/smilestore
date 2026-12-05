namespace SmileStore.Core.Reconcile;

/// <summary>구분: 입고 / 반품.</summary>
public enum TradeKind
{
    입고,
    반품,
}

/// <summary>
/// 대사 입력 - 판매박사 전표 1행(헤더 단위).
/// DB 조회 결과든 엑셀이든 같은 형태로 추상화한다(plan 3.4).
/// </summary>
/// <param name="StoreName">상호명/고객(끝에 점포코드가 붙어 있을 수 있음).</param>
/// <param name="Amount">거래금액(반품 전표는 음수).</param>
/// <param name="Date">거래날짜.</param>
/// <param name="Vendor">업체구분(세븐일레븐 등). null이면 필터하지 않음.</param>
public sealed record PanRow(string StoreName, decimal Amount, DateOnly Date, string? Vendor);

/// <summary>
/// 대사 입력 - 세븐일레븐 입고/반품 1행.
/// </summary>
/// <param name="StoreCode">점포코드(앞자리 0 포함 가능).</param>
/// <param name="StoreName">점포명.</param>
/// <param name="Date">입고일자.</param>
/// <param name="PurchaseKind">매입구분(입고/반품 등 원문).</param>
/// <param name="Quantity">수량(반품은 음수).</param>
/// <param name="Amount">금액(과세+부가세+면세+영세 합계, 반품은 음수).</param>
/// <param name="AdjustDate">조정일자(점주 수정일), 없으면 null.</param>
public sealed record SevRow(
    string StoreCode,
    string StoreName,
    DateOnly Date,
    string PurchaseKind,
    decimal Quantity,
    decimal Amount,
    DateOnly? AdjustDate);
