using SmileStore.Core.Course;
using Xunit;

namespace SmileStore.Tests;

/// <summary>발주서 → 판매박사 판매 전표 계획 (requirement 8.7, 1단계 미리 보기).</summary>
public sealed class PanSlipPlanTests
{
    [Theory]
    // 판매박사 전표 TITLE_HANGUL_PAY 모양 (analysis 5.7) : 자리마다 읽고 1도 "일"로 씀
    [InlineData(2190, "이천일백구십")]
    [InlineData(4350, "사천삼백오십")]
    [InlineData(10000, "일만")]
    [InlineData(10070, "일만칠십")]
    [InlineData(11100, "일만일천일백")]
    [InlineData(12340, "일만이천삼백사십")]
    [InlineData(305000, "삼십만오천")]
    [InlineData(1000001, "일백만일")]
    [InlineData(-2190, "이천일백구십")]
    [InlineData(120000000, "일억이천만")]
    public void 금액_한글(decimal amount, string expected) => Assert.Equal(expected, PanSlipPlanner.Hangul(amount));

    private static PanSlipContext Context(params PanExistingSlip[] existing) => new(
        new Dictionary<long, PanProductInfo>
        {
            [1] = new(1, "바나나 3입", 2190, "3000", "Ea"),
            [2] = new(2, "야채/과일_6(감귤)", 3150, "4000", "Ea"),
        },
        new Dictionary<long, PanStoreInfo>
        {
            [10] = new(10, "가매장 10001", "기사A", "세븐일레븐", 100000),
            [11] = new(11, "나매장 10002", "기사A", "세븐일레븐", 0),
        },
        existing, 900, 5000);

    private static readonly OrderItem[] Items = [new("바나나", true, 1), new("감귤", true, 2), new("참외", true, null)];

    [Fact]
    public void 매장마다_입고_반품_전표를_코스순서로_만들고_번호와_잔액을_이어서_계산()
    {
        var entry = new OrderEntrySheet();
        entry.Set(11, "바나나", new OrderEntryCell(null, 4, false, null));
        entry.Set(10, "바나나", new OrderEntryCell(3, 10, true, 1));
        entry.Set(10, "감귤", new OrderEntryCell(null, 2, false, null));
        entry.Set(10, "참외", new OrderEntryCell(null, 5, false, null));   // 연결 안 됨 → 빠짐
        var course = new CourseEntry(1, "기사A", DayOfWeek.Monday, [10, 11]);

        var plan = PanSlipPlanner.Plan(new DateOnly(2026, 12, 14), course, Items, entry, Context());

        Assert.Equal(3, plan.Slips.Count);
        var in10 = plan.Slips[0];
        Assert.Equal((10L, PanSlipKind.입고, 901L), (in10.StoreId, in10.Kind, in10.ExpectedId));
        Assert.Equal("바나나 3입 외 1건", in10.Name);
        Assert.Equal(10 * 2190 + 2 * 3150, in10.Total);
        Assert.Equal(12, in10.TotalQty);
        Assert.Equal([5001L, 5002L], in10.Lines.Select(l => l.ExpectedId));
        Assert.Equal(100000m, in10.BalanceBefore);
        Assert.Equal("이만팔천이백 원정", in10.HangulAmount);

        var ret10 = plan.Slips[1];
        Assert.Equal((PanSlipKind.반품, 902L, -1), (ret10.Kind, ret10.ExpectedId, ret10.TotalQty));
        Assert.Equal(-2190m, ret10.Total);
        Assert.Equal(in10.BalanceAfter, ret10.BalanceBefore);   // 같은 매장 앞 전표를 넣은 것으로 보고 이어서
        Assert.Equal("바나나 3입", ret10.Name);

        var in11 = plan.Slips[2];
        Assert.Equal((11L, 903L, 5004L), (in11.StoreId, in11.ExpectedId, in11.Lines.Single().ExpectedId));

        var note = Assert.Single(plan.Notes);
        Assert.Equal("참외", note.Item);
    }

    [Fact]
    public void 같은날_같은종류_전표가_이미_있으면_그_종류만_넣지_않음()
    {
        var entry = new OrderEntrySheet();
        entry.Set(10, "바나나", new OrderEntryCell(null, 10, false, 2));
        var course = new CourseEntry(1, "기사A", DayOfWeek.Monday, [10]);

        var plan = PanSlipPlanner.Plan(new DateOnly(2026, 12, 14), course, Items, entry, Context(new PanExistingSlip(777, 10, 21900, "바나나 3입")));

        var inSlip = plan.Slips.Single(s => s.Kind == PanSlipKind.입고);
        Assert.True(inSlip.Blocked);
        Assert.Contains("777", inSlip.Blocker);
        Assert.Equal(0L, inSlip.ExpectedId);
        var ret = plan.Slips.Single(s => s.Kind == PanSlipKind.반품);
        Assert.False(ret.Blocked);
        Assert.Equal(901L, ret.ExpectedId);              // 막힌 전표는 번호를 쓰지 않음
        Assert.Equal(100000m, ret.BalanceBefore);       // 막힌 전표 금액은 잔액에 넣지 않음
        Assert.Single(plan.ToInsert);
    }

    [Fact]
    public void 판매박사에_없는_거래처는_빠지고_알림()
    {
        var entry = new OrderEntrySheet();
        entry.Set(99, "바나나", new OrderEntryCell(null, 1, false, null));
        var plan = PanSlipPlanner.Plan(new DateOnly(2026, 12, 14), new CourseEntry(1, "A", DayOfWeek.Monday, [99]), Items, entry, Context());
        Assert.Empty(plan.Slips);
        Assert.Contains("거래처에 없어", Assert.Single(plan.Notes).Message);
    }
}
