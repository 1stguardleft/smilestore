using Microsoft.Data.Sqlite;
using SmileStore.Core.Firebird;
using SmileStore.Core.Portal;
using SmileStore.Core.Storage;
using Xunit;

namespace SmileStore.Tests;

/// <summary>
/// 세븐 포탈 입고 입력 계획(미리 보기) (requirement 5.8, plan 10-2).
/// 예시는 2026-12-11 실제 확인한 명동점 12/7 (판매박사 3품목 = 포탈 49개 157,350원).
/// </summary>
public sealed class WarhInputPlannerTests : IDisposable
{
    private static readonly DateOnly D = new(2026, 12, 7);
    private const string Banana = "1171360100613", Tomato10 = "1171360100700", Berry = "1171360101535", Grape13 = "1171360100800";

    private readonly string _root = Path.Combine(Path.GetTempPath(), "smilestore_" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        try { Directory.Delete(_root, recursive: true); } catch { }
    }

    private static WarhItem P(int row, string barcode, string name, int cost, int qty = 0) =>
        new(row, barcode, "09" + row.ToString("0000"), name, qty, cost, cost + 500);

    private static WarhList Portal(params WarhItem[] items) =>
        new(new WarhQuery("64397", "New Wave 명동점", D, new(2026, 12, 1), new(2026, 12, 11)), items, new SsvDataset("dsMaster"));

    private static readonly WarhItem[] Standard =
    [
        P(0, Banana, "스마일)바나나3입", 2190),
        P(1, Tomato10, "스마일)야채/과일_10", 4350),
        P(2, Berry, "스마일)딸기(500g)", 12000),
        P(3, Grape13, "스마일)야채/과일_13", 5150),
    ];

    private static PanStoreDayItems Pan(params PanSlipLine[] lines) =>
        new("64397", "New Wave 명동점", D, 1, lines.Sum(l => l.Amount), lines);

    private static PanSlipLine L(long product, string name, decimal qty, decimal price) => new(967796, product, name, qty, price, qty * price);

    private static readonly Dictionary<long, string> Barcodes = new()
    {
        [502114] = Banana, [502486] = Tomato10, [502498] = Berry, [502442] = Grape13, [502479] = Grape13,
    };

    [Fact]
    public void 명동점_12월7일_판매박사_품목대로_넣을_계획()
    {
        var pan = Pan(L(502114, "바나나 3입", 40, 2190), L(502486, "야채/과일_10(방울토마토)", 5, 4350), L(502498, "스마일)딸기(500g)", 4, 12000));
        var plan = WarhInputPlanner.Build(pan, Barcodes, Portal(Standard));

        Assert.True(plan.CanSave, string.Join(" / ", plan.Blockers));
        Assert.Empty(plan.Warnings);
        Assert.Equal(157350, plan.PanTotal);
        Assert.Equal(157350, plan.PortalTotal);
        var changes = plan.Changes.OrderBy(c => c.RowIndex).ToList();
        Assert.Equal([(0, 40), (1, 5), (2, 4)], changes.Select(c => (c.RowIndex, c.NewQty)));
        Assert.All(changes, c => Assert.Equal(0, c.OldQty));
    }

    [Fact]
    public void 같은_바코드의_판매박사_상품은_수량을_합침()
    {
        var pan = Pan(L(502442, "야채/과일_13(청포도)", 3, 5150), L(502479, "야채/과일_13(샤인머스캣)", 2, 5150));
        var plan = WarhInputPlanner.Build(pan, Barcodes, Portal(Standard));
        Assert.True(plan.CanSave);
        var c = Assert.Single(plan.Changes);
        Assert.Equal((3, 5), (c.RowIndex, c.NewQty));
        Assert.Equal(2, plan.Lines.Single().PanNames.Count);
    }

    [Fact]
    public void 같은_상품이_여러_줄이면_합침()
    {
        var pan = Pan(L(502114, "바나나 3입", 10, 2190), L(502114, "바나나 3입", 5, 2190));
        var c = Assert.Single(WarhInputPlanner.Build(pan, Barcodes, Portal(Standard)).Changes);
        Assert.Equal(15, c.NewQty);
    }

    [Fact]
    public void 바코드_없는_상품이_하나라도_있으면_그_건은_넣지_않음()
    {
        var pan = Pan(L(502114, "바나나 3입", 40, 2190), L(999, "새 상품", 1, 1000));
        var plan = WarhInputPlanner.Build(pan, Barcodes, Portal(Standard));
        Assert.False(plan.CanSave);
        Assert.Empty(plan.Changes);
        Assert.Contains(plan.Lines, l => l.Problem == "판매박사 품목코드(바코드)가 비어 있어요");
    }

