using SmileStore.Core.Reconcile;
using Xunit;

namespace SmileStore.Tests;

/// <summary>
/// 대사 엔진이 modDailyClose.bas 규칙을 정확히 따르는지 검증한다.
/// (요구사항 5.1: "입고일자 오입력 의심" 참고는 제외하는 것까지 포함)
/// </summary>
public class ReconcileEngineTests
{
    private static readonly DateOnly D = new(2026, 11, 27);
    private readonly ReconcileEngine _engine = new();

    private static PanRow Pan(string name, decimal amt, DateOnly? date = null, string? vendor = "세븐일레븐")
        => new(name, amt, date ?? D, vendor);

    private static SevRow Sev(string code, decimal amt, string kind = "입고", decimal qty = 1,
        DateOnly? date = null, DateOnly? adj = null, string name = "점포")
        => new(code, name, date ?? D, kind, qty, amt, adj);

    private ReconcileRow Single(ReconcileResult r) => Assert.Single(r.Rows);

    [Fact]
    public void 일치()
    {
        var r = _engine.Run([Pan("계산시장점 18335", 10000)], [Sev("18335", 10000)]);
        var row = Single(r);
        Assert.Equal(ReconcileStatus.일치, row.Status);
        Assert.Equal("18335", row.StoreCode);
        Assert.Equal(TradeKind.입고, row.Kind);
        Assert.Equal(10000, row.PanAmount);
        Assert.Equal(10000, row.SevAmount);
        Assert.Equal(0, row.Diff);
        Assert.Equal(1, r.Summary.OkCount);
        Assert.Equal(0, r.Summary.CheckCount);
    }

    [Fact]
    public void 금액다름()
    {
        var r = _engine.Run([Pan("A 100", 10000)], [Sev("100", 9000)]);
        var row = Single(r);
        Assert.Equal(ReconcileStatus.금액다름, row.Status);
        Assert.Equal(-1000, row.Diff); // 세븐 - 판매박사
        Assert.True(row.Status.NeedsCheck());
        Assert.Equal(1, r.Summary.CheckCount);
    }

    [Fact]
    public void 세븐에없음_판매박사만_있음()
    {
        // 세븐에는 다른 점포만 있어 대상일 자료는 존재(엔진 중단 안 함)
        var r = _engine.Run([Pan("A 100", 10000)], [Sev("999", 500)]);
        var row = r.Rows.Single(x => x.StoreCode == "100");
        Assert.Equal(ReconcileStatus.세븐에없음, row.Status);
        Assert.Null(row.SevAmount);
        Assert.Equal(10000, row.PanAmount);
    }

    [Fact]
    public void 판매박사에없음_세븐만_있음_금액있음()
    {
        var r = _engine.Run([Pan("A 100", 10000)], [Sev("100", 10000), Sev("200", 500)]);
        var row = r.Rows.Single(x => x.StoreCode == "200");
        Assert.Equal(ReconcileStatus.판매박사에없음, row.Status);
        Assert.Contains("조회 조건 확인", row.Note);
        Assert.Null(row.PanAmount);
        Assert.Equal(500, row.SevAmount);
    }

    [Fact]
    public void 확인불필요_세븐만_있고_0원_0수량()
    {
        var r = _engine.Run([Pan("A 100", 10000)], [Sev("100", 10000), Sev("200", 0, qty: 0)]);
        var row = r.Rows.Single(x => x.StoreCode == "200");
        Assert.Equal(ReconcileStatus.확인불필요0원, row.Status);
        Assert.Equal(1, r.Summary.ZeroCount);
    }

    [Fact]
    public void 판매박사있고_세븐0원이면_세븐에없음()
    {
        var r = _engine.Run([Pan("A 100", 10000)], [Sev("100", 0, qty: 0)]);
        var row = Single(r);
        Assert.Equal(ReconcileStatus.세븐에없음, row.Status);
    }

    [Fact]
    public void 반품은_입고와_다른_구분으로_분리()
    {
        // 판매박사: 같은 점포 입고(+)와 반품(-) 전표가 각각 있음
        var pan = new[] { Pan("A 100", 10000), Pan("A 100", -2000) };
        var sev = new[] { Sev("100", 10000, "입고"), Sev("100", -2000, "반품", qty: -1) };
        var r = _engine.Run(pan, sev);
        Assert.Equal(2, r.Rows.Count);
        var 입고 = r.Rows.Single(x => x.Kind == TradeKind.입고);
        var 반품 = r.Rows.Single(x => x.Kind == TradeKind.반품);
        Assert.Equal(ReconcileStatus.일치, 입고.Status);
        Assert.Equal(ReconcileStatus.일치, 반품.Status);
        Assert.Equal(-2000, 반품.PanAmount);
    }

    [Fact]
    public void 점포코드_앞자리0_제거하고_매칭()
    {
        var r = _engine.Run([Pan("A 01234", 5000)], [Sev("001234", 5000)]);
        var row = Single(r);
        Assert.Equal("1234", row.StoreCode);
        Assert.Equal(ReconcileStatus.일치, row.Status);
    }

    [Fact]
    public void 상호명_코드분리_이름채움()
    {
        var r = _engine.Run([Pan("계산시장점 18335", 5000)], [Sev("18335", 5000, name: "")]);
        Assert.Equal("계산시장점", Single(r).StoreName);
    }

