using SmileStore.Core.Course;
using SmileStore.Core.DailyClose;
using SmileStore.Core.Firebird;
using SmileStore.Core.Portal;
using SmileStore.Core.Reconcile;
using Xunit;

namespace SmileStore.Tests;

/// <summary>기사별 보고서 (2026-12-17, requirement 5.7) : 넣을 건·기사 정하기·코스 순서·품목 줄.</summary>
public sealed class DriverReportTests
{
    private static readonly DateTime Now = new(2026, 12, 17, 9, 0, 0);   // 목요일
    private static readonly DateOnly D3 = new(2026, 12, 3), D9 = new(2026, 12, 9), D15 = new(2026, 12, 15), D16 = new(2026, 12, 16);

    private static ReconcileRow Row(ReconcileStatus st, string code, string name, DateOnly? pan, DateOnly? sev, decimal? panAmt, decimal? sevAmt,
                                    TradeKind kind = TradeKind.입고) => new()
    {
        Status = st, StoreCode = code, StoreName = name, Kind = kind, PanDate = pan, SevDate = sev,
        PanAmount = panAmt, SevAmount = sevAmt, Diff = (sevAmt ?? 0) - (panAmt ?? 0),
    };

    private static PanStore Store(long id, string code, string name, string driver, string mobile = "010-0000-0000") =>
        new(id, $"{name} {code}", code, name, driver, "세븐일레븐", "", mobile);

    private static Dictionary<string, DriverStoreInfo> Map() => DriverReport.StoreMap(
        [Store(1, "51207", "가람점", "기사가"), Store(2, "53118", "푸른숲점", "기사가"), Store(3, "54471", "한마루점", ""), Store(4, "50932", "솔내점", "기사나")],
        [
            new CourseEntry(10, "기사가", DayOfWeek.Wednesday, [2, 1]),
            new CourseEntry(10, "기사가", DayOfWeek.Thursday, [1]),
            new CourseEntry(20, "기사나", DayOfWeek.Wednesday, [3, 4]),
        ],
        new Dictionary<long, string> { [1] = "02-555-0147" });

    [Fact]
    public void 확인할_건만_넣고_처리한_건과_최근_세븐없음은_뺌()
    {
        var done = Row(ReconcileStatus.금액다름, "51207", "가람점", D9, D9, 100, 90);
        done.Confirmed = true;
        var portal = Row(ReconcileStatus.세븐에없음, "51207", "가람점", D3, null, 500, null);
        portal.PortalInputAt = Now;
        var rows = new[]
        {
            Row(ReconcileStatus.세븐에없음, "51207", "가람점", D3, null, 186400, null),
            done, portal,
            Row(ReconcileStatus.일치, "51207", "가람점", D9, D9, 100, 100),
            Row(ReconcileStatus.확인불필요0원, "51207", "가람점", D9, D9, 0, 0, TradeKind.반품),
            Row(ReconcileStatus.세븐에없음, "53118", "푸른숲점", D16, null, 3000, null),       // 1일째 → 뺌
            Row(ReconcileStatus.세븐에없음, "53118", "푸른숲점", D15, null, 4000, null),       // 2일째 → 넣음
            Row(ReconcileStatus.판매박사에없음, "53118", "푸른숲점", null, D16, null, 2000),   // 판매박사 없음은 최근이어도 넣음
        };
        var data = DriverReport.Build(rows, new DateOnly(2026, 12, 1), D16, Now, null, Map(), _ => null);
        var page = Assert.Single(data.Pages);
        Assert.Equal("기사가", page.Driver);
        Assert.Equal(3, page.Cases.Count);
        Assert.Equal(1, page.Recent);
        Assert.Equal(14, page.Cases.Single(c => c.Row.PanDate == D3).Age);
        Assert.Equal(2, page.StoreCount);
    }

    [Fact]
    public void 기사는_판매박사_담당_없으면_코스_기사_없으면_기사_모름()
    {
        var rows = new[]
        {
            Row(ReconcileStatus.금액다름, "51207", "가람점", D9, D9, 100, 90),
            Row(ReconcileStatus.금액다름, "54471", "한마루점", D9, D9, 100, 90),    // 담당 없음 → 수요일 코스 기사나
            Row(ReconcileStatus.금액다름, "99999", "새 매장", D9, D9, 100, 90),     // 판매박사에 없음
        };
        var data = DriverReport.Build(rows, D9, D9, Now, null, Map(), _ => null);
        Assert.Equal(["기사가", "기사나", DriverReport.UnknownDriver], data.Pages.Select(p => p.Driver));
        var c = data.Pages[0].Cases[0];
        Assert.Equal("수요일 코스 2번째", c.CourseText);
        Assert.Equal("02-555-0147", c.Contact);                       // 고친 연락처가 먼저
        Assert.Equal("010-0000-0000", data.Pages[1].Cases[0].Contact);
        Assert.Equal("코스 없음", data.Pages[2].Cases[0].CourseText);
    }

    [Fact]
    public void 기사_쪽_안에서는_코스_요일과_순서대로()
    {
        var rows = new[]
        {
            Row(ReconcileStatus.금액다름, "51207", "가람점", D3, D3, 100, 90),       // 목 1번째
            Row(ReconcileStatus.금액다름, "51207", "가람점", D9, D9, 100, 90),       // 수 2번째
            Row(ReconcileStatus.금액다름, "53118", "푸른숲점", D9, D9, 100, 90),     // 수 1번째
        };
        var page = DriverReport.Build(rows, D3, D9, Now, null, Map(), _ => null).Pages.Single();
        Assert.Equal(["수요일 코스 1번째", "수요일 코스 2번째", "목요일 코스 1번째"], page.Cases.Select(c => c.CourseText));
    }

