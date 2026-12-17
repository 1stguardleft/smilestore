using SmileStore.Core.Reconcile;
using Xunit;

namespace SmileStore.Tests;

/// <summary>누적·금액 기준 행 매칭 엔진(요구사항 5.6) 검증. 자료는 모두 합성.</summary>
public sealed class MatchReconcileEngineTests
{
    private static DateOnly D(int month, int day) => new(2026, month, day);

    // 12/7 정산, 기준 출고일 12/4 → 판매박사 12/1~12/4, 세븐 12/1~12/7
    private static readonly ClosePeriod Dec = new(D(12, 7), D(12, 4));

    private static PanRow Pan(string store, decimal amount, DateOnly date) => new(store, amount, date, "세븐일레븐");
    private static SevRow Sev(string code, decimal amount, DateOnly date, string kind = "입고", decimal qty = 1, DateOnly? adj = null)
        => new(code, "점포" + code, date, kind, qty, amount, adj);

    private static ReconcileResult Run(IReadOnlyList<PanRow> pan, IReadOnlyList<SevRow> sev, ClosePeriod? p = null)
        => new MatchReconcileEngine().Run(pan, sev, p ?? Dec);

    [Fact]
    public void 기간_12월7일_정산_기준출고일_12월4일()
    {
        Assert.Equal(D(12, 1), Dec.PanFrom);
        Assert.Equal(D(12, 4), Dec.PanTo);
        Assert.Equal(D(12, 1), Dec.SevFrom);
        Assert.Equal(D(12, 4), Dec.SevTo);                 // 세븐도 기준 출고일까지 (2026-12-16)
    }

    [Fact]
    public void 기간_12월1일_정산은_11월분_세븐은_11월말까지()
    {
        var p = new ClosePeriod(D(12, 1), D(11, 30));
        Assert.Equal(D(11, 1), p.PanFrom);
        Assert.Equal(D(11, 30), p.PanTo);
        Assert.Equal(D(11, 1), p.SevFrom);
        Assert.Equal(D(11, 30), p.SevTo);
    }

    [Fact]
    public void 정산대상일_확인_대상일까지의_마지막_출고일()
    {
        var dates = new[] { D(12, 1), D(12, 4), D(12, 7), D(12, 2) };
        Assert.Equal(D(12, 4), ClosePeriod.LastShipDateOnOrBefore(dates, D(12, 4)));   // 대상일에 전표 있음 → 그대로
        Assert.Equal(D(12, 4), ClosePeriod.LastShipDateOnOrBefore(dates, D(12, 6)));   // 일요일 등 전표 없음 → 마지막 출고일 제안
        Assert.Null(ClosePeriod.LastShipDateOnOrBefore(dates, D(11, 30)));
    }

    [Fact]
    public void 정산대상일_기간_세븐도_기준출고일까지()
    {
        var p = new ClosePeriod(D(12, 8), D(12, 4));       // 12/8에 12/4를 정산
        Assert.Equal((D(12, 1), D(12, 4)), (p.PanFrom, p.PanTo));
        Assert.Equal((D(12, 1), D(12, 4)), (p.SevFrom, p.SevTo));   // 12/5~12/8 입고는 안 읽음
        var nov = new ClosePeriod(D(12, 8), D(11, 30));    // 12/8에 11/30을 정산
        Assert.Equal((D(11, 1), D(11, 30)), (nov.PanFrom, nov.PanTo));
        Assert.Equal((D(11, 1), D(11, 30)), (nov.SevFrom, nov.SevTo));
        Assert.Throws<ArgumentException>(() => new ClosePeriod(D(12, 8), D(12, 8)));   // 오늘은 대상일로 못 고름
    }

    [Fact]
    public void 입고일이_다른_같은금액은_일치_참고에_날짜()
    {
        var r = Run([Pan("A점 100", 50_000, D(12, 2))], [Sev("100", 50_000, D(12, 3))]);
        var row = Assert.Single(r.Rows);
        Assert.Equal(ReconcileStatus.일치, row.Status);
        Assert.Equal(D(12, 2), row.PanDate);
        Assert.Equal(D(12, 3), row.SevDate);
        Assert.Contains("출고 12/2 → 입고 12/3", row.Note);
        Assert.Equal(D(12, 4), r.CloseDate);
    }

    [Fact]
    public void 같은금액이_여러개면_날짜가_가장_가까운_것끼리()
    {
        var r = Run(
            [Pan("A점 100", 30_000, D(12, 1)), Pan("A점 100", 30_000, D(12, 4))],
            [Sev("100", 30_000, D(12, 3)), Sev("100", 30_000, D(12, 1))]);
        Assert.All(r.Rows, x => Assert.Equal(ReconcileStatus.일치, x.Status));
        Assert.Contains(r.Rows, x => x.PanDate == D(12, 1) && x.SevDate == D(12, 1));
        Assert.Contains(r.Rows, x => x.PanDate == D(12, 4) && x.SevDate == D(12, 3));
    }

    [Fact]
    public void 같은날짜_금액다르면_금액불일치()
    {
        var r = Run([Pan("A점 100", 10_000, D(12, 2))], [Sev("100", 9_000, D(12, 2))]);
        var row = Assert.Single(r.Rows);
        Assert.Equal(ReconcileStatus.금액다름, row.Status);
        Assert.Equal(-1_000, row.Diff);
    }

