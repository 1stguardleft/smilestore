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

    /// <summary>코스 대상(업체구분 세븐일레븐·개인편의점) 매장, 이름 순.</summary>
    public IEnumerable<PanStore> CourseStores =>
        _stores.Values.Where(s => s.IsCourseTarget).OrderBy(s => s.Name, StringComparer.CurrentCulture);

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
    /// 코스 기사 목록 : 판매박사 직원 + 저장된 코스의 기사 (직원번호로 겹침 없이, 이름 순). 2026-12-13부터 직원번호 기준이라
    /// 직원 목록에 없는 거래처 담당 이름은 기사로 고를 수 없음(판매박사에 직원으로 등록하면 나옴).
    /// </summary>
    public IReadOnlyList<PanDriver> Drivers(IEnumerable<CourseEntry> courses) =>
        Source.Drivers
              .Concat(courses.Select(c => c.DriverInfo))
              .GroupBy(d => d.Id)
              .Select(g => g.First())
              .OrderBy(d => d.Name, StringComparer.CurrentCulture).ThenBy(d => d.Id)
              .ToList();

    /// <summary>거래처·전표의 담당 이름 → 직원번호 (직원 목록에 없으면 null).</summary>
    public long? DriverIdOf(string? name) => DriverMap.IdOf(Source.Drivers, name);

    /// <summary>코스 1개의 발주서 (date = 배송 날짜, items = 쓰는 품목만 순서대로).</summary>
    public OrderSheet BuildSheet(CourseEntry course, DateOnly date, IReadOnlyList<OrderItem> items) =>
        new(course.Driver, course.Day, date,
            course.StoreIds.Select(id => new OrderSheetStore(DisplayName(id), Store(id)?.Contact ?? "")).ToList(),
            items.Where(i => i.InUse).Select(i => i.Name).ToList());

    /// <summary>발주서 작성 화면에서 채운 값(entry)까지 넣은 발주서 (2026-12-11).</summary>
    public OrderSheet BuildSheet(CourseEntry course, DateOnly date, IReadOnlyList<OrderItem> items, OrderEntrySheet? entry)
    {
        var sheet = BuildSheet(course, date, items);
        if (entry is null) return sheet;
        var names = sheet.Items;
        static string Q(int? v) => v?.ToString() ?? "";
        var stores = course.StoreIds.Select((id, i) =>
        {
            var cells = names.Select(n => entry.Get(id, n)).ToList();
            return sheet.Stores[i] with
            {
                Stock = cells.Select(c => Q(c.Stock)).ToList(),
                Out = cells.Select(c => Q(c.Out)).ToList(),
                Return = cells.Select(c => c.Return is > 0 ? Q(c.Return) : "").ToList(),   // 반품은 반품 열에 (2026-12-13)
                Memo = OrderFill.PrintMemo([], entry.Memo(id)),
            };
        }).ToList();
        return sheet with { Stores = stores };
    }
}