    [Fact]
    public void 앞뒤_날짜_두_표는_그_매장의_판매박사와_포탈_줄을_맞춤과_함께()
    {
        var d1 = new DateOnly(2026, 12, 1);
        var miss = Row(ReconcileStatus.세븐에없음, "51207", "가람점", D3, null, 186400, null);
        var late = Row(ReconcileStatus.판매박사에없음, "51207", "가람점", null, D3.AddDays(1), null, 172100);
        var ok = Row(ReconcileStatus.일치, "51207", "가람점", d1, d1, 50000, 50000) with { Note = "점주가 12/2에 수정함" };
        var far = Row(ReconcileStatus.일치, "51207", "가람점", D9, D9, 100, 100);             // 기간 밖
        var other = Row(ReconcileStatus.일치, "53118", "푸른숲점", D3, D3, 100, 100);         // 다른 매장
        // 저장된 결과에서 다시 읽은 줄(다른 객체)이어도 키로 '이 건'을 알아봄
        var context = new[] { miss with { }, late with { }, ok, far, other };
        var data = DriverReport.Build([miss, late], d1, D9, Now, null, Map(), _ => null, context: context, lastClosed: D3.AddDays(1));
        var c = data.Pages.Single().Cases.Single(x => x.Row.Status == ReconcileStatus.세븐에없음);
        Assert.Equal((d1, D3.AddDays(2)), (c.LedgerFrom, c.LedgerTo));
        Assert.Equal([(d1, LedgerMark.Ok), (D3, LedgerMark.This)], c.PanLedger.Select(l => (l.Date, l.Mark)));
        Assert.Equal("세븐 12/1과 일치", c.PanLedger[0].Match);
        Assert.Equal([LedgerMark.Ok, LedgerMark.Check], c.SevLedger.Select(l => l.Mark));
        Assert.Equal("점주가 12/2에 수정함", c.SevLedger[0].Note);
        Assert.StartsWith("확인할 건 ", c.SevLedger[1].Match);
        Assert.Equal("12/4 뒤는 아직 정산 전", c.LedgerNote);
    }

    [Fact]
    public void 품목은_금액불일치면_다른_품목만_한쪽만_있으면_그쪽_전부()
    {
        var barcodes = new Dictionary<long, string> { [1] = "B1", [2] = "B2" };
        var pan = new PanDayItems(new PanStoreDayItems("51207", "가람점", D9, 1, 3000,
            [new PanSlipLine(1, 1, "생수", 2, 1000, 2000), new PanSlipLine(1, 2, "우유", 1, 1000, 1000)]) { Kind = TradeKind.입고 }, Now);
        var sev = new SevDayItems("51207", D9, true, "", Now,
            [new WarhItem(0, "B1", "01", "생수", 1, 1000, null) { Status = "0", SlipNo = "S1" },
             new WarhItem(1, "B2", "02", "우유", 1, 1000, null) { Status = "0", SlipNo = "S1" }]);

        var diff = Row(ReconcileStatus.금액다름, "51207", "가람점", D9, D9, 3000, 2000);
        var (lines, same, cap, p, s) = DriverReport.Items(diff, CloseDetailBuilder.Build(diff, pan, sev, barcodes));
        Assert.Equal("생수", Assert.Single(lines).Name);
        Assert.Equal(1, same);
        Assert.True(p && s);
        Assert.Contains("같은 품목 1개", cap);

        var noSev = Row(ReconcileStatus.세븐에없음, "51207", "가람점", D9, null, 3000, null);
        var empty = new SevDayItems("51207", D9, true, "", Now, []);
        var (l2, _, c2, p2, s2) = DriverReport.Items(noSev, CloseDetailBuilder.Build(noSev, pan, empty, barcodes));
        Assert.Equal(2, l2.Count);
        Assert.True(p2);
        Assert.False(s2);
        Assert.Contains("판매박사 품목만", c2);

        var (l3, _, c3, _, _) = DriverReport.Items(noSev, null);
        Assert.Empty(l3);
        Assert.Equal("품목 자료가 없어요", c3);
    }

    [Fact]
    public void 내_확인건은_기사_쪽이_아니라_따로_묶고_최근이어도_넣음()
    {
        var mine = Row(ReconcileStatus.금액다름, "51207", "가람점", D9, D9, 100, 90);
        mine.Mine = true;
        var mineRecent = Row(ReconcileStatus.세븐에없음, "50932", "솔내점", D16, null, 3000, null);   // 1일째지만 직접 고른 건
        mineRecent.Mine = true;
        var mineDone = Row(ReconcileStatus.금액다름, "53118", "푸른숲점", D9, D9, 100, 80);
        mineDone.Mine = true; mineDone.Confirmed = true;                                          // 처리함은 빠짐
        var rows = new[] { mine, mineRecent, mineDone, Row(ReconcileStatus.세븐에없음, "51207", "가람점", D3, null, 500, null) };
        var data = DriverReport.Build(rows, new DateOnly(2026, 12, 1), D16, Now, null, Map(), _ => null);
        Assert.Equal(["기사가", DriverReport.MyDriver], data.Pages.Select(p => p.Driver).ToArray());
        var my = data.Pages[1];
        Assert.Equal(2, my.Cases.Count);
        Assert.Equal(0, my.Recent);
        Assert.StartsWith("기사가 · ", my.Cases.Single(c => c.Row.StoreCode == "51207").CourseText);
        Assert.StartsWith("기사나 · ", my.Cases.Single(c => c.Row.StoreCode == "50932").CourseText);
        Assert.Single(data.Pages[0].Cases);
    }
}
