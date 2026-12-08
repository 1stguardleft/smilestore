namespace SmileStore.Core.Reconcile;

/// <summary>
/// 일정산 기간(요구사항 5.0·5.1, 2026-12-08 변경).
/// 정산일(실행하는 날 = 오늘)과 기준 출고일(사용자가 고른 정산 대상일)로 정해진다.
///   판매박사 출고일 : 기준 출고일이 속한 달 1일 ~ 기준 출고일
///   세븐 입고일     : 같은 달 1일 ~ 정산일과 그달 말일 중 빠른 날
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

    /// <summary>정산일(오늘)과 그달 말일 중 빠른 날(12/8에 11/30을 정산하면 11/30, 12/4를 정산하면 12/8).</summary>
    public DateOnly SevTo
    {
        get
        {
            var monthEnd = MonthStart.AddMonths(1).AddDays(-1);
            return SettleDate < monthEnd ? SettleDate : monthEnd;
        }
    }

    public bool InPan(DateOnly d) => d >= PanFrom && d <= PanTo;
    public bool InSev(DateOnly d) => d >= SevFrom && d <= SevTo;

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
