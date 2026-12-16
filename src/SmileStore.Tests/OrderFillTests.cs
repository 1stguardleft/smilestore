using ClosedXML.Excel;
using SmileStore.Core.Course;
using SmileStore.Core.Excel;
using SmileStore.Core.Storage;
using Xunit;

namespace SmileStore.Tests;

/// <summary>발주서 작성 (requirement 8.6) : 출고 자동 채우기 기준, 저장, 발주서에 찍히는 값.</summary>
public sealed class OrderFillTests : IDisposable
{
    private readonly string _root;

    public OrderFillTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "smilefill_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_root);
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch { }
    }

    [Fact]
    public void 출고량산정_목표재고_그대로_올림_내림()
    {
        var rule = new TargetRule();   // 다 팔리면 +10%(적어도 1개), 30% 넘게 남으면 넘은 만큼 내림
        // 지난주 목표 = 지난주 재고 5 + 지난주 출고 15 = 20
        var h = new OutHistory(Out1: 15, Stock1: 5);

        // 조금 남음(재고 4 + 반품 1 = 5, 기준 6 이하) → 목표 그대로 20, 출고 20 − 4 = 16
        Assert.Equal(new OutEstimate(16, OutBasis.Keep, 20), OrderFill.EstimateOut(4, 1, h, rule));
        // 반품도 남은 양 : 재고 0 + 반품 3 → 그대로, 출고 20
        Assert.Equal(new OutEstimate(20, OutBasis.Keep, 20), OrderFill.EstimateOut(0, 3, h, rule));

        // 다 팔림 → 20 + 2 = 22. 재고·반품 빈칸은 0 (2026-12-15)
        Assert.Equal(new OutEstimate(22, OutBasis.Raise, 22), OrderFill.EstimateOut(0, 0, h, rule));
        Assert.Equal(new OutEstimate(22, OutBasis.Raise, 22), OrderFill.EstimateOut(null, null, h, rule));
        // 목표가 작아도 적어도 1개 올림 : 3 → 4,  반올림 : 15 × 10% = 1.5 → 2
        Assert.Equal(new OutEstimate(4, OutBasis.Raise, 4), OrderFill.EstimateOut(0, 0, new OutHistory(3, 0), rule));
        Assert.Equal(17, OrderFill.EstimateOut(null, null, new OutHistory(15, null), rule).Target);

        // 많이 남음(재고 10 + 반품 2 = 12, 기준 6) → 6 넘은 만큼 내려 14, 출고 14 − 10 = 4
        Assert.Equal(new OutEstimate(4, OutBasis.Lower, 14), OrderFill.EstimateOut(10, 2, h, rule));
        // 거의 안 팔림(남은 양 20) → 목표 20 − 14 = 6, 재고 20이 더 많아 출고 없음
        Assert.Equal(new OutEstimate(null, OutBasis.Lower, 6), OrderFill.EstimateOut(20, 0, h, rule));

        // 규칙 바꾸기 : 다 팔리면 +20%, 50% 넘게 남을 때만 내림
        var r2 = new TargetRule(20, 50);
        Assert.Equal(new OutEstimate(24, OutBasis.Raise, 24), OrderFill.EstimateOut(0, 0, h, r2));
        Assert.Equal(new OutEstimate(10, OutBasis.Keep, 20), OrderFill.EstimateOut(10, 0, h, r2));

        // 최소 목표재고 : 목표가 그보다 작아지지 않음
        Assert.Equal(new OutEstimate(21, OutBasis.Keep, 25), OrderFill.EstimateOut(4, 1, h, rule with { MinTarget = 25 }));
        Assert.Equal(new OutEstimate(4, OutBasis.Lower, 14), OrderFill.EstimateOut(10, 2, h, rule with { MinTarget = 10 }));

        // 지난주 재고 빈칸은 0 : 목표 = 지난주 출고. 배송이 0이어도 재고가 있었으면 계산
        Assert.Equal(new OutEstimate(17, OutBasis.Raise, 17), OrderFill.EstimateOut(0, 0, h with { Stock1 = null }, rule));
        Assert.Equal(new OutEstimate(5, OutBasis.Keep, 6), OrderFill.EstimateOut(1, null, new OutHistory(0, 6), rule));

        // 지난 배송을 모르거나, 지난주 목표가 0(다루지 않는 품목)이면 최소 목표재고가 있어도 비움
        Assert.Equal(new OutEstimate(null, OutBasis.None, 0), OrderFill.EstimateOut(5, null, new OutHistory(null, 4), rule));
        Assert.Equal(new OutEstimate(null, OutBasis.None, 0), OrderFill.EstimateOut(null, null, new OutHistory(0, null), rule with { MinTarget = 5 }));
    }

    [Fact]
    public void 목표재고_규칙은_설정에서_읽고_없으면_기본값()
    {
        var db = new SmileDatabase(Path.Combine(_root, "rule.db"));
        db.EnsureCreated();
        var s = new SettingsRepository(db);
        Assert.Equal(new TargetRule(10, 30, 0), OrderFill.ReadTargetRule(s));
        s.Set(SettingsRepository.KeyOrderRaisePct, "20");
        s.Set(SettingsRepository.KeyOrderLeftPct, "500");   // 범위를 넘으면 100으로
        s.Set(SettingsRepository.KeyOrderSafetyStock, "3");
        Assert.Equal(new TargetRule(20, 100, 3), OrderFill.ReadTargetRule(s));
    }

    [Fact]
    public void 지난배송_재고는_코스와_상관없이_매장으로_찾는다()
    {
        var db = new SmileDatabase(Path.Combine(_root, "h.db"));
        db.EnsureCreated();
        var repo = new OrderEntryRepository(db);
        var d = new DateOnly(2026, 12, 7);
        repo.SaveCell(d, 1L, 1, "바나나", new OrderEntryCell(8, 15, true, 2));
        repo.SaveCell(d, 1L, 2, "바나나", new OrderEntryCell(3, null, false, null));
        var got = repo.GetCells([(d, 1L), (d.AddDays(-7), 1L)]);
        Assert.Single(got);
        Assert.Equal(8, got[(d, 1L, "바나나")].Stock);
        Assert.Equal(2, got[(d, 1L, "바나나")].Return);
    }

    [Fact]
    public void 모두_지우기는_그_날짜만_지우고_메모는_남김()
    {
        var db = new SmileDatabase(Path.Combine(_root, "c.db"));
        db.EnsureCreated();
        var repo = new OrderEntryRepository(db);
        var d = new DateOnly(2026, 12, 14);
        repo.SaveCell(d, 1L, 1, "바나나", new OrderEntryCell(8, 15, true, 2));
        repo.SaveCell(d, 1L, 2, "바나나", new OrderEntryCell(3, null, false, null));
        repo.SaveCell(d, 2L, 3, "바나나", new OrderEntryCell(null, 4, false, null));
        repo.SaveCell(d.AddDays(-7), 1L, 1, "바나나", new OrderEntryCell(5, 10, false, null));
        repo.SaveMemo(d, 1L, 1, "문 앞");
        Assert.Equal(new Dictionary<long, int> { [1] = 2, [2] = 1 }, repo.CountCells(d));

        Assert.Equal(2, repo.ClearCells(d, 1L));                // 이 코스만
        Assert.Empty(repo.Get(d, 1L).Cells);
        Assert.Equal("문 앞", repo.Get(d, 1L).Memo(1));
        Assert.Single(repo.Get(d, 2L).Cells);

        Assert.Equal(1, repo.ClearCells(d));                    // 이 날짜 모든 코스
        Assert.Empty(repo.CountCells(d));
        Assert.Single(repo.Get(d.AddDays(-7), 1L).Cells);       // 다른 날짜는 그대로
    }

    [Fact]
    public void 출고_지우기는_출고만_비우고_재고_반품_메모는_남김()
    {
        var db = new SmileDatabase(Path.Combine(_root, "o.db"));
        db.EnsureCreated();
        var repo = new OrderEntryRepository(db);
        var d = new DateOnly(2026, 12, 16);
        repo.SaveCell(d, 1L, 1, "바나나", new OrderEntryCell(8, 15, true, 2));      // 자동 출고
        repo.SaveCell(d, 1L, 2, "바나나", new OrderEntryCell(null, 6, false, null)); // 직접 적은 출고만 있는 칸
        repo.SaveCell(d, 1L, 3, "바나나", new OrderEntryCell(3, null, false, null)); // 출고 없음
        repo.SaveCell(d, 2L, 4, "바나나", new OrderEntryCell(1, 4, false, null));
        repo.SaveCell(d.AddDays(-7), 1L, 1, "바나나", new OrderEntryCell(5, 10, false, null));
        repo.SaveMemo(d, 1L, 1, "문 앞");
        Assert.Equal(new Dictionary<long, int> { [1] = 2, [2] = 1 }, repo.CountOuts(d));

        Assert.Equal(2, repo.ClearOuts(d, 1L));                 // 이 코스만
        var mine = repo.Get(d, 1L);
        Assert.Equal(new OrderEntryCell(8, null, false, 2), mine.Get(1, "바나나"));   // 재고·반품은 남음
        Assert.Equal(new OrderEntryCell(3, null, false, null), mine.Get(3, "바나나"));
        Assert.Equal(2, mine.Cells.Count);                      // 출고만 있던 칸은 줄이 없어짐
        Assert.Equal("문 앞", mine.Memo(1));
        Assert.Equal(4, repo.Get(d, 2L).Get(4, "바나나").Out);   // 다른 코스는 그대로

        Assert.Equal(1, repo.ClearOuts(d));                     // 이 날짜 모든 코스
        Assert.Empty(repo.CountOuts(d));
        Assert.Equal(1, repo.Get(d, 2L).Get(4, "바나나").Stock);
        Assert.Equal(10, repo.Get(d.AddDays(-7), 1L).Get(1, "바나나").Out);   // 다른 날짜는 그대로
    }

    [Fact]
    public void 출고채우기_기준은_매장마다_지난_같은요일_가장최근날()
    {
        var date = new DateOnly(2026, 12, 14);   // 월요일
        var slips = new[]
        {
            new DeliverySlip(1, 10, new DateOnly(2026, 11, 30), "기사"),   // 월 (2주 전)
            new DeliverySlip(2, 10, new DateOnly(2026, 12, 7), "기사"),    // 월 (지난주) ← 기준
            new DeliverySlip(3, 10, new DateOnly(2026, 12, 7), "기사"),    // 같은 날 두 번째 전표도 포함
            new DeliverySlip(4, 10, new DateOnly(2026, 12, 10), "기사"),   // 목 : 요일 다름
            new DeliverySlip(5, 20, new DateOnly(2026, 12, 14), "기사"),   // 당일 : 앞이 아님
            new DeliverySlip(6, 30, new DateOnly(2026, 11, 23), "기사"),   // 다른 매장 월
            new DeliverySlip(7, 99, new DateOnly(2026, 12, 7), "기사"),    // 코스에 없는 매장
        };
        var r = OrderFill.LastSameWeekdaySlips(slips, [10, 20, 30], date);
        Assert.Equal([2L, 3L], r[10]);
        Assert.False(r.ContainsKey(20));
        Assert.Equal([6L], r[30]);
        Assert.False(r.ContainsKey(99));
    }

    [Fact]
    public void 긴급매장은_원래_요일_지난주_지지난주_전표()
    {
        var date = new DateOnly(2026, 12, 17);   // 목요일 긴급
        var courses = new List<CourseEntry>
        {
            new(1, "가", DayOfWeek.Monday, [10, 20]),
            new(2, "나", DayOfWeek.Friday, [20]),
        };
        var home = OrderFill.HomeDays(courses);
        Assert.Equal([DayOfWeek.Monday, DayOfWeek.Friday], home[20].OrderBy(d => d));
        var slips = new[]
        {
            new DeliverySlip(1, 10, new DateOnly(2026, 12, 14), "가"),   // 월 (이번 주, 긴급 날 앞)
            new DeliverySlip(2, 10, new DateOnly(2026, 12, 10), "가"),   // 목 : 원래 요일 아님
            new DeliverySlip(3, 10, new DateOnly(2026, 12, 7), "가"),    // 월
            new DeliverySlip(4, 10, new DateOnly(2026, 11, 30), "가"),   // 월 : 14일 넘음
            new DeliverySlip(5, 20, new DateOnly(2026, 12, 11), "나"),   // 금
            new DeliverySlip(6, 20, new DateOnly(2026, 12, 17), "나"),   // 그날 : 빠짐
            new DeliverySlip(7, 30, new DateOnly(2026, 12, 9), "다"),    // 코스 없는 매장 : 요일 상관없이
            new DeliverySlip(8, 40, new DateOnly(2026, 11, 1), "다"),    // 너무 옛날
        };
        var r = OrderFill.RecentHomeWeekdaySlips(slips, [10, 20, 30, 40], date, home);
        Assert.Equal([new DateOnly(2026, 12, 14), new DateOnly(2026, 12, 7)], r[10].Select(d => d.Date));
        Assert.Equal([1L], r[10][0].Slips);
        Assert.Equal(new DateOnly(2026, 12, 11), r[20][0].Date);
        Assert.Equal([7L], r[30][0].Slips);
        Assert.False(r.ContainsKey(40));
    }

    [Fact]
    public void 발주서_작성_상태()
    {
        string[] items = ["바나나", "사과"];
        long[] stores = [1, 2, 3];
        Assert.Equal(OrderFillState.Empty, OrderFillProgress.Of(null, stores, items).State);

        var e = new OrderEntrySheet();
        e.Set(9, "바나나", new OrderEntryCell(3, 5, false, null));       // 코스 밖 매장은 안 셈
        e.Set(1, "감귤", new OrderEntryCell(3, 5, false, null));         // 쓰지 않는 품목도 안 셈
        Assert.Equal(OrderFillState.Empty, OrderFillProgress.Of(e, stores, items).State);

        e.Set(1, "바나나", new OrderEntryCell(0, 0, false, null));
        e.Set(2, "사과", new OrderEntryCell(4, null, false, 0));
        var p = OrderFillProgress.Of(e, stores, items);
        Assert.Equal((OrderFillState.AllZero, 0, 3, 2), (p.State, p.OutStores, p.Stores, p.Cells));

        e.Set(2, "바나나", new OrderEntryCell(null, 2, true, null));
        p = OrderFillProgress.Of(e, stores, items);
        Assert.Equal((OrderFillState.Written, 1), (p.State, p.OutStores));
    }

    [Fact]
    public void 메모칸_반품을_앞에_매장메모를_뒤에()
    {
        Assert.Equal("반품 : 바나나 2, 방울 1 / 문 앞에 두기",
            OrderFill.PrintMemo([("바나나", 2), ("사과", 0), ("방울", 1)], " 문 앞에 두기 "));
        Assert.Equal("반품 : 사과 3", OrderFill.PrintMemo([("사과", 3)], ""));
        Assert.Equal("전달", OrderFill.PrintMemo([], "전달"));
        Assert.Equal("", OrderFill.PrintMemo([("사과", 0)], " "));
    }

    [Fact]
    public void 수량_입력_검사()
    {
        Assert.True(OrderFill.TryParseQty("", out var a)); Assert.Null(a);
        Assert.True(OrderFill.TryParseQty(" 12 ", out var b)); Assert.Equal(12, b);
        Assert.False(OrderFill.TryParseQty("-1", out _));
        Assert.False(OrderFill.TryParseQty("1.5", out _));
        Assert.False(OrderFill.TryParseQty("가", out _));
        Assert.False(OrderFill.TryParseQty("10000", out _));
    }

    [Fact]
    public void 저장하고_다시읽기_빈칸은_지움()
    {
        var db = new SmileDatabase(Path.Combine(_root, "app.db"));
        db.EnsureCreated();
        var repo = new OrderEntryRepository(db);
        var date = new DateOnly(2026, 12, 14);

        repo.SaveCell(date, 1L, 10, "바나나", new OrderEntryCell(3, 5, true, null));
        repo.SaveCells(date, 1L, [(11L, "사과", new OrderEntryCell(null, 2, false, 1))]);
        repo.SaveMemo(date, 1L, 10, " 전달 ");
        repo.SaveCell(date, 2L, 10, "바나나", new OrderEntryCell(9, null, false, null));   // 다른 코스

        var e = repo.Get(date, 1L);
        Assert.Equal(new OrderEntryCell(3, 5, true, null), e.Get(10, "바나나"));
        Assert.Equal(new OrderEntryCell(null, 2, false, 1), e.Get(11, "사과"));
        Assert.Equal("전달", e.Memo(10));
        Assert.True(e.HasStock(10)); Assert.False(e.HasStock(11));
        Assert.True(e.HasReturn(11));
        Assert.Equal(2, e.Cells.Count);

        repo.SaveCell(date, 1L, 10, "바나나", OrderEntryCell.Empty);
        repo.SaveMemo(date, 1L, 10, "");
        e = repo.Get(date, 1L);
        Assert.Equal(OrderEntryCell.Empty, e.Get(10, "바나나"));
        Assert.Equal("", e.Memo(10));
        Assert.Empty(repo.Get(date.AddDays(7), 1L).Cells);
    }

    [Fact]
    public void 발주서에_재고_출고_메모가_찍힘()
    {
        var source = new CourseSource(
            [new PanStore(10, "가게 100", "100", "가게", "기사A", "세븐일레븐", "02-1", ""),
             new PanStore(11, "나게 101", "101", "나게", "기사A", "세븐일레븐", "", "")],
            [new PanDriver(1, "기사A")], [], [], new DateOnly(2026, 10, 1), new DateOnly(2026, 12, 13));
        var catalog = new CourseCatalog(source, new Dictionary<long, string>());
        var course = new CourseEntry(1, "기사A", DayOfWeek.Monday, [10, 11]);
        var items = new List<OrderItem> { new("바나나", true, 1), new("감", false, 2), new("사과", true, 3) };
        var entry = new OrderEntrySheet();
        entry.Set(10, "바나나", new OrderEntryCell(2, 6, true, null));
        entry.Set(10, "사과", new OrderEntryCell(null, 3, false, 1));
        entry.Memos[11] = "전달";

        var sheet = catalog.BuildSheet(course, new DateOnly(2026, 12, 14), items, entry);
        Assert.Equal(["바나나", "사과"], sheet.Items);
        Assert.Equal(["2", ""], sheet.Stores[0].Stock);
        Assert.Equal(["6", "3"], sheet.Stores[0].Out);
        Assert.Equal(["", "1"], sheet.Stores[0].Return);              // 반품은 반품 열에 (2026-12-13)
        Assert.Equal("", sheet.Stores[0].Memo);
        Assert.Equal(["", ""], sheet.Stores[1].Out);
        Assert.Equal("전달", sheet.Stores[1].Memo);

        var path = OrderSheetExcelWriter.PathFor(_root, sheet);
        OrderSheetExcelWriter.Save(sheet, path);
        using var wb = new XLWorkbook(path);
        var ws = wb.Worksheet(1);
        // 블록 1 : 5행부터 품목, A~D = 매장1(품목·재고·반품·출고), 21행 메모
        Assert.Equal("바나나", ws.Cell("A5").GetString());
        Assert.Equal(2, ws.Cell("B5").GetValue<int>());
        Assert.Equal(6, ws.Cell("D5").GetValue<int>());
        Assert.True(ws.Cell("B6").IsEmpty());
        Assert.Equal(3, ws.Cell("D6").GetValue<int>());
        Assert.True(ws.Cell("C5").IsEmpty());
        Assert.Equal(1, ws.Cell("C6").GetValue<int>());              // 반품
        // 재고·반품·출고 숫자 모두 굵게 (2026-12-15 사용자 요청)
        Assert.True(ws.Cell("B5").Style.Font.Bold);                  // 재고
        Assert.True(ws.Cell("C6").Style.Font.Bold);                  // 반품
        Assert.True(ws.Cell("D5").Style.Font.Bold);                  // 출고
        Assert.True(ws.Cell("A21").IsEmpty());
        Assert.Equal("전달", ws.Cell("E21").GetString());
        Assert.True(ws.Cell("F5").IsEmpty());
    }
}
