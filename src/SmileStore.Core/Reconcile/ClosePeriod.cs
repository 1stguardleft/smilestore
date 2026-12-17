namespace SmileStore.Core.Reconcile;

/// <summary>
/// 일정산 기간(요구사항 5.0·5.1, 2026-12-08 변경).
/// 정산일(실행하는 날 = 오늘)과 기준 출고일(사용자가 고른 정산 대상일)로 정해진다.
///   판매박사 출고일 : 기준 출고일이 속한 달 1일 ~ 기준 출고일
///   세븐 입고일     : 같은 달 1일 ~ 기준 출고일 (2026-12-16 변경, 전에는 정산일(오늘)과 그달 말일 중 빠른 날)
/// 결과는 기준 출고일 단위로 관리한다.
/// </summary>
public sealed record ClosePeriod
{
    public ClosePeriod(DateOnly settleDate, DateOnly baseShipDate)
    {
        if (baseShipDate >= settleDate)
            throw new ArgumentException("정산 대상일(기준 출고일)은 오늘(정산일)보다 앞이어야 합니다.", nameof(baseShipDate));
        SettleDate = settleDate;
        BaseShipDate = baseShipDate;
    }

    /// <summary>정산일(일정산을 실행하는 날 = 오늘).</summary>
    public DateOnly SettleDate { get; }

    /// <summary>기준 출고일(사용자가 고른 정산 대상일, 결과 관리 단위).</summary>
    public DateOnly BaseShipDate { get; }

    /// <summary>기준 출고일이 속한 달 1일(판매박사·세븐 공통 시작일).</summary>
    public DateOnly MonthStart => new(BaseShipDate.Year, BaseShipDate.Month, 1);

    public DateOnly PanFrom => MonthStart;
    public DateOnly PanTo => BaseShipDate;

    public DateOnly SevFrom => MonthStart;

    /// <summary>
    /// 기준 출고일 (2026-12-16 사용자 요청). 전에는 늦은 입력까지 잡으려고 정산일(오늘)까지 읽었으나,
    /// 그러면 기준 출고일 뒤 날짜의 세븐 입고(예 : 14일 기준을 16일에 정산하면 16일 입고)가 판매박사 짝 없이 '확인 필요'로 나와 바꿈.
    /// </summary>
    public DateOnly SevTo => BaseShipDate;

    /// <summary>늦은 입력 짝짓기로 더 보는 날 수 (2026-12-16 사용자 결정 : 3일).</summary>
    public const int LateDays = 3;

    /// <summary>
    /// 포탈에서 받는 세븐 입고일 끝 : 기준 출고일 + 3일 (정산일(오늘)을 넘지 않음, 말일이면 다음 달 초까지).
    /// 기준 출고일 뒤 날짜의 세븐 건은 짝 없는 판매박사 건과 같은 금액일 때만 짝짓고 나머지는 버린다(늦은 입력 짝짓기).
    /// </summary>
    public DateOnly SevFetchTo
    {
        get
        {
            var to = BaseShipDate.AddDays(LateDays);
            return to > SettleDate ? (SettleDate > SevTo ? SettleDate : SevTo) : to;
        }
    }

    /// <summary>
    /// 지난달 마지막 3일 판매박사 출고 (달 바뀜 늦은 입력) : 이달 초 세븐 건 중 짝 없는 것과
    /// 같은 금액이면서 입고일이 출고일 뒤 3일 안일 때만 짝짓는다. 짝이 안 된 지난달 건은 버린다.
    /// </summary>
    public DateOnly PanEarlyFrom => MonthStart.AddDays(-LateDays);

    public bool InPan(DateOnly d) => d >= PanFrom && d <= PanTo;
    public bool InSev(DateOnly d) => d >= SevFrom && d <= SevTo;

    /// <summary>늦은 입력 짝짓기에만 쓰는 날(기준 출고일 뒤 ~ SevFetchTo).</summary>
    public bool InSevLate(DateOnly d) => d > SevTo && d <= SevFetchTo;

    /// <summary>달 바뀜 짝짓기에만 쓰는 지난달 마지막 3일.</summary>
    public bool InPanEarly(DateOnly d) => d >= PanEarlyFrom && d < MonthStart;

    /// <summary>정산에 넘길 판매박사 전표 날짜(이달 1일 ~ 기준 출고일 + 지난달 마지막 3일).</summary>
    public bool InPanFetch(DateOnly d) => InPan(d) || InPanEarly(d);

    /// <summary>
    /// 정산 대상일 확인 : 대상일까지(대상일 포함)의 출고일 중 가장 늦은 날. 없으면 null.
    /// 대상일과 같으면 그대로 정산, 앞이면 그 날로 바꿀지 사용자에게 묻는다(대상일에 전표 없음).
    /// </summary>
    public static DateOnly? LastShipDateOnOrBefore(IEnumerable<DateOnly> shipDates, DateOnly target)
    {
        DateOnly? best = null;
        foreach (var d in shipDates)
            if (d <= target && (best is null || d > best)) best = d;
        return best;
    }

    /// <summary>화면·로그용 한 줄 설명.</summary>
    public string Describe() =>
        $"정산일 {SettleDate:M/d}, 기준 출고일 {BaseShipDate:M/d} · 판매박사 {PanFrom:M/d}~{PanTo:M/d} · 세븐 {SevFrom:M/d}~{SevTo:M/d}";
}
