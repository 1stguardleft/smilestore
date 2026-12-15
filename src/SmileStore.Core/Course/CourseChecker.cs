namespace SmileStore.Core.Course;

/// <summary>코스 변경 알림 종류 (requirement 8.3).</summary>
public enum CourseNoticeKind
{
    /// <summary>코스 대상 매장(세븐·개인편의점)인데 어느 코스에도 없음 (새 매장 등)</summary>
    코스없음,
    /// <summary>세븐일레븐 구분이 아니게 된(거래중지·이관 등) 매장이 코스에 남아 있음</summary>
    세븐아님,
    /// <summary>판매박사 거래처에서 사라진 매장이 코스에 남아 있음</summary>
    판매박사없음,
    /// <summary>판매박사 담당 기사와 코스 기사가 다름</summary>
    기사다름,
}

/// <summary>알림 1건. Courses = 그 매장이 들어 있는 코스(코스없음이면 빈 목록).</summary>
public sealed record CourseNotice(CourseNoticeKind Kind, long StoreId, string StoreName, string Detail,
                                  IReadOnlyList<CourseEntry> Courses);

/// <summary>판매박사 자료와 저장된 코스를 비교해 코스를 고쳐야 할 매장을 찾는다.</summary>
public static class CourseChecker
{
    public static IReadOnlyList<CourseNotice> Check(CourseCatalog catalog, IReadOnlyList<CourseEntry> courses)
    {
        var list = new List<CourseNotice>();
        var byStore = courses.SelectMany(c => c.StoreIds.Select(id => (id, c)))
                             .GroupBy(x => x.id)
                             .ToDictionary(g => g.Key, g => (IReadOnlyList<CourseEntry>)g.Select(x => x.c).ToList());

        foreach (var s in catalog.CourseStores)
            if (!byStore.ContainsKey(s.Id))
                list.Add(new CourseNotice(CourseNoticeKind.코스없음, s.Id, s.FullName,
                    s.Driver.Length > 0 ? $"담당 {s.Driver}" : "담당 기사 없음", []));

        foreach (var (id, inCourses) in byStore)
        {
            var s = catalog.Store(id);
            var name = catalog.DisplayName(id);
            if (s is null)
            {
                list.Add(new CourseNotice(CourseNoticeKind.판매박사없음, id, name, "판매박사 거래처에 없음", inCourses));
                continue;
            }
            if (!s.IsCourseTarget)
            {
                list.Add(new CourseNotice(CourseNoticeKind.세븐아님, id, s.FullName, $"지금 구분 : {s.Vendor}", inCourses));
                continue;
            }
            // 직원번호로 비교(2026-12-13). 거래처 담당 이름이 직원 목록에 없으면 어느 코스와도 다름
            var storeDriver = catalog.DriverIdOf(s.Driver);
            var other = inCourses.Where(c => s.Driver.Length > 0 && c.DriverId != storeDriver).ToList();
            if (other.Count > 0)
                list.Add(new CourseNotice(CourseNoticeKind.기사다름, id, s.FullName,
                    $"판매박사 담당 {s.Driver}{(storeDriver is null ? "(직원 목록에 없음)" : "")}, " +
                    $"코스 기사 {string.Join("·", other.Select(c => c.Driver).Distinct())}", other));
        }

        return list.OrderBy(n => n.Kind).ThenBy(n => n.StoreName, StringComparer.CurrentCulture).ToList();
    }

    /// <summary>알림 종류 한글 설명.</summary>
    public static string KindText(CourseNoticeKind k) => k switch
    {
        CourseNoticeKind.코스없음 => "코스에 없는 매장",
        CourseNoticeKind.세븐아님 => "세븐·개인편의점이 아닌데 코스에 남은 매장",
        CourseNoticeKind.판매박사없음 => "판매박사에 없는데 코스에 남은 매장",
        CourseNoticeKind.기사다름 => "담당 기사가 코스와 다른 매장",
        _ => k.ToString(),
    };

    /// <summary>요약 한 줄 (예 : "코스에 없는 매장 3곳 · 담당 기사가 코스와 다른 매장 1곳").</summary>
    public static string Summary(IReadOnlyList<CourseNotice> notices) =>
        string.Join(" · ", notices.GroupBy(n => n.Kind).OrderBy(g => g.Key).Select(g => $"{KindText(g.Key)} {g.Count()}곳"));

    /// <summary>배송 날짜 기본값 : 내일부터 코스가 있는 첫 요일 (코스가 하나도 없으면 내일).</summary>
    public static DateOnly NextDeliveryDate(DateOnly today, IReadOnlyList<CourseEntry> courses)
    {
        var days = courses.Where(c => c.StoreIds.Count > 0).Select(c => c.Day).ToHashSet();
        for (int i = 1; i <= 7; i++)
        {
            var d = today.AddDays(i);
            if (days.Contains(d.DayOfWeek)) return d;
        }
        return today.AddDays(1);
    }
}
