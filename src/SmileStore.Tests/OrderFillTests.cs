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
    public void 출고량산정_1단계_지난주_전전주_판매량_평균()
    {
        // 전전주 판매 = 10 + 20 - 8 - 2 = 20, 지난주 판매 = 8 + 15 - 5 - 1 = 17, 평균 18.5
        // 출고 = 18.5 + 안전재고 2 - 오늘 재고 5 = 15.5 → 16
        var h = new OutHistory(Out1: 15, Stock1: 8, Return1: 2, Out2: 20, Stock2: 10);
        var e = OrderFill.EstimateOut(stockNow: 5, returnNow: 1, h, safetyStock: 2);
        Assert.Equal(16, e.Qty);
        Assert.Equal(OutBasis.TwoWeeks, e.Basis);

        // 전전주를 모르면 지난주 판매량만 : 17 + 0 - 5 = 12
        e = OrderFill.EstimateOut(5, 1, h with { Out2 = null, Stock2 = null }, 0);
        Assert.Equal(12, e.Qty);
        Assert.Equal(OutBasis.OneWeek, e.Basis);

        // 재고 빈칸은 0으로 (2026-12-15) : 오늘 빈칸 → 전전주 20, 지난주 8 + 15 - 0 - 0 = 23, 평균 21.5 + 2 - 0 = 23.5 → 24
        Assert.Equal(new OutEstimate(24, OutBasis.TwoWeeks), OrderFill.EstimateOut(null, null, h, 2));
        // 지난주 빈칸 → 지난주 판매 0 + 15 - 5 - 1 = 9, 전전주 10 + 20 - 0 - 2 = 28, 평균 18.5 + 2 - 5 = 15.5 → 16
        Assert.Equal(new OutEstimate(16, OutBasis.TwoWeeks), OrderFill.EstimateOut(5, 1, h with { Stock1 = null }, 2));
        // 전전주 재고 빈칸 → 0 + 20 - 8 - 2 = 10, 지난주 17, 평균 13.5 - 5 = 8.5 → 9
        Assert.Equal(9, OrderFill.EstimateOut(5, 1, h with { Stock2 = null }, 0).Qty);

        // 지난주·전전주 배송이 없고 판매도 없는 품목(매장이 안 다룸)은 안전재고가 있어도 비움
        Assert.Null(OrderFill.EstimateOut(null, null, new OutHistory(0, null, null, 0, null), 3).Qty);
        // 배송은 없어도 재고가 팔렸으면 계산 : 지난주 판매 4 - 1 = 3, 평균 3 + 2 - 1 = 4
        Assert.Equal(4, OrderFill.EstimateOut(1, null, new OutHistory(0, 4, null, null, null), 2).Qty);

        // 지난 배송이 없으면 못 구함, 계산이 0 이하면 비움
        Assert.Equal(new OutEstimate(null, OutBasis.None), OrderFill.EstimateOut(5, null, new OutHistory(null, null, null, null, null), 0));
        Assert.Null(OrderFill.EstimateOut(30, 0, h, 0).Qty);
    }

    [Fact]
    public void 출고량산정_최근3주_같은비율과_가중평균()
    {
        // 판매량 : 지난주 8+15−5−1 = 17, 전전주 10+20−8−2 = 20, 3주 전 6+12−10−1 = 7
        var h = new OutHistory(Out1: 15, Stock1: 8, Return1: 2, Out2: 20, Stock2: 10, Return2: 1, Out3: 12, Stock3: 6);
        // 같은 비율 : (17+20+7)/3 = 14.67 + 안전 2 − 오늘 5 = 11.67 → 12
        Assert.Equal(new OutEstimate(12, OutBasis.ThreeWeeks), OrderFill.EstimateOut(5, 1, h, 2));
        // 가중 50:30:20 : 8.5+6+1.4 = 15.9 + 2 − 5 = 12.9 → 13
        Assert.Equal(new OutEstimate(13, OutBasis.ThreeWeeks), OrderFill.EstimateOut(5, 1, h, 2, OutAverage.Weighted));

        // 3주 전 배송이 없으면 2주 : 같은 비율 18.5 − 3 = 15.5 → 16, 가중 70:30 17.9 − 3 = 14.9 → 15
        var two = h with { Out3 = null, Stock3 = null };
        Assert.Equal(new OutEstimate(16, OutBasis.TwoWeeks), OrderFill.EstimateOut(5, 1, two, 2));
        Assert.Equal(new OutEstimate(15, OutBasis.TwoWeeks), OrderFill.EstimateOut(5, 1, two, 2, OutAverage.Weighted));

        // 전전주 배송이 없으면 3주 전이 있어도 지난주만 : 17 + 2 − 5 = 14 (어느 방식이든 같음)
        var one = h with { Out2 = null };
        Assert.Equal(new OutEstimate(14, OutBasis.OneWeek), OrderFill.EstimateOut(5, 1, one, 2));
        Assert.Equal(new OutEstimate(14, OutBasis.OneWeek), OrderFill.EstimateOut(5, 1, one, 2, OutAverage.Weighted));

        // 3주 전 재고·전전주 반품 빈칸은 0 : 3주 전 판매량 0+12−10−0 = 2 → (17+20+2)/3 = 13 + 2 − 5 = 10
        Assert.Equal(10, OrderFill.EstimateOut(5, 1, h with { Stock3 = null, Return2 = null }, 2).Qty);

        // 세 주 모두 배송 0이고 판매량도 0이면(다루지 않는 품목) 비움
        Assert.Null(OrderFill.EstimateOut(null, null, new OutHistory(0, null, null, 0, null, null, 0, null), 3).Qty);

        // 비율은 합이 1, 최근 주부터
        foreach (var m in new[] { OutAverage.Equal, OutAverage.Weighted })
            for (int n = 1; n <= 3; n++) Assert.Equal(1m, Math.Round(OrderFill.Weights(m, n).Sum(), 6));
        Assert.Equal("50 : 30 : 20", OrderFill.WeightsText(OutAverage.Weighted, 3));
        Assert.Equal(OutAverage.Weighted, OrderFill.ParseAverage("weighted"));
        Assert.Equal(OutAverage.Equal, OrderFill.ParseAverage(null));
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
