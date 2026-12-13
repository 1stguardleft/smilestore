using SmileStore.Core.Course;
using SmileStore.Core.Portal;
using SmileStore.Core.Storage;
using Xunit;

namespace SmileStore.Tests;

/// <summary>
/// 세븐 포탈 직납 재고 현황(PPOD0130) 조회와 발주서 재고 채우기 (requirement 8.6, analysis 4.8).
/// 캡처 문서(document/파트너포탈/API/세븐일레븐_직납재고현황_API.md)의 요청·응답 모양으로 검증한다.
/// </summary>
public sealed class SevenStockTests : IDisposable
{
    private const char RS = SsvMessage.RS, US = SsvMessage.US, NUL = SsvMessage.NUL;
    private static readonly StockQuery Q = StockQuery.ForToday("52317", "외대미니점", new DateOnly(2026, 12, 11));
    private readonly string _root = Path.Combine(Path.GetTempPath(), "smilestock_" + Guid.NewGuid().ToString("N"));

    public SevenStockTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try { Directory.Delete(_root, true); } catch { }
    }

    private static string Response(params string[] rows) =>
        $"SSV:UTF-8{RS}ErrorCode:int=0{RS}Dataset:dsTab1{RS}" +
        $"_RowType_{US}strCd:string(32){US}strNm:string(32){US}itemCd:string(32){US}itemNm:string(32){US}basVal:bigdecimal(16){US}inVal:bigdecimal(16){US}salVal:bigdecimal(16){US}strStokVal:bigdecimal(16){RS}" +
        string.Concat(rows.Select(r => r + RS)) + RS;

    private static string Row(string str, string code, string name, string bas, string inn, string sal, string end) =>
        string.Join(US, "N", str, "외대미니점", code, name, bas, inn, sal, end);

    [Fact]
    public void 조회요청은_캡처한_화면요청과_같다()
    {
        var body = SevenStockApi.BuildRequest("WM123", Q).Serialize();
        var expected =
            $"SSV:utf-8{RS}WMONID=WM123{RS}authSeq=-999{RS}pvdtTreatYn=N{RS}Dataset:dsRetvCnd{RS}" +
            $"_RowType_{US}strtDt:STRING(256){US}endDt:STRING(256){US}strCd:STRING(256){US}strNm:STRING(256){US}itemCd:STRING(256){US}itemNm:STRING(256){US}colDvCd:STRING(256){US}calMM:STRING(256){RS}" +
            $"N{US}20261211{US}{NUL}{US}52317{US}외대미니점{US}{NUL}{US}{NUL}{US}0{US}202612{RS}{RS}";
        Assert.Equal(expected, body);
    }

    [Fact]
    public void 응답을_읽음_빈칸은_0_음수도_그대로()
    {
        var res = new SsvHttpResult(200, Response(
            Row("52317", "091530", "스마일)바나나3입", "2", "5", "4", "3"),
            Row("052317", "094804", "스마일)딸기(500g)", "", "1", "3", "-2")));
        var list = SevenStockApi.ParseResponse(res, Q);
        Assert.Equal(2, list.Items.Count);
        Assert.Equal(("091530", 2m, 5m, 4m, 3m), (list.Items[0].ItemCode, list.Items[0].Basic, list.Items[0].In, list.Items[0].Sales, list.Items[0].End));
        Assert.Equal((0m, -2m), (list.Items[1].Basic, list.Items[1].End));
    }

    [Fact]
    public void 다른_점포_행이나_오류코드나_dsTab1_없으면_거부()
    {
        Assert.Throws<SevenDataException>(() => SevenStockApi.ParseResponse(
            new SsvHttpResult(200, Response(Row("11111", "091530", "a", "0", "0", "0", "1"))), Q));
        Assert.Throws<SevenDataException>(() => SevenStockApi.ParseResponse(
            new SsvHttpResult(200, $"SSV:UTF-8{RS}ErrorCode:int=-1{RS}ErrorMsg:string=세션 만료{RS}"), Q));
        Assert.Throws<SevenDataException>(() => SevenStockApi.ParseResponse(
            new SsvHttpResult(200, $"SSV:UTF-8{RS}ErrorCode:int=0{RS}Dataset:dsMaster{RS}_RowType_{US}strCd:string(32){RS}{RS}"), Q));
        Assert.Throws<SevenSessionExpiredException>(() => SevenStockApi.ParseResponse(new SsvHttpResult(200, "<html>login</html>"), Q));
        Assert.Throws<SevenDataException>(() => SevenStockApi.ParseResponse(
            new SsvHttpResult(200, Response(Row("52317", "091530", "a", "0", "0", "0", "많음"))), Q));
    }

    private static readonly Dictionary<long, string> Barcodes = new()
    {
        [1] = "1171360100613", [2] = "1171360101535", [3] = "1171360101559", [4] = "1171360101559", [5] = "9999999999999",
    };

    private static readonly Dictionary<string, PortalItem> Portal = new()
    {
        ["1171360100613"] = new("1171360100613", "091530", "스마일)바나나3입", 2190),
        ["1171360101535"] = new("1171360101535", "094804", "스마일)딸기(500g)", 12000),
        ["1171360101559"] = new("1171360101559", "094806", "스마일)야채/과일_13", 5150),
        ["1171360100040"] = new("1171360100040", "090660", "스마일)사과2입", 5550),
    };

    [Fact]
    public void 품목_짝짓기_연결없음_바코드없음_포탈없음_겹침은_빠짐()
    {
        var items = new List<OrderItem>
        {
            new("바나나", true, 1), new("딸기", true, 2), new("샤인", true, 3), new("샤인2", true, 4),
            new("모름", true, 5), new("감", true, 6), new("메모", true, null), new("안씀", false, 1),
        };
        var links = OrderStockFill.Link(items, Barcodes, Portal);
        Assert.Equal(7, links.Count);
        Assert.Equal("091530", links.Single(l => l.ItemName == "바나나").ItemCode);
        Assert.Equal("094804", links.Single(l => l.ItemName == "딸기").ItemCode);
        Assert.Null(links.Single(l => l.ItemName == "샤인").ItemCode);     // 같은 포탈 상품 두 품목
        Assert.Null(links.Single(l => l.ItemName == "샤인2").ItemCode);
        Assert.Contains("포탈 상품 목록", links.Single(l => l.ItemName == "모름").Reason);
        Assert.Contains("바코드", links.Single(l => l.ItemName == "감").Reason);
        Assert.Contains("연결", links.Single(l => l.ItemName == "메모").Reason);
    }

    [Fact]
    public void 같은_포탈상품이면_최근_팔린_품목_하나에만_재고()
    {
        var items = new List<OrderItem> { new("샤인", true, 3), new("청포도", true, 4) };
        var links = OrderStockFill.Link(items, Barcodes, Portal, id => id == 3);
        Assert.Equal("094806", links.Single(l => l.ItemName == "샤인").ItemCode);
        Assert.Null(links.Single(l => l.ItemName == "청포도").ItemCode);
        // 둘 다 최근 팔렸거나 둘 다 안 팔렸으면 둘 다 비움
        Assert.All(OrderStockFill.Link(items, Barcodes, Portal, _ => true), l => Assert.Null(l.ItemCode));
        Assert.All(OrderStockFill.Link(items, Barcodes, Portal, _ => false), l => Assert.Null(l.ItemCode));
    }

    [Fact]
    public void 재고_채우기_기말재고_없으면0_음수는_0으로_알림_직접적은값은_그대로()
    {
        var links = OrderStockFill.Link(
            [new("바나나", true, 1), new("딸기", true, 2), new("사과", true, 7)],
            new Dictionary<long, string>(Barcodes) { [7] = "1171360100040" }, Portal);
        var entry = new OrderEntrySheet();
        entry.Set(10, "사과", new OrderEntryCell(5, null, false, null));             // 사람이 적은 재고
        entry.Set(11, "바나나", new OrderEntryCell(9, 4, true, null) { StockAuto = true });   // 지난번 자동 값

        StockList L(string code, params StockItem[] items) => new(StockQuery.ForToday(code, "x", new DateOnly(2026, 12, 11)), items);
        StockItem S(string code, decimal end) => new(code, "x", 0, 0, 0, 0, 0, 0, 0, end);
        var stocks = new Dictionary<long, StockList>
        {
            [10] = L("100", S("091530", 3), S("094804", -2), S("090660", 7)),
            [11] = L("101", S("091530", 1)),
            // 12 : 조회 못 한 매장 → 건드리지 않음
        };

        var r = OrderStockFill.Fill(entry, [10, 11, 12], links, stocks);
        var ch = r.Changes.ToDictionary(c => (c.StoreId, c.Item), c => c.Cell);
        Assert.Equal(new OrderEntryCell(3, null, false, null) { StockAuto = true }, ch[(10, "바나나")]);
        Assert.Equal(new OrderEntryCell(0, null, false, null) { StockAuto = true }, ch[(10, "딸기")]);   // 음수는 0으로 채우고 알림
        Assert.Single(r.Odd); Assert.Equal((10L, "딸기", -2m), r.Odd[0]);
        Assert.False(ch.ContainsKey((10, "사과")));                                  // 직접 적은 값
        Assert.Equal(new OrderEntryCell(1, 4, true, null) { StockAuto = true }, ch[(11, "바나나")]);
        Assert.Equal(new OrderEntryCell(0, null, false, null) { StockAuto = true }, ch[(11, "딸기")]);   // 행 없음 = 0
        Assert.Equal(0, ch[(11, "사과")].Stock);
        Assert.DoesNotContain(ch.Keys, k => k.StoreId == 12);
        Assert.Equal((5, 1, 2), (r.Filled, r.Kept, r.Zero));
    }

    [Fact]
    public void 기초재고가_음수면_0으로_보고_다시_계산()
    {
        var links = OrderStockFill.Link([new("바나나", true, 1), new("딸기", true, 2), new("사과", true, 7)],
            new Dictionary<long, string>(Barcodes) { [7] = "1171360100040" }, Portal);
        var entry = new OrderEntrySheet();
        entry.Set(10, "사과", new OrderEntryCell(5, null, false, null));             // 사람이 적은 재고
        // 기초, 매입, 판매, 점입, 점출, 반품, 조정, 기말
        var stocks = new Dictionary<long, StockList>
        {
            [10] = new(StockQuery.ForToday("100", "x", new DateOnly(2026, 12, 13)),
            [
                new("091530", "x", -8, 3, 2, 0, 0, 0, 0, -7),   // 지난달 −8 → 0 + 3 − 2 = 1
                new("094804", "x", -1, 0, 1, 0, 0, 0, 0, -2),   // 0으로 봐도 −1 → 0으로 채우고 알림
                new("090660", "x", -3, 0, 0, 0, 0, 0, 0, -3),   // 직접 적은 칸 : 그대로지만 알림
            ]),
        };
        var r = OrderStockFill.Fill(entry, [10], links, stocks);
        var ch = r.Changes.ToDictionary(c => (c.StoreId, c.Item), c => c.Cell);
        Assert.Equal(1, ch[(10, "바나나")].Stock);
        Assert.Equal(0, ch[(10, "딸기")].Stock);
        Assert.Equal((10L, "딸기", -1m), Assert.Single(r.Odd));
        Assert.False(ch.ContainsKey((10, "사과")));
        Assert.Equal([(10L, "바나나", -8m), (10L, "딸기", -1m), (10L, "사과", -3m)], r.BasicZeroed);
        Assert.Equal(1m, OrderStockFill.EndWithBasicZero(new("x", "x", 2, 0, 0, 0, 0, 0, -1, 1)));   // 기초가 양수면 그대로
    }

    [Fact]
    public void 자동_재고_표시가_저장됨()
    {
        var db = new SmileDatabase(Path.Combine(_root, "app.db"));
        db.EnsureCreated();
        var repo = new OrderEntryRepository(db);
        var date = new DateOnly(2026, 12, 14);
        repo.SaveCells(date, 1L, [(10L, "바나나", new OrderEntryCell(3, null, false, null) { StockAuto = true })]);
        repo.SaveCell(date, 1L, 10, "딸기", new OrderEntryCell(2, null, false, null));
        var e = repo.Get(date, 1L);
        Assert.True(e.Get(10, "바나나").StockAuto);
        Assert.False(e.Get(10, "딸기").StockAuto);
    }
}