    [Fact]
    public void 포탈_목록에_없는_바코드면_넣지_않음()
    {
        var pan = Pan(L(502114, "바나나 3입", 1, 2190));
        var plan = WarhInputPlanner.Build(pan, new Dictionary<long, string> { [502114] = "8800000000000" }, Portal(Standard));
        Assert.False(plan.CanSave);
        Assert.Contains("포탈 상품 목록에 이 바코드가 없어요", plan.Lines.Single().Problem);
    }

    [Fact]
    public void 포탈에_같은_바코드가_여러_행이면_넣지_않음()
    {
        var pan = Pan(L(502114, "바나나 3입", 1, 2190));
        var plan = WarhInputPlanner.Build(pan, Barcodes, Portal(P(0, Banana, "a", 2190), P(1, Banana, "b", 2190)));
        Assert.False(plan.CanSave);
        Assert.Contains("2개", plan.Lines.Single().Problem);
    }

    [Fact]
    public void 포탈에_이미_수량이_있으면_넣지_않음()
    {
        var pan = Pan(L(502114, "바나나 3입", 40, 2190));
        var plan = WarhInputPlanner.Build(pan, Barcodes, Portal(P(0, Banana, "스마일)바나나3입", 2190), P(1, Berry, "스마일)딸기(500g)", 12000, qty: 2)));
        Assert.False(plan.CanSave);
        Assert.Single(plan.AlreadyEntered);
        Assert.Contains(plan.Blockers, b => b.Contains("이미 입고"));
    }

    [Fact]
    public void 최종수량은_화면_공식대로_조정_반품_반영()
    {
        // 2026-12-11 캡처 (외대미니점 12/7, 경희대3호점 12/7)
        Assert.Equal(0, (P(0, Banana, "감귤", 3150, qty: 1) with { Status = "2", DjsQty = 0 }).FinalQty);
        Assert.Equal(6, (P(0, Banana, "바나나", 2190, qty: 3) with { Status = "2", DjsQty = 6 }).FinalQty);
        Assert.Equal(-2, (P(0, Banana, "과일_10", 4350) with { Status = "0", RtQty = 2 }).FinalQty);
        Assert.Equal(9, (P(0, Banana, "바나나", 2190, qty: 10) with { Status = "1", RtQty = 1 }).FinalQty);
        Assert.Equal(5, (P(0, Banana, "바나나", 2190, qty: 5) with { Status = "1" }).FinalQty);
        Assert.False(P(0, Banana, "a", 1).HasAnyEntry);
    }

    [Theory]
    [InlineData("2", 0, 0, 0)]   // 조정 상태 (입고 0으로 조정됨)
    [InlineData("2", 6, 0, 0)]
    public void 포탈에_조정만_있어도_넣지_않음(string status, int djs, int warh, int rt)
    {
        var pan = Pan(L(502114, "바나나 3입", 40, 2190));
        var row = P(1, Berry, "스마일)딸기(500g)", 12000, qty: warh) with { Status = status, DjsQty = djs, RtQty = rt };
        var plan = WarhInputPlanner.Build(pan, Barcodes, Portal(P(0, Banana, "스마일)바나나3입", 2190), row));
        Assert.False(plan.CanSave);
        Assert.Single(plan.AlreadyEntered);
    }

    [Fact]
    public void 반품만_있으면_경고하고_넣을_수_있음()
    {
        var pan = Pan(L(502114, "바나나 3입", 40, 2190));
        // 다른 상품 반품, 넣을 상품 자체의 반품 둘 다 막지 않음
        var berry = P(1, Berry, "스마일)딸기(500g)", 12000) with { Status = "0", RtQty = 2 };
        var banana = P(0, Banana, "스마일)바나나3입", 2190) with { Status = "0", RtQty = 1 };
        var plan = WarhInputPlanner.Build(pan, Barcodes, Portal(banana, berry));
        Assert.True(plan.CanSave);
        Assert.Empty(plan.AlreadyEntered);
        var w = Assert.Single(plan.Warnings, x => x.Contains("반품이 있어요"));
        Assert.Contains("딸기(500g) 반품 2", w);
        Assert.Contains("바나나3입 반품 1", w);
        Assert.Equal(40, Assert.Single(plan.Changes).NewQty);

        // 반품이 있어도 입고가 함께 있으면 막음
        var plan2 = WarhInputPlanner.Build(pan, Barcodes, Portal(banana with { WarhQty = 3, Status = "1" }, berry));
        Assert.False(plan2.CanSave);
        Assert.Contains(plan2.Blockers, b => b.Contains("이미 입고"));

        // 넣기 전·후 반품 비교 : 되풀이 행은 같은 값으로 보고, 바뀌거나 없어지면 알림
        var before = Portal(banana, berry);
        Assert.Empty(SevenWarhApi.ReturnsChanged(before, Portal(banana with { WarhQty = 40, Status = "1" }, berry, berry with { RowIndex = 2 })));
        Assert.Equal(["스마일)딸기(500g) 반품 2→0"], SevenWarhApi.ReturnsChanged(before, Portal(banana, berry with { RtQty = 0 })));
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(0)]
    [InlineData(1.5)]
    public void 수량이_양의_정수가_아니면_넣지_않음(double qty)
    {
        var pan = Pan(L(502114, "바나나 3입", (decimal)qty, 2190));
        Assert.False(WarhInputPlanner.Build(pan, Barcodes, Portal(Standard)).CanSave);
    }

