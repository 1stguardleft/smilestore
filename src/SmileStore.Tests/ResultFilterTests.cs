using SmileStore.Core.Reconcile;
using Xunit;

namespace SmileStore.Tests;

/// <summary>일정산 조회의 점포 거르기 (2026-12-15).</summary>
public sealed class ResultFilterTests
{
    private static ReconcileRow Row(string code, string name, ReconcileStatus status, decimal? pan, decimal? sev) => new()
    {
        Status = status, StoreCode = code, StoreName = name, Kind = TradeKind.입고,
        PanDate = new DateOnly(2026, 12, 14), PanAmount = pan, SevAmount = sev, Diff = (sev ?? 0) - (pan ?? 0),
    };

    [Fact]
    public void 점포명이나_코드로_거르고_요약을_다시_센다()
    {
        var a = Row("54330", "경복궁점", ReconcileStatus.세븐에없음, 1000, null);
        var b = Row("54330", "경복궁점", ReconcileStatus.일치, 500, 500);
        var c = Row("52690", "명동롯데점", ReconcileStatus.금액다름, 300, 200);
        var result = new ReconcileResult
        {
            CloseDate = new DateOnly(2026, 12, 14),
            Rows = [a, b, c],
            Summary = ResultFilter.Summarize([a, b, c]),
        };

        var byName = ResultFilter.ByStore(result, " 경복 궁 ");   // 띄어쓰기 무시
        Assert.Equal([a, b], byName.Rows);
        Assert.Same(a, byName.Rows[0]);                          // 같은 줄 객체(메모 저장이 이어짐)
        Assert.Equal(2, byName.Summary.Total);
        Assert.Equal(1, byName.Summary.OkCount);
        Assert.Equal(1, byName.Summary.CheckCount);
        Assert.Equal(1500, byName.Summary.PanSum);
        Assert.Equal(500, byName.Summary.SevSum);
        Assert.Equal(result.CloseDate, byName.CloseDate);

        Assert.Equal([c], ResultFilter.ByStore(result, "5269").Rows);   // 점포코드
        Assert.Empty(ResultFilter.ByStore(result, "없는점").Rows);
        Assert.Same(result, ResultFilter.ByStore(result, "  "));        // 빈 글이면 그대로
    }
}
