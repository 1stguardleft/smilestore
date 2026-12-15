namespace SmileStore.Core.Course;

/// <summary>
/// 발주서 작성 화면에서 채우는 한 칸 (배송 날짜 × 코스 기사 × 매장 × 품목, requirement 8.6).
/// 수량이 비어 있으면 null.
/// </summary>
/// <param name="OutAuto">출고를 [출고 채우기]로 자동으로 채운 뒤 사람이 고치지 않았는지</param>
public sealed record OrderEntryCell(int? Stock, int? Out, bool OutAuto, int? Return)
{
    /// <summary>재고를 파트너포탈 재고 현황으로 자동으로 채운 뒤 사람이 고치지 않았는지 (2026-12-11).</summary>
    public bool StockAuto { get; init; }

    public static readonly OrderEntryCell Empty = new(null, null, false, null);
    public bool IsEmpty => Stock is null && Out is null && Return is null;
}

/// <summary>코스 1개 × 날짜의 작성 내용 : (매장, 품목 이름) → 칸, 매장 → 메모.</summary>
public sealed class OrderEntrySheet
{
    public Dictionary<(long StoreId, string Item), OrderEntryCell> Cells { get; } = new();
    public Dictionary<long, string> Memos { get; } = new();

    public OrderEntryCell Get(long storeId, string item) => Cells.GetValueOrDefault((storeId, item), OrderEntryCell.Empty);

    public void Set(long storeId, string item, OrderEntryCell cell)
    {
        if (cell.IsEmpty) Cells.Remove((storeId, item));
        else Cells[(storeId, item)] = cell;
    }

    public string Memo(long storeId) => Memos.GetValueOrDefault(storeId, "");

    /// <summary>재고를 하나라도 적은 매장인지.</summary>
    public bool HasStock(long storeId) => Cells.Any(kv => kv.Key.StoreId == storeId && kv.Value.Stock is not null);

    public bool HasOut(long storeId) => Cells.Any(kv => kv.Key.StoreId == storeId && kv.Value.Out is not null);

    public bool HasReturn(long storeId) => Cells.Any(kv => kv.Key.StoreId == storeId && kv.Value.Return is > 0);
}

/// <summary>발주서 작성 규칙 (requirement 8.6).</summary>
public static class OrderFill
{
    /// <summary>
    /// 출고 자동 채우기의 기준 전표 : 매장마다 배송 날짜(date)보다 앞이면서 같은 요일인 가장 최근 날의 판매 전표들.
    /// 같은 요일 전표가 없는 매장은 빠진다. 결과 : 매장 → 전표 번호들.
    /// </summary>
    public static Dictionary<long, List<long>> LastSameWeekdaySlips(IEnumerable<DeliverySlip> slips, IEnumerable<long> storeIds, DateOnly date)
        => RecentSameWeekdaySlips(slips, storeIds, date, 1).ToDictionary(kv => kv.Key, kv => kv.Value[0].Slips);

    /// <summary>
    /// 매장마다 배송 날짜(date)보다 앞이면서 같은 요일인 배송 날짜를 최근 것부터 count개까지, 그날의 판매 전표들과 함께.
    /// [0] = 지난주(가장 최근), [1] = 전전주. 같은 요일 배송이 없는 매장은 빠진다.
    /// </summary>
    public static Dictionary<long, List<(DateOnly Date, List<long> Slips)>> RecentSameWeekdaySlips(
        IEnumerable<DeliverySlip> slips, IEnumerable<long> storeIds, DateOnly date, int count)
    {
        var want = storeIds.ToHashSet();
        var result = new Dictionary<long, List<(DateOnly, List<long>)>>();
        foreach (var g in slips.Where(s => want.Contains(s.StoreId) && s.Date < date && s.Date.DayOfWeek == date.DayOfWeek)
                               .GroupBy(s => s.StoreId))
        {
            result[g.Key] = g.GroupBy(s => s.Date).OrderByDescending(d => d.Key).Take(count)
                             .Select(d => (d.Key, d.Select(s => s.SlipNo).ToList())).ToList();
        }
        return result;
    }

    /// <summary>
    /// 출고량 산정 (document/출고량산정기준.md, 2026-12-11 · 2026-12-15 최근 3주로) : 한 매장 × 품목.
    /// <list type="bullet">
    /// <item>지난주 판매량 = 지난주 재고 + 지난주 출고 − 오늘 재고 − 오늘 반품</item>
    /// <item>전전주 판매량 = 전전주 재고 + 전전주 출고 − 지난주 재고 − 지난주 반품</item>
    /// <item>3주 전 판매량 = 3주 전 재고 + 3주 전 출고 − 전전주 재고 − 전전주 반품</item>
    /// <item>예상 판매량 = 판매량 평균 (<see cref="Weights"/> : 같은 비율 또는 최근 주에 무게)</item>
    /// <item>출고 = 예상 판매량 + 안전재고 − 오늘 재고 (반올림, 0보다 작으면 0)</item>
    /// </list>
    /// 3주 전 배송이 없으면 2주로, 전전주 배송도 없으면 지난주 1주로 계산한다.
    /// 재고·반품 빈칸은 0으로 본다(2026-12-15 사용자 결정 : 수기 재고 입력에서 다 팔린 칸을 비워 두는 실수 방지).
    /// 판매량이 0보다 작게 나오면(중간 추가 납품 등) 0으로 본다. 결과가 0이면 비운다(null).
    /// 쓴 주 모두 배송이 없고 판매량도 0이면(매장이 다루지 않는 품목) 안전재고만큼 잡지 않고 비운다.
    /// </summary>
    public static OutEstimate EstimateOut(int? stockNow, int? returnNow, OutHistory h, int safetyStock, OutAverage mode = OutAverage.Equal)
    {
        if (h.Out1 is not { } out1) return new(null, OutBasis.None);
        int s0 = stockNow ?? 0, s1 = h.Stock1 ?? 0, s2 = h.Stock2 ?? 0;

        // 최근 주부터 : [지난주, 전전주, 3주 전]
        var sales = new List<decimal> { Math.Max(0, s1 + out1 - s0 - (returnNow ?? 0)) };
        if (h.Out2 is { } out2)
        {
            sales.Add(Math.Max(0, s2 + out2 - s1 - (h.Return1 ?? 0)));
            if (h.Out3 is { } out3) sales.Add(Math.Max(0, (h.Stock3 ?? 0) + out3 - s2 - (h.Return2 ?? 0)));
        }
        var w = Weights(mode, sales.Count);
        decimal avg = 0;
        for (int i = 0; i < sales.Count; i++) avg += sales[i] * w[i];
        var basis = sales.Count switch { 1 => OutBasis.OneWeek, 2 => OutBasis.TwoWeeks, _ => OutBasis.ThreeWeeks };

        bool delivered = out1 != 0 || (h.Out2 ?? 0) != 0 || (sales.Count > 2 && (h.Out3 ?? 0) != 0);
        if (avg == 0 && !delivered) return new(null, basis);
        int q = (int)Math.Max(0, Math.Round(avg + safetyStock - s0, MidpointRounding.AwayFromZero));
        return new(q > 0 ? q : null, basis);
    }

