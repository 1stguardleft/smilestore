using SmileStore.Core.Course;
using SmileStore.Core.Firebird;
using SmileStore.Core.Storage;
using Xunit;

namespace SmileStore.Tests;

/// <summary>매장·코스·발주서 품목 (requirement 8장) : 코스 자동 제안, 품목 이름, 저장소.</summary>
public sealed class CourseTests : IDisposable
{
    private readonly string _root;

    public CourseTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "smilecourse_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_root);
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch { }
    }

    private static PanStore Store(long id, string driver, string vendor = "세븐일레븐") =>
        CourseSourceReader.ToStore(id, $"매장{id}점 {10000 + id}", driver, vendor, "", "");

    // 2026-11-02 = 월요일
    private static readonly DateOnly Mon = new(2026, 11, 2);

    /// <summary>주 week(0부터)의 요일 offset(0=월) 날짜에 storeIds 순서대로 전표 입력.</summary>
    private static IEnumerable<DeliverySlip> Day(int week, int offset, string driver, params long[] storeIds)
    {
        var date = Mon.AddDays(week * 7 + offset);
        long no = 100000 + week * 1000 + offset * 100;
        return storeIds.Select((id, i) => new DeliverySlip(no + i, id, date, driver));
    }

    [Fact]
    public void 거래처_이름에서_점포코드_분리()
    {
        var s = CourseSourceReader.ToStore(1, "New Wave 소공점 010250", " 기사A ", "세븐일레븐", "02-0000-0000", "");
        Assert.Equal("10250", s.Code);
        Assert.Equal("New Wave 소공점", s.Name);
        Assert.Equal("기사A", s.Driver);
        Assert.True(s.IsSeven);
        Assert.Equal("02-0000-0000", s.Contact);

        var noCode = CourseSourceReader.ToStore(2, "본사 창고", "", "거래중지점포", "", "");
        Assert.Equal("", noCode.Code);
        Assert.False(noCode.IsSeven);
    }

    [Fact]
    public void 제안_기사x요일_순서는_전표_입력순()
    {
        var stores = new[] { Store(1, "A"), Store(2, "A"), Store(3, "A"), Store(4, "B") };
        var slips = new List<DeliverySlip>();
        for (int w = 0; w < 4; w++)
        {
            slips.AddRange(Day(w, 0, "A", 3, 1, 2));   // 월 : 3 → 1 → 2
            slips.AddRange(Day(w, 3, "B", 4));         // 목 : B 기사
        }

        var courses = CourseSuggester.Suggest(stores, slips);

        Assert.Equal(2, courses.Count);
        var a = courses.Single(c => c.Driver == "A");
        Assert.Equal(DayOfWeek.Monday, a.Day);
        Assert.Equal([3L, 1L, 2L], a.StoreIds);
        var b = courses.Single(c => c.Driver == "B");
        Assert.Equal(DayOfWeek.Thursday, b.Day);
    }

    [Fact]
    public void 제안_거꾸로_입력한_주는_뒤집어_맞춤()
    {
        var stores = Enumerable.Range(1, 5).Select(i => Store(i, "A")).ToArray();
        var slips = new List<DeliverySlip>();
        slips.AddRange(Day(0, 0, "A", 1, 2, 3, 4, 5));
        slips.AddRange(Day(1, 0, "A", 5, 4, 3, 2, 1));   // 끝 매장부터 입력한 주
        slips.AddRange(Day(2, 0, "A", 1, 2, 3, 4, 5));
        slips.AddRange(Day(3, 0, "A", 1, 2, 4, 3, 5));   // 한 곳만 자리 바뀜

        var c = Assert.Single(CourseSuggester.Suggest(stores, slips));
        Assert.Equal([1L, 2L, 3L, 4L, 5L], c.StoreIds);
    }

    [Fact]
    public void 제안_기준주가_거꾸로여도_다수_방향을_따름()
    {
        // 매장이 가장 많은 날(기준)이 거꾸로 입력된 주
        var stores = Enumerable.Range(1, 4).Select(i => Store(i, "A")).ToArray();
        var slips = new List<DeliverySlip>();
        slips.AddRange(Day(0, 0, "A", 1, 2, 3));
        slips.AddRange(Day(1, 0, "A", 1, 2, 3));
        slips.AddRange(Day(2, 0, "A", 4, 3, 2, 1));      // 기준(4곳), 거꾸로

        var c = Assert.Single(CourseSuggester.Suggest(stores, slips));
        Assert.Equal([1L, 2L, 3L, 4L], c.StoreIds);
    }

    [Fact]
    public void 제안_배송요일은_2번이상_또는_가장많은_요일()
    {
        var stores = new[] { Store(1, "A"), Store(2, "A") };
        var slips = new List<DeliverySlip>();
        for (int w = 0; w < 4; w++)
        {
            slips.AddRange(Day(w, 0, "A", 1, 2));       // 월 : 1·2
            slips.AddRange(Day(w, 3, "A", 1));          // 목 : 1 (주 2회 매장)
        }
        slips.AddRange(Day(1, 2, "A", 2));              // 수 : 2가 한 번만 (임시 배송) → 제외

        var courses = CourseSuggester.Suggest(stores, slips);
        Assert.Equal([1L, 2L], courses.Single(c => c.Day == DayOfWeek.Monday).StoreIds);
        Assert.Equal([1L], courses.Single(c => c.Day == DayOfWeek.Thursday).StoreIds);
        Assert.DoesNotContain(courses, c => c.Day == DayOfWeek.Wednesday);
    }

    [Fact]
    public void 제안_세븐이_아닌_매장_빼고_기사는_지금_거래처_담당()
    {
        var stores = new[] { Store(1, "새기사"), Store(2, "A", "거래중지점포"), Store(3, "") };
        var slips = new List<DeliverySlip>();
        for (int w = 0; w < 2; w++)
            slips.AddRange(Day(w, 1, "옛기사", 1, 2, 3));

        var courses = CourseSuggester.Suggest(stores, slips);
        Assert.Equal([1L], courses.Single(c => c.Driver == "새기사").StoreIds);
        // 거래처 담당이 비어 있으면 전표 담당으로
        Assert.Equal([3L], courses.Single(c => c.Driver == "옛기사").StoreIds);
        Assert.DoesNotContain(courses, c => c.StoreIds.Contains(2));
    }

    [Theory]
    [InlineData("야채/과일_10(방울토마토)", "방울토마토")]
    [InlineData("야채/과일_13(샤인머스캣)", "샤인머스캣")]
    [InlineData("바나나 3입", "바나나 3입")]
    [InlineData("방울토마토(759g)", "방울토마토(759g)")]
    public void 품목_짧은_이름(string pan, string expected) =>
        Assert.Equal(expected, CourseSuggester.ShortItemName(pan));

    [Fact]
    public void 품목_제안_많이_팔린_순_적은건_사용안함()
    {
        var items = CourseSuggester.SuggestItems(
        [
            new PanItem(1, "야채/과일_10(방울토마토)", 300),
            new PanItem(2, "바나나 3입", 2000),
            new PanItem(3, "야채/과일_5(방울토마토)", 10),   // 같은 짧은 이름 → 빠짐
            new PanItem(4, "방울토마토(중)", 5),              // 1% 미만 → 사용 안 함
        ]);
        Assert.Equal(["바나나 3입", "방울토마토", "방울토마토(중)"], items.Select(i => i.Name));
        Assert.Equal(1L, items[1].PanItemId);
        Assert.False(items[2].InUse);
    }

    [Fact]
    public void 저장소_코스_품목_표시이름()
    {
        var db = new SmileDatabase(Path.Combine(_root, "app.db"));
        db.EnsureCreated();
        db.EnsureCreated();
        var repo = new CourseRepository(db);

        Assert.False(repo.HasAnyCourse());
        repo.ReplaceAllCourses(
        [
            new CourseEntry("B", DayOfWeek.Thursday, [7]),
            new CourseEntry("A", DayOfWeek.Monday, [3, 1, 2]),
            new CourseEntry("A", DayOfWeek.Thursday, [1]),
        ]);
        Assert.True(repo.HasAnyCourse());
        var all = repo.GetAllCourses();
        Assert.Equal(["A 월", "A 목", "B 목"], all.Select(c => DayText.CourseName(c.Driver, c.Day)));
        Assert.Equal([3L, 1L, 2L], repo.GetCourse("A", DayOfWeek.Monday));

        repo.SaveCourse("A", DayOfWeek.Monday, [2, 3, 2]);   // 중복은 한 번만
        Assert.Equal([2L, 3L], repo.GetCourse("A", DayOfWeek.Monday));
        repo.SaveCourse("A", DayOfWeek.Thursday, []);       // 빈 목록 = 코스 지움
        Assert.Equal(2, repo.GetAllCourses().Count);

        repo.SaveItems([new("바나나 3입", true, 10), new(" ", true, null), new("감귤", false, null)]);
        Assert.Equal([new OrderItem("바나나 3입", true, 10), new OrderItem("감귤", false, null)], repo.GetItems());

        repo.SetDisplayName(5, "N/W소공점");
        repo.SetDisplayName(6, "임시");
        repo.SetDisplayName(6, "  ");
        Assert.Equal(new Dictionary<long, string> { [5] = "N/W소공점" }, repo.GetDisplayNames());
    }

    [Fact]
    public void 카탈로그_표시이름_기사목록_발주서()
    {
        var stores = new[]
        {
            CourseSourceReader.ToStore(1, "New Wave 소공점 10250", "B", "세븐일레븐", "02-1", "010-1"),
            CourseSourceReader.ToStore(2, "계산시장점 18335", "A", "세븐일레븐", "", ""),
            CourseSourceReader.ToStore(3, "옛매장 11111", "C", "거래중지점포", "", ""),
        };
        var src = new CourseSource(stores, ["A", "D"], [], [], new DateOnly(2026, 10, 6), new DateOnly(2026, 11, 30));
        var cat = new CourseCatalog(src, new Dictionary<long, string> { [1] = "N/W소공점" });

        Assert.Equal("N/W소공점", cat.DisplayName(1));
        Assert.Equal("계산시장점", cat.DisplayName(2));
        Assert.Contains("판매박사에 없는 매장", cat.DisplayName(9));
        Assert.Equal([1L, 2L], cat.SevenStores.Select(s => s.Id));   // 세븐만, 이름 순(영문 이름이 한글보다 앞)

        cat.SetDisplayName(1, "  ");                                  // 비우면 기본 이름
        Assert.Equal("New Wave 소공점", cat.DisplayName(1));
        cat.SetDisplayName(2, "계산시장점");                          // 기본 이름과 같으면 고친 이름 아님
        Assert.False(cat.HasCustomName(2));

        // 기사 = 직원 + 세븐 매장 담당 + 코스 기사 (거래중지 매장 담당 C는 빠짐)
        Assert.Equal(["A", "B", "D", "E"], cat.Drivers([new CourseEntry("E", DayOfWeek.Monday, [1])]));

        var sheet = cat.BuildSheet(new CourseEntry("B", DayOfWeek.Friday, [1, 2]), new DateOnly(2026, 12, 11),
            [new OrderItem("바나나", true, null), new OrderItem("참외", false, null), new OrderItem("감귤", true, null)]);
        Assert.Equal(["New Wave 소공점", "계산시장점"], sheet.Stores.Select(s => s.Name));
        Assert.Equal("02-1 / 010-1", sheet.Stores[0].Contact);
        Assert.Equal(["바나나", "감귤"], sheet.Items);                // 쓰지 않는 품목은 빠짐
        Assert.Equal("B 금요일 코스", sheet.Title);
    }

    [Fact]
    public void 변경알림_코스없음_세븐아님_판매박사없음_기사다름()
    {
        var stores = new[]
        {
            CourseSourceReader.ToStore(1, "가매장 10001", "A", "세븐일레븐", "", ""),   // 정상
            CourseSourceReader.ToStore(2, "나매장 10002", "A", "세븐일레븐", "", ""),   // 코스 없음
            CourseSourceReader.ToStore(3, "다매장 10003", "A", "거래중지점포", "", ""), // 세븐 아님
            CourseSourceReader.ToStore(4, "라매장 10004", "B", "세븐일레븐", "", ""),   // 기사 다름
        };
        var cat = new CourseCatalog(new CourseSource(stores, [], [], [], default, default), new Dictionary<long, string>());
        var courses = new[]
        {
            new CourseEntry("A", DayOfWeek.Monday, [1, 3, 4, 9]),
            new CourseEntry("B", DayOfWeek.Tuesday, [4]),
        };

        var n = CourseChecker.Check(cat, courses);
        Assert.Equal(
            [(CourseNoticeKind.코스없음, 2L), (CourseNoticeKind.세븐아님, 3L), (CourseNoticeKind.판매박사없음, 9L), (CourseNoticeKind.기사다름, 4L)],
            n.Select(x => (x.Kind, x.StoreId)));
        Assert.Equal("A", Assert.Single(n.Single(x => x.Kind == CourseNoticeKind.기사다름).Courses).Driver);
        Assert.Contains("코스에 없는 세븐 매장 1곳", CourseChecker.Summary(n));
    }

    [Fact]
    public void 다음_배송일은_내일부터_코스가_있는_요일()
    {
        var courses = new[] { new CourseEntry("A", DayOfWeek.Monday, [1]), new CourseEntry("A", DayOfWeek.Friday, [1]) };
        Assert.Equal(new DateOnly(2026, 12, 11), CourseChecker.NextDeliveryDate(new DateOnly(2026, 12, 8), courses));   // 화 → 금
        Assert.Equal(new DateOnly(2026, 12, 14), CourseChecker.NextDeliveryDate(new DateOnly(2026, 12, 11), courses));  // 금 → 월
        Assert.Equal(new DateOnly(2026, 12, 9), CourseChecker.NextDeliveryDate(new DateOnly(2026, 12, 8), []));          // 코스 없음 → 내일
    }
}