    [Fact]
    public void 음수_줄이_섞이면_합이_양수여도_넣지_않음()
    {
        var pan = Pan(L(502114, "바나나 3입", 5, 2190), L(502114, "바나나 3입", -1, 2190));
        Assert.False(WarhInputPlanner.Build(pan, Barcodes, Portal(Standard)).CanSave);
    }

    [Fact]
    public void 단가가_다르면_경고만_하고_넣을_수는_있음()
    {
        var pan = Pan(L(502114, "바나나 3입", 10, 2000));
        var plan = WarhInputPlanner.Build(pan, Barcodes, Portal(Standard));
        Assert.True(plan.CanSave);
        Assert.Equal(20000, plan.PanTotal);
        Assert.Equal(21900, plan.PortalTotal);
        Assert.Contains(plan.Warnings, w => w.Contains("금액 불일치"));
    }

    [Fact]
    public void 다른_점포_목록이면_넣지_않음()
    {
        var pan = new PanStoreDayItems("52317", "외대미니점", D, 1, 2190, [L(502114, "바나나 3입", 1, 2190)]);
        Assert.False(WarhInputPlanner.Build(pan, Barcodes, Portal(Standard)).CanSave);
    }

    [Fact]
    public void 판매박사_품목이_없으면_넣지_않음()
    {
        Assert.False(WarhInputPlanner.Build(Pan(), Barcodes, Portal(Standard)).CanSave);
    }

    // ---- 바코드 저장소 ----

    private ProductBarcodeRepository NewRepo()
    {
        Directory.CreateDirectory(_root);
        var db = new SmileDatabase(Path.Combine(_root, "app.db"));
        db.EnsureCreated();
        return new ProductBarcodeRepository(db);
    }

    // 바코드는 판매박사 품목코드에서 읽는다(2026-12-12). 읽을 때 공백·하이픈을 빼고, 13자리 숫자인지는 입력 계획이 본다.
    [Theory]
    [InlineData(" 1171360100613 ", "1171360100613")]
    [InlineData("1171-3601-00620", "1171360100620")]
    [InlineData("1171360 100620", "1171360100620")]
    [InlineData("   ", null)]
    [InlineData(null, null)]
    public void 품목코드_바코드_정리(string? input, string? expected)
    {
        Assert.Equal(expected, ProductBarcodeRepository.Normalize(input));
    }

    [Theory]
    [InlineData("117136010061")]
    [InlineData("11713601006130")]
    [InlineData("117136010061A")]
    [InlineData("")]
    public void 바코드는_숫자_13자리만(string barcode)
    {
        Assert.False(ProductBarcodeRepository.IsValid(ProductBarcodeRepository.Normalize(barcode)));
        Assert.True(ProductBarcodeRepository.IsValid("1171360100613"));
    }

    [Fact]
    public void 품목코드가_13자리가_아니면_넣지_않음()
    {
        var plan = WarhInputPlanner.Build(Pan(L(502114, "바나나 3입", 3, 2190)), new Dictionary<long, string> { [502114] = "117136010061" }, Portal(Standard));
        Assert.Contains(plan.Lines, l => l.Problem == "바코드가 13자리 숫자가 아니에요");
    }

    [Fact]
    public void 포탈_상품_목록_저장_후_다시_받으면_바뀜()
    {
        var repo = NewRepo();
        Assert.Null(repo.GetPortalItems().FetchedAt);
        repo.SavePortalItems(Standard);
        var (items, at) = repo.GetPortalItems();
        Assert.Equal(4, items.Count);
        Assert.NotNull(at);
        Assert.Equal("스마일)바나나3입", items[Banana].ItemName);
        repo.SavePortalItems([P(0, Banana, "스마일)바나나3입(새)", 2290)]);
        Assert.Equal("스마일)바나나3입(새)", Assert.Single(repo.GetPortalItems().Items).Value.ItemName);
    }
}
