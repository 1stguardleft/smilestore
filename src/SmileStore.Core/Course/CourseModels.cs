namespace SmileStore.Core.Course;

/// <summary>
/// 판매박사 거래처(GOGAEK) 1곳. 코스·발주서 대상은 구분이 세븐일레븐인 매장(requirement 8.2).
/// </summary>
/// <param name="Id">거래처 번호 GOGAEKCOUNT (코스 저장 키)</param>
/// <param name="FullName">판매박사 상호 (예 : "계산시장점 18335")</param>
/// <param name="Code">세븐 점포코드 (상호 끝 숫자, 앞자리 0 제거). 없으면 빈 값</param>
/// <param name="Name">점포코드를 뺀 이름 (발주서 기본 표시 이름)</param>
/// <param name="Driver">담당 배송기사 (GOGAEK.DAMDANGNAME). 없으면 빈 값</param>
/// <param name="Vendor">업체구분 (세븐일레븐 / 거래중지점포 / 이관점포 / 대기점포 / 개인편의점)</param>
/// <param name="Tel">전화 (TEL1)</param>
/// <param name="Mobile">휴대폰 (HANDPHON)</param>
public sealed record PanStore(long Id, string FullName, string Code, string Name, string Driver,
                              string Vendor, string Tel, string Mobile)
{
    /// <summary>코스 대상(업체구분 세븐일레븐)인지.</summary>
    public bool IsSeven => Vendor.Replace(" ", "") == "세븐일레븐";

    /// <summary>발주서 연락처 줄 (전화 / 휴대폰 중 있는 것).</summary>
    public string Contact => string.Join(" / ", new[] { Tel, Mobile }.Where(s => !string.IsNullOrWhiteSpace(s)).Distinct());
}

/// <summary>판매 전표 1장(배송 순서 제안용). 반품만 있는 전표는 넣지 않는다.</summary>
/// <param name="SlipNo">전표 번호 (입력 순서)</param>
public sealed record DeliverySlip(long SlipNo, long StoreId, DateOnly Date, string Driver);

/// <summary>판매박사 상품(JAEPUM)과 최근 판매 줄 수(품목 제안용).</summary>
public sealed record PanItem(long Id, string Name, int LineCount);

/// <summary>코스 제안·관리에 쓰는 판매박사 자료 묶음.</summary>
public sealed record CourseSource(
    IReadOnlyList<PanStore> Stores,
    IReadOnlyList<string> Drivers,
    IReadOnlyList<DeliverySlip> Slips,
    IReadOnlyList<PanItem> Items,
    DateOnly From,
    DateOnly To);

/// <summary>배송기사 × 요일 코스 1개 (requirement 8.3). 매장 순서 = 발주서 위 → 아래 = 배송 순서.</summary>
public sealed record CourseEntry(string Driver, DayOfWeek Day, IReadOnlyList<long> StoreIds);

/// <summary>발주서 품목 1개 (모든 코스 공통, requirement 8.4). 목록 순서 = 발주서 순서.</summary>
/// <param name="PanItemId">연결한 판매박사 상품 번호 (없으면 null)</param>
public sealed record OrderItem(string Name, bool InUse, long? PanItemId);

/// <summary>요일 한글 표시.</summary>
public static class DayText
{
    /// <summary>코스 요일 순서 (월 ~ 일).</summary>
    public static readonly DayOfWeek[] Week =
    [
        DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Thursday,
        DayOfWeek.Friday, DayOfWeek.Saturday, DayOfWeek.Sunday,
    ];

    public static string Short(DayOfWeek d) => "일월화수목금토"[(int)d].ToString();

    /// <summary>코스 이름 (예 : "홍길동 월").</summary>
    public static string CourseName(string driver, DayOfWeek d) => $"{driver} {Short(d)}";
}