    [Fact]
    public void 한쪽에만_있으면_미존재_기준출고일_뒤_입고는_안_봄()
    {
        var r = Run(
            [Pan("A점 100", 10_000, D(12, 2))],
            [Sev("100", 7_000, D(12, 3)), Sev("200", 5_000, D(12, 6))]);
        Assert.Contains(r.Rows, x => x.Status == ReconcileStatus.세븐에없음 && x.PanDate == D(12, 2));
        Assert.Contains(r.Rows, x => x.Status == ReconcileStatus.판매박사에없음 && x.SevDate == D(12, 3));
        Assert.DoesNotContain(r.Rows, x => x.StoreCode == "200");   // 12/6 입고 : 기준 출고일(12/4) 뒤라 이번 정산에서 안 봄 (2026-12-16)
        Assert.Equal(2, r.Summary.CheckCount);
    }

    [Fact]
    public void 반품은_입고와_따로_매칭()
    {
        var r = Run(
            [Pan("A점 100", 20_000, D(12, 2)), Pan("A점 100", -3_000, D(12, 2))],
            [Sev("100", 20_000, D(12, 2)), Sev("100", -3_000, D(12, 3), "반품", -1)]);
        Assert.All(r.Rows, x => Assert.Equal(ReconcileStatus.일치, x.Status));
        Assert.Contains(r.Rows, x => x.Kind == TradeKind.반품 && x.SevDate == D(12, 3));
    }

    [Fact]
    public void 영원_행은_확인불필요()
    {
        var r = Run([Pan("A점 100", 10_000, D(12, 2))], [Sev("100", 10_000, D(12, 2)), Sev("100", 0, D(12, 3), qty: 0)]);
        Assert.Contains(r.Rows, x => x.Status == ReconcileStatus.확인불필요0원);
        Assert.Equal(0, r.Summary.CheckCount);
    }

    [Fact]
    public void 기간밖_자료와_세븐아닌_거래처는_제외()
    {
        var r = Run(
            [Pan("A점 100", 10_000, D(12, 2)), Pan("A점 100", 10_000, D(12, 5)), new PanRow("B마트 300", 5_000, D(12, 2), "다른거래처"),
             Pan("A점 100", 4_000, D(11, 30))],
            [Sev("100", 10_000, D(12, 2)), Sev("100", 8_000, D(12, 8))]);
        var row = Assert.Single(r.Rows);
        Assert.Equal(ReconcileStatus.일치, row.Status);
    }

    [Fact]
    public void 점포코드_앞자리0_무시_점주조정_분할입력_참고()
    {
        var r = Run(
            [Pan("A점 18335", 12_000, D(12, 2))],
            [Sev("018335", 5_000, D(12, 2), adj: D(12, 4)), Sev("18335", 7_000, D(12, 2))]);
        var row = Assert.Single(r.Rows);
        Assert.Equal(ReconcileStatus.일치, row.Status);
        Assert.Contains("12/4", row.Note);
        Assert.Contains("2번 나눠", row.Note);
    }

    // ---- 자료 읽기 규칙(modDailyClose.bas 이식, ReconcileRules) ----

    [Fact]
    public void 상호명_끝숫자는_점포코드_앞은_이름()
    {
        var r = Run([Pan("계산시장점 18335", 5_000, D(12, 2))], [Sev("18335", 5_000, D(12, 2))]);
        var row = Assert.Single(r.Rows);
        Assert.Equal("18335", row.StoreCode);
        Assert.Equal("계산시장점", row.StoreName);
    }

    [Fact]
    public void 세븐_합계행은_제외()
    {
        var r = Run([Pan("A점 100", 10_000, D(12, 2))], [Sev("100", 10_000, D(12, 2)), Sev("합계", 10_000, D(12, 2))]);
        Assert.DoesNotContain(r.Rows, x => x.StoreCode == "합계");
        Assert.Single(r.Rows);
    }

    [Fact]
    public void 금액은_은행식_반올림_정수로_비교()
    {
        // 10000.5 → 10000, 9999.5 → 10000 (짝수 쪽, VBA Round와 동일) → 같은 금액으로 일치
        var r = Run([Pan("A점 100", 10_000.5m, D(12, 2))], [Sev("100", 9_999.5m, D(12, 2))]);
        var row = Assert.Single(r.Rows);
        Assert.Equal(ReconcileStatus.일치, row.Status);
        Assert.Equal(10_000, row.PanAmount);
        Assert.Equal(10_000, row.SevAmount);
    }

    [Fact]
    public void 같은건_메모키는_다시_대사해도_같다()
    {
        var a = Run([Pan("A점 100", 10_000, D(12, 2))], [Sev("100", 9_000, D(12, 2))]);
        var b = Run([Pan("A점 100", 10_000, D(12, 2))], [Sev("100", 9_000, D(12, 2))], new ClosePeriod(D(12, 8), D(12, 5)));
        Assert.Equal(a.Rows.Single().MemoKey, b.Rows.Single().MemoKey);
    }
}