    /// <summary>
    /// 판매량 평균의 비율 (최근 주부터, 합 = 1). 같은 비율 : 1/n씩.
    /// 가중 비율 : 3주 50 : 30 : 20, 2주 70 : 30 (출고량산정기준.md의 30:70 제안), 1주 100.
    /// </summary>
    public static decimal[] Weights(OutAverage mode, int weeks) => (mode, weeks) switch
    {
        (_, <= 1) => [1m],
        (OutAverage.Weighted, 2) => [0.7m, 0.3m],
        (OutAverage.Weighted, _) => [0.5m, 0.3m, 0.2m],
        (_, 2) => [0.5m, 0.5m],
        _ => [1m / 3, 1m / 3, 1m / 3],
    };

    /// <summary>화면·안내용 비율 글 : "50 : 30 : 20"(지난주부터).</summary>
    public static string WeightsText(OutAverage mode, int weeks) =>
        string.Join(" : ", Weights(mode, weeks).Select(x => Math.Round(x * 100, MidpointRounding.AwayFromZero).ToString("0")));

    /// <summary>설정 값 → 평균 방식 ("weighted"만 가중, 그 밖은 같은 비율).</summary>
    public static OutAverage ParseAverage(string? value) => value == "weighted" ? OutAverage.Weighted : OutAverage.Equal;

    /// <summary>
    /// 종이 메모 칸에 찍을 글 : 반품이 있으면 "반품 : 바나나 2, 방울 1"을 앞에, 매장 메모를 뒤에.
    /// </summary>
    public static string PrintMemo(IEnumerable<(string Item, int Qty)> returns, string memo)
    {
        var r = returns.Where(x => x.Qty > 0).Select(x => $"{x.Item} {x.Qty}").ToList();
        var parts = new List<string>();
        if (r.Count > 0) parts.Add("반품 : " + string.Join(", ", r));
        if (!string.IsNullOrWhiteSpace(memo)) parts.Add(memo.Trim());
        return string.Join(" / ", parts);
    }

    /// <summary>입력칸 글자 → 수량. 비우면 null(성공), 숫자가 아니거나 0~9999 밖이면 false.</summary>
    public static bool TryParseQty(string? text, out int? qty)
    {
        qty = null;
        var t = (text ?? "").Trim();
        if (t.Length == 0) return true;
        if (int.TryParse(t, out var n) && n >= 0 && n <= 9999) { qty = n; return true; }
        return false;
    }
}

/// <summary>
/// 출고량 산정에 쓰는 지난 배송 기록 (한 매장 × 품목). 1 = 지난주, 2 = 전전주, 3 = 3주 전. 모르면 null.
/// Out = 그날 판매박사 배송 수량(배송이 없던 주는 null), Stock·Return = 그날 발주서에 적은 재고·반품.
/// </summary>
public sealed record OutHistory(int? Out1, int? Stock1, int? Return1, int? Out2, int? Stock2,
                                int? Return2 = null, int? Out3 = null, int? Stock3 = null);

/// <summary>판매량 평균 방식 (설정 '발주서', 2026-12-15).</summary>
public enum OutAverage
{
    /// <summary>같은 비율 (3주면 1/3씩).</summary>
    Equal,
    /// <summary>최근 주에 무게 (3주 50:30:20, 2주 70:30).</summary>
    Weighted,
}

/// <summary>출고량을 어떻게 구했는지.</summary>
public enum OutBasis
{
    /// <summary>지난 같은 요일 배송이 없어 못 구함.</summary>
    None,
    /// <summary>오늘 재고나 지난주 재고를 몰라 지난주 배송 수량을 그대로 씀.</summary>
    LastDelivery,
    /// <summary>지난주 판매량만으로 계산 (전전주 재고·배송을 모름).</summary>
    OneWeek,
    /// <summary>전전주·지난주 판매량 평균으로 계산 (3주 전 배송이 없음).</summary>
    TwoWeeks,
    /// <summary>3주 전·전전주·지난주 판매량 평균으로 계산.</summary>
    ThreeWeeks,
}

public sealed record OutEstimate(int? Qty, OutBasis Basis);
