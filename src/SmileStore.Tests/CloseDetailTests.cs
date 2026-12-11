using Microsoft.Data.Sqlite;
using SmileStore.Core.DailyClose;
using SmileStore.Core.Firebird;
using SmileStore.Core.Portal;
using SmileStore.Core.Reconcile;
using SmileStore.Core.Storage;
using Xunit;

namespace SmileStore.Tests;

/// <summary>일정산 확인 필요 건 품목 저장과 상세 창 비교 (2026-12-11).</summary>
public sealed class CloseDetailTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "smiledetail_" + Guid.NewGuid().ToString("N"));
    private static readonly DateOnly D7 = new(2026, 12, 7);
    private const string Banana = "1171360100613", Gyul = "1171360100088", Tomato10 = "1171360101498";

    public CloseDetailTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        try { Directory.Delete(_root, true); } catch { }
    }

    private static ReconcileRow Row(ReconcileStatus st, TradeKind kind, DateOnly? pan, DateOnly? sev, decimal? panAmt, decimal? sevAmt, string code = "52317") => new()
    {
        Status = st, StoreCode = code, StoreName = "외대미니점", Kind = kind, PanDate = pan, SevDate = sev,
        PanAmount = panAmt, SevAmount = sevAmt, Diff = (sevAmt ?? 0) - (panAmt ?? 0),
    };

    private static WarhItem W(int i, string bc, string name, int cost, int warh = 0, int djs = 0, int rt = 0, string st = "0") =>
        new(i, bc, "09" + i, name, warh, cost, null) { DjsQty = djs, RtQty = rt, Status = st };

    private static readonly Dictionary<long, string> Barcodes = new() { [502114] = Banana, [502491] = Gyul };

    [Fact]
    public void 받을_대상은_확인필요_건만_미존재는_출고일로_세븐도_받음()
    {
        var rows = new[]
        {
            Row(ReconcileStatus.세븐에없음, TradeKind.입고, D7, null, 13140, null),
            Row(ReconcileStatus.금액다름, TradeKind.반품, D7, D7, -8700, -4350),                  // 같은 점포·입고일 → 세븐은 1번
            Row(ReconcileStatus.판매박사에없음, TradeKind.입고, null, D7.AddDays(1), null, 5000, code: "052317"),
            Row(ReconcileStatus.일치, TradeKind.입고, D7.AddDays(2), D7.AddDays(2), 100, 100),
        };
        var (pan, sev) = CloseDetailBuilder.Targets(rows);
        Assert.Equal(2, pan.Count);
        Assert.Contains(("52317", TradeKind.반품, D7), pan);
        Assert.Equal(2, sev.Count);
        Assert.Contains(sev, s => s.Item3 == D7);
        Assert.Contains(sev, s => s.Item3 == D7.AddDays(1) && s.Item1 == "052317");   // 포탈 조회는 원래 코드
    }

    [Fact]
    public void 저장하고_다시_읽기_세븐은_들어간_행만()
    {
        var db = new SmileDatabase(Path.Combine(_root, "app.db"));
        db.EnsureCreated();
        var repo = new CloseDetailRepository(db);
        var pan = new PanStoreDayItems("52317", "외대미니점", D7, 1, 13140,
            [new PanSlipLine(1, 502114, "바나나 3입", 6, 2190, 13140)]);
        repo.SavePan([pan], new DateTime(2026, 12, 11, 9, 0, 0));
        repo.SaveSev([new SevDayItems("52317", D7, true, "", new DateTime(2026, 12, 11, 9, 1, 0),
            [W(0, Gyul, "감귤", 3150, warh: 1, st: "2"), W(1, Banana, "바나나3입", 2190, warh: 3, djs: 6, st: "2"), W(2, "x", "안 들어감", 1000)])]);

        var p = repo.GetPan("052317", TradeKind.입고, D7)!;
        Assert.Equal(("외대미니점", 13140m, 1), (p.Items.StoreName, p.Items.SlipTotal, p.Items.Lines.Count));
        Assert.Null(repo.GetPan("52317", TradeKind.반품, D7));
        var s = repo.GetSev("52317", D7)!;
        Assert.True(s.Ok);
        Assert.Equal(2, s.Items.Count);
        Assert.Equal(6, s.Items[1].FinalQty);

        // 다시 저장하면 교체
        repo.SaveSev([new SevDayItems("52317", D7, false, "로그인 실패", DateTime.Now, [])]);
        s = repo.GetSev("52317", D7)!;
        Assert.False(s.Ok);
        Assert.Empty(s.Items);
        Assert.Equal("로그인 실패", s.Message);
    }

    [Fact]
    public void 입고_상세는_바코드로_짝짓고_조정된_최종입고량과_비교()
    {
        // 외대미니점 12/7 실제 모양 : 판매박사 바나나 6개, 포탈 감귤 1(조정 0) · 바나나 3→조정 6 · 과일_10 반품 2
        var row = Row(ReconcileStatus.금액다름, TradeKind.입고, D7, D7, 13140, 16290);
        var pan = new PanDayItems(new PanStoreDayItems("52317", "외대미니점", D7, 1, 13140,
            [new PanSlipLine(1, 502114, "바나나 3입", 6, 2190, 13140), new PanSlipLine(1, 999, "모르는 상품", 1, 1000, 1000)]), DateTime.Now);
        var sev = new SevDayItems("52317", D7, true, "", DateTime.Now,
            [W(0, Gyul, "스마일)감귤", 3150, warh: 1, st: "2"), W(1, Banana, "스마일)바나나3입", 2190, warh: 3, djs: 6, st: "2"),
             W(2, Tomato10, "스마일)야채/과일_10", 4350, rt: 2)]);
        var v = CloseDetailBuilder.Build(row, pan, sev, Barcodes);

        var banana = v.Lines.Single(l => l.Barcode == Banana);
        Assert.Equal((6m, 6), (banana.PanQty, banana.SevQty));
        Assert.False(banana.Differs);
        Assert.Contains("조정", banana.Note);
        Assert.DoesNotContain(v.Lines, l => l.Barcode == Tomato10);          // 반품만 있는 상품은 입고 상세에 안 나옴
        Assert.DoesNotContain(v.Lines, l => l.Barcode == Gyul);              // 조정으로 0이 된 상품(판매박사에도 없음)
        var unknown = v.Lines.Single(l => l.PanNames == "모르는 상품");
        Assert.Contains("바코드 미등록", unknown.Note);
        Assert.True(unknown.Differs);
        Assert.Equal(v.Lines[0], unknown);                                    // 다른 줄이 위로
    }

    [Fact]
    public void 반품_상세는_양수로_반품수량과_비교()
    {
        var row = Row(ReconcileStatus.금액다름, TradeKind.반품, D7, D7, -8700, -4350);
        var pan = new PanDayItems(new PanStoreDayItems("52317", "외대미니점", D7, 1, -8700,
            [new PanSlipLine(2, 502114, "바나나 3입", -2, 2190, -4380), new PanSlipLine(2, 502491, "감귤", -1, 3150, -3150)]) { Kind = TradeKind.반품 }, DateTime.Now);
        var sev = new SevDayItems("52317", D7, true, "", DateTime.Now,
            [W(0, Banana, "스마일)바나나3입", 2190, warh: 5, rt: 2, st: "1"), W(1, Gyul, "스마일)감귤", 3150, warh: 2, st: "1")]);
        var v = CloseDetailBuilder.Build(row, pan, sev, Barcodes);
        var banana = v.Lines.Single(l => l.Barcode == Banana);
        Assert.Equal((2m, 4380m, 2, 4380m), (banana.PanQty, banana.PanAmount, banana.SevQty, banana.SevAmount));
        var gyul = v.Lines.Single(l => l.Barcode == Gyul);
        Assert.Equal((1m, 0), (gyul.PanQty, gyul.SevQty));
        Assert.True(gyul.Differs);
    }

    [Fact]
    public void 포탈이_되풀이해_보낸_행은_전표별로_한번씩_셈()
    {
        // 2026-12-11 명동역점 12/2 실제 모양 : 결과 표 세븐 입고 318,220 / 반품 44,540
        const string Mix = "1171360100156";
        WarhItem R(string bc, int warh, int rt, string slip, int cost) => W(0, bc, "x", cost, warh: warh, rt: rt, st: "1") with { SlipNo = slip };
        var items = new[]
        {
            R(Banana, 30, 16, "I0002", 2190), R(Banana, 8, 16, "I0001", 2190),
            R(Mix, 8, 1, "I0002", 4750), R(Mix, 1, 1, "I0001", 4750), R(Mix, 1, 1, "I0001", 4750), R(Mix, 8, 1, "I0002", 4750),
            R(Gyul, 16, 0, "I0002", 3150),
        };
        var c = CloseDetailBuilder.CountByBarcode(items).ToDictionary(x => x.Key);
        Assert.Equal((38, 16, 2), (c[Banana].Base, c[Banana].Return, c[Banana].Slips));
        Assert.Equal((9, 2), (c[Mix].Base, c[Mix].Return));
        Assert.Equal((16, 0), (c[Gyul].Base, c[Gyul].Return));
        Assert.Equal(83220 + 42750 + 50400, c.Values.Sum(x => x.Base * x.First.CostPrice!.Value));
        Assert.Equal(35040 + 9500, c.Values.Sum(x => x.Return * x.First.CostPrice!.Value));
    }

    [Fact]
    public void 저장_안된_건이나_못받은_건은_안내()
    {
        var row = Row(ReconcileStatus.세븐에없음, TradeKind.입고, D7, null, 13140, null);
        var v = CloseDetailBuilder.Build(row, null, new SevDayItems("52317", D7, false, "로그인 실패", DateTime.Now, []), Barcodes);
        Assert.Contains(v.Notes, n => n.Contains("판매박사 품목을 저장하지"));
        Assert.Contains(v.Notes, n => n.Contains("로그인 실패"));
        Assert.Equal(D7, v.SevDate);
    }
}
