namespace SmileStore.Core.Course;

/// <summary>
/// 코스 화면·발주서에서 쓰는 매장 정보 모음 : 판매박사 자료(CourseSource) + 프로그램에서 고친 발주서 표시 이름.
/// </summary>
public sealed class CourseCatalog
{
    private readonly Dictionary<long, PanStore> _stores;
    private readonly Dictionary<long, string> _displayNames;

    public CourseCatalog(CourseSource source, IReadOnlyDictionary<long, string> displayNames)
    {
        Source = source;
        _stores = source.Stores.GroupBy(s => s.Id).ToDictionary(g => g.Key, g => g.First());
        _displayNames = new Dictionary<long, string>(displayNames);
    }

    public CourseSource Source { get; }

    /// <summary>코스 대상(세븐일레븐 구분) 매장, 이름 순.</summary>
    public IEnumerable<PanStore> SevenStores =>
        _stores.Values.Where(s => s.IsSeven).OrderBy(s => s.Name, StringComparer.CurrentCulture);

    public PanStore? Store(long id) => _stores.GetValueOrDefault(id);

    /// <summary>프로그램에서 고친 표시 이름이 있는지.</summary>
    public bool HasCustomName(long id) => _displayNames.ContainsKey(id);

    /// <summary>발주서 표시 이름 : 고친 이름 → 점포코드 뺀 이름 → (판매박사에 없는 매장).</summary>
    public string DisplayName(long id) =>
        _displayNames.TryGetValue(id, out var n) ? n
        : _stores.TryGetValue(id, out var s) ? s.Name
        : $"(판매박사에 없는 매장 {id})";

    /// <summary>표시 이름을 바꾼 뒤 화면 정보도 맞춘다(저장은 CourseRepository.SetDisplayName).</summary>
    public void SetDisplayName(long id, string? name)
    {
        var store = Store(id);
        if (string.IsNullOrWhiteSpace(name) || (store is not null && name.Trim() == store.Name))
            _displayNames.Remove(id);
        else
            _displayNames[id] = name.Trim();
    }

    /// <summary>
    /// 코스 기사 목록 : 판매박사 직원 + 세븐 매장 담당 기사 + 저장된 코스의 기사 (이름 순, 빈 이름 제외).
    /// </summary>
    public IReadOnlyList<string> Drivers(IEnumerable<CourseEntry> courses) =>
        Source.Drivers
              .Concat(SevenStores.Select(s => s.Driver))
              .Concat(courses.Select(c => c.Driver))
              .Where(d => !string.IsNullOrWhiteSpace(d))
              .Distinct()
              .OrderBy(d => d, StringComparer.CurrentCulture)
              .ToList();

    /// <summary>코스 1개의 발주서 (date = 배송 날짜, items = 쓰는 품목만 순서대로).</summary>
    public OrderSheet BuildSheet(CourseEntry course, DateOnly date, IReadOnlyList<OrderItem> items) =>
        new(course.Driver, course.Day, date,
            course.StoreIds.Select(id => new OrderSheetStore(DisplayName(id), Store(id)?.Contact ?? "")).ToList(),
            items.Where(i => i.InUse).Select(i => i.Name).ToList());
}
