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

    /// <summary>판매박사 직원 목록(직원번호 1부터 차례로).</summary>
    private static PanDriver[] Staff(params string[] names) => names.Select((n, i) => new PanDriver(i + 1, n)).ToArray();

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
        Assert.Equal("", s.Contact);                                   // 연락처 = 휴대폰만(전화는 안 씀)

        var noCode = CourseSourceReader.ToStore(2, "본사 창고", "", "거래중지점포", "", "");
        Assert.Equal("", noCode.Code);
        Assert.False(noCode.IsSeven);
        Assert.False(noCode.IsCourseTarget);

        var personal = CourseSourceReader.ToStore(3, "동네마트", "", "개인편의점", "", "");
        Assert.False(personal.IsSeven);                                // 파트너포탈 대상 아님
        Assert.True(personal.IsPersonal);
        Assert.True(personal.IsCourseTarget);                          // 코스·발주서 대상 (2026-12-15)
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

        var courses = CourseSuggester.Suggest(stores, slips, Staff("A", "B"));

        Assert.Equal(2, courses.Count);
        var a = courses.Single(c => c.Driver == "A");
        Assert.Equal(DayOfWeek.Monday, a.Day);
        Assert.Equal([3L, 1L, 2L], a.StoreIds);
        Assert.Equal(1L, a.DriverId);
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

        var c = Assert.Single(CourseSuggester.Suggest(stores, slips, Staff("A")));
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

        var c = Assert.Single(CourseSuggester.Suggest(stores, slips, Staff("A")));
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

        var courses = CourseSuggester.Suggest(stores, slips, Staff("A"));
        Assert.Equal([1L, 2L], courses.Single(c => c.Day == DayOfWeek.Monday).StoreIds);
        Assert.Equal([1L], courses.Single(c => c.Day == DayOfWeek.Thursday).StoreIds);
        Assert.DoesNotContain(courses, c => c.Day == DayOfWeek.Wednesday);
    }

    [Fact]
    public void 제안_세븐이_아닌_매장_빼고_기사는_지금_거래처_담당()
    {
        var stores = new[] { Store(1, "새기사"), Store(2, "A", "거래중지점포"), Store(3, ""), Store(4, "퇴사자") };
        var slips = new List<DeliverySlip>();
        for (int w = 0; w < 2; w++)
            slips.AddRange(Day(w, 1, "옛기사", 1, 2, 3, 4));

        var courses = CourseSuggester.Suggest(stores, slips, Staff("새기사", "옛기사"));
        Assert.Equal([1L], courses.Single(c => c.Driver == "새기사").StoreIds);
        // 거래처 담당이 비어 있으면 전표 담당으로
        Assert.Equal([3L], courses.Single(c => c.DriverId == 2).StoreIds);
        // 직원 목록에 없는 담당 이름 → (담당 없음), 직원번호 0
        var none = courses.Single(c => c.DriverId == 0);
        Assert.Equal([4L], none.StoreIds);
        Assert.Equal(CourseSuggester.NoDriver, none.Driver);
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
    public void 판매박사_상품으로_품목_만들기()
    {
        var items = CourseSuggester.SuggestItemsFromProducts(
        [
            new PanProduct(1, "야채/과일_10(방울토마토)", 300, null),
            new PanProduct(2, "바나나 3입", 2000, null, "8801234567890"),
            new PanProduct(3, "야채/과일_5(방울토마토)", 10, null),        // 같은 짧은 이름 → 빠짐
            new PanProduct(4, "깐밤", 0, null, "8800000000001"),           // 안 팔렸지만 바코드 있음 → 넣되 안 씀
            new PanProduct(5, "옛날 상품", 0, null),                        // 안 팔리고 바코드 없음 → 빠짐
            new PanProduct(6, "지운 상품", 50, null, InMaster: false),     // 상품 목록에 없음 → 빠짐
            new PanProduct(7, "방울토마토(중)", 5, null),                   // 1% 미만 → 안 씀
        ]);
        Assert.Equal(["바나나 3입", "방울토마토", "방울토마토(중)", "깐밤"], items.Select(i => i.Name));
        Assert.Equal(1L, items[1].PanItemId);
        Assert.Equal([true, true, false, false], items.Select(i => i.InUse));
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
            new CourseEntry(2, "B", DayOfWeek.Thursday, [7]),
            new CourseEntry(1, "A", DayOfWeek.Monday, [3, 1, 2]),
            new CourseEntry(1, "A", DayOfWeek.Thursday, [1]),
        ]);
        Assert.True(repo.HasAnyCourse());
        var all = repo.GetAllCourses();
        Assert.Equal(["A 월", "A 목", "B 목"], all.Select(c => DayText.CourseName(c.Driver, c.Day)));
        Assert.Equal([3L, 1L, 2L], repo.GetCourse(1, DayOfWeek.Monday));

        var a = new PanDriver(1, "A");
        repo.SaveCourse(a, DayOfWeek.Monday, [2, 3, 2]);   // 중복은 한 번만
        Assert.Equal([2L, 3L], repo.GetCourse(1, DayOfWeek.Monday));
        repo.SaveCourse(a, DayOfWeek.Thursday, []);       // 빈 목록 = 코스 지움
        Assert.Equal(2, repo.GetAllCourses().Count);

        repo.SaveItems([new("바나나 3입", true, 10), new(" ", true, null), new("감귤", false, null)]);
        Assert.Equal([new OrderItem("바나나 3입", true, 10), new OrderItem("감귤", false, null)], repo.GetItems());

        repo.SetDisplayName(5, "N/W소공점");
        repo.SetDisplayName(6, "임시");
        repo.SetDisplayName(6, "  ");
        Assert.Equal(new Dictionary<long, string> { [5] = "N/W소공점" }, repo.GetDisplayNames());

        // 발주서 연락처 (2026-12-16) : 표시 이름과 같은 줄에 따로 저장, null = 판매박사 값, "" = 연락처 없음
        repo.SetContact(5, "010-9999-0000");
        repo.SetContact(7, "");
        repo.SetContact(8, "02-1");
        repo.SetContact(8, null);
        Assert.Equal(new Dictionary<long, string> { [5] = "010-9999-0000", [7] = "" }, repo.GetContacts());
        Assert.Equal("N/W소공점", repo.GetDisplayNames()[5]);                 // 이름은 그대로
    }

    [Fact]
    public void 예전_기사이름_자료를_직원번호로_옮김()
    {
        var db = new SmileDatabase(Path.Combine(_root, "old.db"));
        db.EnsureCreated();
        // 예전(2026-12-12까지) 모양 : 기사 이름이 키
        using (var conn = db.OpenConnection())
        using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = """
                DROP TABLE course_store; DROP TABLE order_entry; DROP TABLE order_memo;
                CREATE TABLE course_store (driver TEXT NOT NULL, weekday INTEGER NOT NULL, store_id INTEGER NOT NULL, seq INTEGER NOT NULL,
                    updated_at TEXT NOT NULL, PRIMARY KEY (driver, weekday, store_id));
                CREATE TABLE order_entry (ship_date TEXT NOT NULL, driver TEXT NOT NULL, store_id INTEGER NOT NULL, item_name TEXT NOT NULL,
                    stock INTEGER, out_qty INTEGER, out_auto INTEGER NOT NULL DEFAULT 0, ret INTEGER, updated_at TEXT NOT NULL,
                    stock_auto INTEGER NOT NULL DEFAULT 0, PRIMARY KEY (ship_date, driver, store_id, item_name));
                CREATE TABLE order_memo (ship_date TEXT NOT NULL, driver TEXT NOT NULL, store_id INTEGER NOT NULL, memo TEXT NOT NULL,
                    updated_at TEXT NOT NULL, PRIMARY KEY (ship_date, driver, store_id));
                INSERT INTO course_store VALUES ('A', 1, 10, 1, 't'), ('A', 1, 11, 2, 't'), ('퇴사자', 2, 12, 1, 't'), ('(담당 없음)', 3, 13, 1, 't');
                INSERT INTO order_entry VALUES ('2026-12-14', 'A', 10, '바나나', 3, 5, 1, NULL, 't', 1), ('2026-12-15', '퇴사자', 12, '감', 1, 1, 0, NULL, 't', 0);
                INSERT INTO order_memo VALUES ('2026-12-14', 'A', 10, '전달', 't');
                """;
            cmd.ExecuteNonQuery();
        }
        db.EnsureCreated();   // 예전 표가 있어도 프로그램 시작은 그대로 됨
        var repo = new CourseRepository(db);
        var entries = new OrderEntryRepository(db);

        var r = repo.SyncDrivers([new PanDriver(7, "A"), new PanDriver(8, "B")]);
        Assert.Equal(["퇴사자"], r.NotMoved);
        Assert.Equal(5, r.Moved);   // 코스 3줄(A 2 + 담당 없음 1) + 작성 값 1 + 메모 1 ('퇴사자' 줄은 남김)
        var all = repo.GetAllCourses();
        Assert.Equal([10L, 11L], all.Single(c => c.DriverId == 7).StoreIds);
        Assert.Equal("A", all.Single(c => c.DriverId == 7).Driver);
        Assert.Equal([13L], all.Single(c => c.DriverId == 0).StoreIds);
        Assert.DoesNotContain(all, c => c.StoreIds.Contains(12));
        var e = entries.Get(new DateOnly(2026, 12, 14), 7);
        Assert.Equal(new OrderEntryCell(3, 5, true, null) { StockAuto = true }, e.Get(10, "바나나"));
        Assert.Equal("전달", e.Memo(10));

        // 판매박사에 '퇴사자'를 직원으로 등록하고 이름을 고친 뒤 다시 열면 : 남은 자료도 옮기고, 코스 기사 이름도 맞춤
        r = repo.SyncDrivers([new PanDriver(7, "A2"), new PanDriver(9, "퇴사자")]);
        Assert.Empty(r.NotMoved);
        all = repo.GetAllCourses();
        Assert.Equal([12L], all.Single(c => c.DriverId == 9).StoreIds);
        Assert.Equal("A2", all.Single(c => c.DriverId == 7).Driver);
        Assert.Equal(1, entries.Get(new DateOnly(2026, 12, 15), 9).Cells.Count);
        using (var conn = db.OpenConnection())
        using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = "SELECT COUNT(*) FROM sqlite_master WHERE name LIKE '%_by_name'";
            Assert.Equal(0L, (long)cmd.ExecuteScalar()!);   // 예전 표는 다 옮긴 뒤 지움
        }
        Assert.Equal(0, repo.SyncDrivers([new PanDriver(7, "A2")]).Moved);   // 여러 번 불러도 그대로
    }

    [Fact]
    public void 카탈로그_표시이름_기사목록_발주서()
    {
        var stores = new[]
        {
            CourseSourceReader.ToStore(1, "New Wave 소공점 10250", "B", "세븐일레븐", "02-1", "010-1"),
            CourseSourceReader.ToStore(2, "계산시장점 18335", "A", "세븐일레븐", "", ""),
            CourseSourceReader.ToStore(3, "옛매장 11111", "C", "거래중지점포", "", ""),
            CourseSourceReader.ToStore(4, "동네마트", "A", "개인 편의점", "", ""),
        };
        var src = new CourseSource(stores, [new PanDriver(1, "A"), new PanDriver(4, "D")], [], [], new DateOnly(2026, 10, 6), new DateOnly(2026, 11, 30));
        var cat = new CourseCatalog(src, new Dictionary<long, string> { [1] = "N/W소공점" });

        Assert.Equal("N/W소공점", cat.DisplayName(1));
        Assert.Equal("계산시장점", cat.DisplayName(2));
        Assert.Contains("판매박사에 없는 매장", cat.DisplayName(9));
        Assert.Equal([1L, 2L, 4L], cat.CourseStores.Select(s => s.Id));   // 세븐·개인편의점만, 이름 순(영문 이름이 한글보다 앞)

        cat.SetDisplayName(1, "  ");                                  // 비우면 기본 이름
        Assert.Equal("New Wave 소공점", cat.DisplayName(1));

        // 연락처 : 처음은 판매박사 휴대폰, 고치면 그 값, 판매박사 값과 같거나 null이면 되돌림
        Assert.Equal("010-1", cat.Contact(1));
        Assert.Equal("010-2", cat.SetContact(1, " 010-2 "));
        Assert.Equal("010-2", cat.Contact(1));
        Assert.True(cat.HasCustomContact(1));
        Assert.Null(cat.SetContact(1, "010-1"));
        Assert.False(cat.HasCustomContact(1));
        Assert.Equal("", cat.SetContact(1, ""));                      // 일부러 비움
        Assert.Equal("", cat.Contact(1));
        cat.SetContact(1, null);
        Assert.Equal("010-1", cat.Contact(1));
        cat.SetDisplayName(2, "계산시장점");                          // 기본 이름과 같으면 고친 이름 아님
        Assert.False(cat.HasCustomName(2));

        // 기사 = 판매박사 직원 + 코스 기사 (직원번호 기준. 직원 목록에 없는 거래처 담당 이름 B·C는 빠짐)
        Assert.Equal(["A", "D", "E"], cat.Drivers([new CourseEntry(5, "E", DayOfWeek.Monday, [1]), new CourseEntry(1, "A", DayOfWeek.Monday, [2])]).Select(d => d.Name));
        Assert.Equal(1L, cat.DriverIdOf(" A "));
        Assert.Null(cat.DriverIdOf("B"));

        var sheet = cat.BuildSheet(new CourseEntry(2, "B", DayOfWeek.Friday, [1, 2]), new DateOnly(2026, 12, 11),
            [new OrderItem("바나나", true, null), new OrderItem("참외", false, null), new OrderItem("감귤", true, null)]);
        Assert.Equal(["New Wave 소공점", "계산시장점"], sheet.Stores.Select(s => s.Name));
        Assert.Equal("010-1", sheet.Stores[0].Contact);              // 판매박사 휴대폰 1개만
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
            CourseSourceReader.ToStore(5, "마트", "A", "개인편의점", "", ""),            // 개인편의점은 코스 대상 (알림 없음)
            CourseSourceReader.ToStore(6, "바마트", "A", "개인편의점", "", ""),          // 코스 없는 개인편의점 → 코스 없음
        };
        var cat = new CourseCatalog(new CourseSource(stores, [new PanDriver(1, "A"), new PanDriver(2, "B")], [], [], default, default), new Dictionary<long, string>());
        var courses = new[]
        {
            new CourseEntry(1, "A", DayOfWeek.Monday, [1, 3, 4, 9, 5]),
            new CourseEntry(2, "B", DayOfWeek.Tuesday, [4]),
        };

        var n = CourseChecker.Check(cat, courses);
        Assert.Equal(
            [(CourseNoticeKind.코스없음, 2L), (CourseNoticeKind.코스없음, 6L), (CourseNoticeKind.세븐아님, 3L), (CourseNoticeKind.판매박사없음, 9L), (CourseNoticeKind.기사다름, 4L)],
            n.Select(x => (x.Kind, x.StoreId)));
        Assert.Equal("A", Assert.Single(n.Single(x => x.Kind == CourseNoticeKind.기사다름).Courses).Driver);
        Assert.Contains("코스에 없는 매장 2곳", CourseChecker.Summary(n));
    }

    [Fact]
    public void 다음_배송일은_내일부터_코스가_있는_요일()
    {
        var courses = new[] { new CourseEntry(1, "A", DayOfWeek.Monday, [1]), new CourseEntry(1, "A", DayOfWeek.Friday, [1]) };
        Assert.Equal(new DateOnly(2026, 12, 11), CourseChecker.NextDeliveryDate(new DateOnly(2026, 12, 8), courses));   // 화 → 금
        Assert.Equal(new DateOnly(2026, 12, 14), CourseChecker.NextDeliveryDate(new DateOnly(2026, 12, 11), courses));  // 금 → 월
        Assert.Equal(new DateOnly(2026, 12, 9), CourseChecker.NextDeliveryDate(new DateOnly(2026, 12, 8), []));          // 코스 없음 → 내일
    }

    [Fact]
    public void 긴급_매장_더하기()
    {
        var db = new SmileDatabase(Path.Combine(_root, "extra.db"));
        db.EnsureCreated();
        var repo = new OrderEntryRepository(db);
        var day = new DateOnly(2026, 12, 16);
        repo.AddExtraStore(day, 7, 30);           // 맨 뒤
        repo.AddExtraStore(day, 7, 10);           // 이미 코스에 있는 매장
        repo.AddExtraStore(day, 7, 31, 0);        // 맨 앞
        repo.AddExtraStore(day, 7, 30);           // 두 번 더해도 한 번
        repo.SaveCell(day, 7, 30, "바나나", new OrderEntryCell(2, 5, false, null));
        repo.SaveCell(day, 7, 10, "바나나", new OrderEntryCell(1, 1, false, null));

        var extras = repo.GetExtraStores(day);
        Assert.Equal([new ExtraStore(30, null), new ExtraStore(10, null), new ExtraStore(31, 0)], extras[7]);
        Assert.Empty(repo.GetExtraStores(day.AddDays(7)));   // 그 날짜에만

        var courses = OrderExtra.Apply([new CourseEntry(7, "A", DayOfWeek.Wednesday, [10, 11]), new CourseEntry(8, "B", DayOfWeek.Wednesday, [12])], extras);
        Assert.Equal([31L, 10L, 11L, 30L], courses[0].StoreIds);   // 자리대로, 겹치는 매장은 한 번만
        Assert.Equal([12L], courses[1].StoreIds);

        // 순서 바꾸기 : 30을 앞으로 한 칸 → 10, 30, 11 사이
        var full = OrderExtra.Move(courses[0].StoreIds, 30, -1);
        Assert.Equal([31L, 10L, 30L, 11L], full);
        Assert.Equal([31L, 10L, 30L, 11L], OrderExtra.Move(full, 31, -1));   // 맨 앞에서 더 앞으로는 그대로
        var pos = OrderExtra.Positions(full, [30, 31]);
        Assert.Equal([new ExtraStore(31, 0), new ExtraStore(30, 10)], pos);
        repo.SetExtraOrder(day, 7, pos);
        var again = OrderExtra.Apply(new CourseEntry(7, "A", DayOfWeek.Wednesday, [10, 11]), repo.GetExtraStores(day)[7]);
        Assert.Equal(full, again.StoreIds);   // 다시 열어도 같은 순서
        // 앞 매장이 코스에서 빠지면 맨 뒤로
        Assert.Equal([31L, 11L, 30L], OrderExtra.Apply(new CourseEntry(7, "A", DayOfWeek.Wednesday, [11]), pos).StoreIds);

        repo.RemoveExtraStore(day, 7, 30);
        Assert.Equal([31L], repo.GetExtraStores(day)[7].Select(e => e.StoreId));
        var e = repo.Get(day, 7);
        Assert.Equal(OrderEntryCell.Empty, e.Get(30, "바나나"));   // 뺀 매장의 숫자도 지움
        Assert.Equal(new OrderEntryCell(1, 1, false, null), e.Get(10, "바나나"));
    }
}