    [Fact]
    public void 참고_점주조정일자_와_세븐분할입력()
    {
        var adj = new DateOnly(2026, 11, 28);
        var sev = new[]
        {
            Sev("100", 6000, adj: adj),
            Sev("100", 4000),   // 같은 점포 입고 2건 → 분할 입력
        };
        var r = _engine.Run([Pan("A 100", 10000)], sev);
        var row = Single(r);
        Assert.Equal(ReconcileStatus.일치, row.Status); // 6000+4000 = 10000
        Assert.Contains("점주가 11/28에 수정함", row.Note);
        Assert.Contains("세븐에 2번 나눠 입력됨", row.Note);
    }

    [Fact]
    public void 합계행은_제외()
    {
        var r = _engine.Run([Pan("A 100", 10000)], [Sev("100", 10000), Sev("합계", 10000)]);
        Assert.Single(r.Rows);
        Assert.DoesNotContain(r.Rows, x => x.StoreCode == "합계");
    }

    [Fact]
    public void 업체구분_세븐_아닌_판매박사행은_제외()
    {
        var pan = new[]
        {
            Pan("A 100", 10000, vendor: "세븐일레븐"),
            Pan("B 200", 7000, vendor: "개인편의점"),
        };
        var r = _engine.Run(pan, [Sev("100", 10000)]);
        Assert.Single(r.Rows);
        Assert.Equal("100", r.Rows[0].StoreCode);
    }

    [Fact]
    public void 정렬_확인필요가_위로_그다음_점포명()
    {
        var pan = new[] { Pan("가게 100", 10000), Pan("나게 200", 5000), Pan("다게 300", 1000) };
        var sev = new[] { Sev("100", 10000), Sev("200", 9999) }; // 100 일치, 200 금액다름, 300 세븐에없음
        var r = _engine.Run(pan, sev);
        // rank: 세븐에없음(2) < 금액다름(1)? 1<2. 금액다름 먼저, 그다음 세븐에없음, 일치 마지막.
        Assert.Equal(ReconcileStatus.금액다름, r.Rows[0].Status);
        Assert.Equal(ReconcileStatus.세븐에없음, r.Rows[1].Status);
        Assert.Equal(ReconcileStatus.일치, r.Rows[2].Status);
    }

    [Fact]
    public void 요약수치_합계와_차이()
    {
        var pan = new[] { Pan("A 100", 10000), Pan("B 200", 5000) };
        var sev = new[] { Sev("100", 10000), Sev("200", 6000) };
        var r = _engine.Run(pan, sev);
        Assert.Equal(2, r.Summary.Total);
        Assert.Equal(15000, r.Summary.PanSum);
        Assert.Equal(16000, r.Summary.SevSum);
        Assert.Equal(1000, r.Summary.Diff);
    }

    [Fact]
    public void 반올림_은행식_ToEven()
    {
        // 0.5 → 0(짝수), 1.5 → 2(짝수) : VBA Round와 동일
        var r = _engine.Run([Pan("A 100", 0.5m)], [Sev("100", 1.5m)]);
        var row = Single(r);
        Assert.Equal(0, row.PanAmount);
        Assert.Equal(2, row.SevAmount);
    }

    [Fact]
    public void 판매박사_날짜가_여러개면_중단()
    {
        var pan = new[]
        {
            Pan("A 100", 10000, new DateOnly(2026, 11, 27)),
            Pan("B 200", 5000, new DateOnly(2026, 11, 26)),
        };
        var ex = Assert.Throws<ReconcileException>(() => _engine.Run(pan, [Sev("100", 1)]));
        Assert.Contains("날짜가 여러 개", ex.Message);
    }

    [Fact]
    public void 대상일에_세븐자료_없으면_중단()
    {
        // 세븐 행은 모두 다른 날짜 → 대상일 자료 0건
        var sev = new[] { Sev("100", 10000, date: new DateOnly(2026, 11, 30)) };
        var ex = Assert.Throws<ReconcileException>(() => _engine.Run([Pan("A 100", 10000)], sev));
        Assert.Contains("자료가 없습니다", ex.Message);
    }

    [Fact]
    public void 다른날짜_같은금액_오입력의심_참고는_표시하지_않음()
    {
        // 대상일(27) 금액다름 + 다른 날짜(30)에 같은 금액 10000 존재
        var sev = new[]
        {
            Sev("100", 9000, date: D),                               // 대상일: 금액 다름
            Sev("100", 10000, date: new DateOnly(2026, 11, 30)),     // 다른 날짜 같은 금액
        };
        var r = _engine.Run([Pan("A 100", 10000)], sev);
        var row = r.Rows.Single(x => x.StoreCode == "100");
        Assert.Equal(ReconcileStatus.금액다름, row.Status);
        Assert.DoesNotContain("오입력", row.Note);
        Assert.DoesNotContain("다른 날짜", row.Note);
    }

    [Fact]
    public void 대상일_지정하면_그날만_집계()
    {
        var pan = new[] { Pan("A 100", 10000, new DateOnly(2026, 11, 27)) };
        var sev = new[]
        {
            Sev("100", 10000, date: new DateOnly(2026, 11, 27)),
            Sev("100", 3000, date: new DateOnly(2026, 11, 30)),
        };
        var r = _engine.Run(pan, sev, new DateOnly(2026, 11, 27));
        Assert.Equal(new DateOnly(2026, 11, 27), r.CloseDate);
        Assert.Equal(ReconcileStatus.일치, Single(r).Status);
    }
}
