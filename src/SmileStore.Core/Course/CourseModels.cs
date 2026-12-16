namespace SmileStore.Core.Course;

/// <summary>
/// 판매박사 거래처(GOGAEK) 1곳. 코스·발주서 대상은 업체구분이 세븐일레븐 또는 개인편의점인 매장(requirement 8.2, 2026-12-15 개인편의점 추가).
/// </summary>
/// <param name="Id">거래처 번호 GOGAEKCOUNT (코스 저장 키)</param>
/// <param name="FullName">판매박사 상호 (예 : "계산시장점 18335")</param>
/// <param name="Code">세븐 점포코드 (상호 끝 숫자, 앞자리 0 제거). 없으면 빈 값</param>
/// <param name="Name">점포코드를 뺀 이름 (발주서 기본 표시 이름)</param>
/// <param name="Driver">담당 배송기사 (GOGAEK.DAMDANGNAME). 없으면 빈 값</param>
/// <param name="Vendor">업체구분 (세븐일레븐 / 거래중지점포 / 이관점포 / 대기점포 / 개인편의점)</param>
/// <param name="Tel">전화 (TEL1)</param>
/// <param name="Mobile">휴대폰 (HANDPHON)</param>
/// <param name="Addr1">주소1 (ADDR1, 2026-12-16 : 세븐 홈페이지 주소를 넣음)</param>
/// <param name="Addr2">주소2 (ADDR2)</param>
public sealed record PanStore(long Id, string FullName, string Code, string Name, string Driver,
                              string Vendor, string Tel, string Mobile, string Addr1 = "", string Addr2 = "")
{
    /// <summary>주소 = 주소1 + 주소2 (연락처처럼 판매박사에서 읽어 씀, 2026-12-16). 없으면 빈 값.</summary>
    public string Address => $"{Addr1.Trim()} {Addr2.Trim()}".Trim();

    /// <summary>세븐일레븐 매장인지 (파트너포탈 재고·입고 대상).</summary>
    public bool IsSeven => Vendor.Replace(" ", "") == "세븐일레븐";

    /// <summary>개인편의점인지 (2026-12-15 : 납품하는 곳이 있어 코스·발주서 대상. 파트너포탈 대상은 아님).</summary>
    public bool IsPersonal => Vendor.Replace(" ", "") == "개인편의점";

    /// <summary>코스·발주서 대상 : 세븐일레븐 또는 개인편의점.</summary>
    public bool IsCourseTarget => IsSeven || IsPersonal;

    /// <summary>발주서 연락처 = 판매박사 휴대폰(HANDPHON) 1개만 (2026-12-13 사용자 요청, 전화 TEL1은 쓰지 않음). 없으면 빈 값.</summary>
    public string Contact => Mobile.Trim();
}

/// <summary>판매 전표 1장(배송 순서 제안용). 반품만 있는 전표는 넣지 않는다.</summary>
/// <param name="SlipNo">전표 번호 (입력 순서)</param>
public sealed record DeliverySlip(long SlipNo, long StoreId, DateOnly Date, string Driver);

/// <summary>판매박사 상품(JAEPUM)과 최근 판매 줄 수(품목 제안용).</summary>
public sealed record PanItem(long Id, string Name, int LineCount);

/// <summary>판매박사 직원(JIKWON) 1명 = 배송기사. Id = 직원번호 JIKWON_COUNT (코스 저장 키, 2026-12-13).</summary>
public sealed record PanDriver(long Id, string Name)
{
    /// <summary>담당 기사가 없는(또는 직원 목록에 없는 기사의) 매장을 모으는 코스.</summary>
    public static readonly PanDriver None = new(0, "(담당 없음)");
}

/// <summary>코스 제안·관리에 쓰는 판매박사 자료 묶음. Drivers = 판매박사 직원(이름 있는 사람).</summary>
public sealed record CourseSource(
    IReadOnlyList<PanStore> Stores,
    IReadOnlyList<PanDriver> Drivers,
    IReadOnlyList<DeliverySlip> Slips,
    IReadOnlyList<PanItem> Items,
    DateOnly From,
    DateOnly To);

/// <summary>
/// 배송기사 × 요일 코스 1개 (requirement 8.3). 매장 순서 = 발주서 위 → 아래 = 배송 순서.
/// DriverId = 판매박사 직원번호(코스 키, 2026-12-13), Driver = 그 직원 이름(표시용).
/// </summary>
public sealed record CourseEntry(long DriverId, string Driver, DayOfWeek Day, IReadOnlyList<long> StoreIds)
{
    public PanDriver DriverInfo => new(DriverId, Driver);
}

/// <summary>발주서 품목 1개 (모든 코스 공통, requirement 8.4). 목록 순서 = 발주서 순서.</summary>
/// <param name="PanItemId">연결한 판매박사 상품 번호 (없으면 null)</param>
public sealed record OrderItem(string Name, bool InUse, long? PanItemId);

/// <summary>
/// 담당 이름 → 직원번호 (2026-12-13). 판매박사 거래처(GOGAEK.DAMDANGNAME)·전표(PANMAETOP.DAMDANG_NAME)는 담당을 이름으로만 적으므로
/// 직원(JIKWON) 이름으로 직원번호를 찾는다. 같은 이름 직원이 둘 이상이면 번호가 작은 쪽.
/// </summary>
public static class DriverMap
{
    public static Dictionary<string, long> Build(IEnumerable<PanDriver> drivers) =>
        drivers.Where(d => d.Name.Trim().Length > 0)
               .GroupBy(d => d.Name.Trim())
               .ToDictionary(g => g.Key, g => g.Min(d => d.Id));

    public static long? IdOf(IEnumerable<PanDriver> drivers, string? name)
    {
        var n = (name ?? "").Trim();
        if (n.Length == 0) return null;
        long? best = null;
        foreach (var d in drivers)
            if (d.Name.Trim() == n && (best is null || d.Id < best)) best = d.Id;
        return best;
    }
}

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
