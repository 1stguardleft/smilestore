using SmileStore.Core;
using SmileStore.Core.Reconcile;
using SmileStore.Core.Storage;
using Xunit;

namespace SmileStore.Tests;

/// <summary>늦은 입력 짝짓기(3일)·다른 날 건과 직접 연결 (2026-12-16) 검증. 자료는 모두 합성.</summary>
public sealed class LateLinkTests : IDisposable
{
    private static DateOnly D(int month, int day) => new(2026, month, day);
    private static DateOnly D(int year, int month, int day) => new(year, month, day);

    private static PanRow Pan(string store, decimal amount, DateOnly date) => new(store, amount, date, "세븐일레븐");
    private static SevRow Sev(string code, decimal amount, DateOnly date, string kind = "입고")
        => new(code, "점포" + code, date, kind, 1, amount, null);

    private static ReconcileResult Run(IReadOnlyList<PanRow> pan, IReadOnlyList<SevRow> sev, ClosePeriod p, IReadOnlyCollection<ReconcileLink>? links = null)
        => new MatchReconcileEngine().Run(pan, sev, p, links);

    // 12/16 정산, 기준 출고일 12/14 → 세븐 12/1~12/14, 늦은 입력은 12/16(오늘)까지
    private static readonly ClosePeriod P14 = new(D(12, 16), D(12, 14));

    private readonly string _root;
    private readonly SmileDatabase _db;

    public LateLinkTests()
    {
        CoreBootstrap.Initialize();
        _root = Path.Combine(Path.GetTempPath(), "smilelink_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_root);
        _db = new SmileDatabase(Path.Combine(_root, "app.db"));
        _db.EnsureCreated();
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch { }
    }

    [Fact]
    public void 늦은입력_범위는_기준출고일_뒤_3일_오늘을_넘지_않음()
    {
        Assert.Equal(D(12, 14), P14.SevTo);
        Assert.Equal(D(12, 16), P14.SevFetchTo);                       // 14+3=17이지만 오늘(16일)까지
        Assert.Equal(D(12, 13), new ClosePeriod(D(12, 20), D(12, 10)).SevFetchTo);
        Assert.Equal(D(2027, 1, 3), new ClosePeriod(D(2027, 1, 5), D(12, 31)).SevFetchTo);   // 말일이면 다음 달 초까지
        Assert.Equal(D(11, 28), new ClosePeriod(D(12, 5), D(12, 3)).PanEarlyFrom);
    }

    [Fact]
    public void 판매박사_14일_반품이_세븐_15일_반품이면_일치()
    {
        var r = Run([Pan("A점 100", -5_000, D(12, 14))], [Sev("100", -5_000, D(12, 15), "반품"), Sev("100", 1_000, D(12, 3))], P14);
        var row = Assert.Single(r.Rows, x => x.Kind == TradeKind.반품);
        Assert.Equal(ReconcileStatus.일치, row.Status);
        Assert.Equal(D(12, 14), row.PanDate);
        Assert.Equal(D(12, 15), row.SevDate);
        Assert.Contains("늦게 입력된 세븐 건과 짝지음", row.Note);
        Assert.Equal(D(12, 14), r.DayOf(row));                       // 결과는 출고일(14일) 날짜에
    }

    [Fact]
    public void 늦은입력은_금액이_같을때만_짝짓고_나머지는_버림()
    {
        var r = Run(
            [Pan("A점 100", 5_000, D(12, 14))],
            [Sev("100", 4_000, D(12, 15)), Sev("100", 7_000, D(12, 16)), Sev("100", 1_000, D(12, 3))],
            P14);
        Assert.Equal(ReconcileStatus.세븐에없음, Assert.Single(r.Rows, x => x.PanDate == D(12, 14)).Status);
        Assert.DoesNotContain(r.Rows, x => x.SevDate > D(12, 14));   // 뒤 날짜 세븐 건은 확인 필요로 나오지 않음
    }

    [Fact]
    public void 기간안에_같은금액_세븐이_있으면_그쪽과_먼저_짝지음()
    {
        var r = Run([Pan("A점 100", 5_000, D(12, 13))], [Sev("100", 5_000, D(12, 13)), Sev("100", 5_000, D(12, 15))], P14);
        var row = Assert.Single(r.Rows);
        Assert.Equal(D(12, 13), row.SevDate);
    }

    [Fact]
    public void 말일_출고가_다음달_1일_입고면_말일_정산에서_일치()
    {
        var p = new ClosePeriod(D(2027, 1, 2), D(12, 31));
        var r = Run([Pan("A점 100", 8_000, D(12, 31)), Pan("A점 100", 1_000, D(12, 2))],
                    [Sev("100", 8_000, D(2027, 1, 1)), Sev("100", 1_000, D(12, 2))], p);
        Assert.Equal(ReconcileStatus.일치, Assert.Single(r.Rows, x => x.PanDate == D(12, 31)).Status);
    }

    [Fact]
    public void 다음달_정산에서는_지난달_말일_출고와_짝지어_1일_세븐이_확인필요로_안나옴()
    {
        var p = new ClosePeriod(D(2027, 1, 6), D(2027, 1, 5));
        var r = Run([Pan("A점 100", 8_000, D(12, 31)), Pan("A점 100", 1_000, D(2027, 1, 3)), Pan("A점 100", 9_999, D(12, 20))],
                    [Sev("100", 8_000, D(2027, 1, 1)), Sev("100", 1_000, D(2027, 1, 3))], p);
        var jan1 = Assert.Single(r.Rows, x => x.SevDate == D(2027, 1, 1));
        Assert.Equal(ReconcileStatus.일치, jan1.Status);
        Assert.Contains("지난달 출고가 이달에 입고됨", jan1.Note);
        Assert.DoesNotContain(r.Rows, x => x.Status.NeedsCheck());   // 짝 안 된 지난달 건(12/20)은 버림
        Assert.Equal(1_000m, r.Summary.PanSum);                       // 합계는 이달 출고만
    }

    [Fact]
    public void 직접연결_후보는_같은점포_같은구분_앞뒤10일_금액가까운순()
    {
        var r = Run(
            [Pan("A점 100", -5_000, D(12, 10))],
            [Sev("100", -4_800, D(12, 12), "반품"), Sev("100", -5_100, D(12, 13), "반품"), Sev("100", -4_950, D(12, 1), "반품"),
             Sev("100", 3_000, D(12, 11)), Sev("200", -5_000, D(12, 11), "반품")],
            P14);
        var pan = Assert.Single(r.Rows, x => x.PanDate == D(12, 10));
        Assert.Equal(ReconcileStatus.세븐에없음, pan.Status);
        var c = ReconcileLinks.Candidates(r.Rows, pan);
        // 금액 차이 50원(12/1, 9일 전 : 10일 안, 2026-12-17) → 100원 → 200원 순, 다른 점포는 빠짐.
        // 세븐 입고 12/11(+3,000)은 서로 지우기 후보로 맨 뒤(연결 뒤 차이 −2,000, 2026-12-17)
        Assert.Equal([D(12, 1), D(12, 13), D(12, 12), D(12, 11)], c.Select(x => x.SevDate!.Value));
        Assert.True(ReconcileLinks.IsOffsetCandidate(pan, c[3]));
        Assert.False(ReconcileLinks.IsOffsetCandidate(pan, c[0]));
        Assert.Equal(10, ReconcileLinks.CandidateDays);
    }

    [Fact]
    public void 직접연결은_다음_정산에도_한건으로_묶이고_확인필요에서_빠짐()
    {
        var pan = new[] { Pan("A점 100", -5_000, D(12, 10)) };
        var sev = new[] { Sev("100", -4_800, D(12, 12), "반품") };
        var first = Run(pan, sev, P14);
        var p = Assert.Single(first.Rows, x => x.PanDate is not null);
        var s = Assert.Single(first.Rows, x => x.SevDate is not null);
        var link = new ReconcileLink(p.PanKey!, s.SevKey!);

        var again = Run(pan, sev, new ClosePeriod(D(12, 17), D(12, 15)), [link]);
        var row = Assert.Single(again.Rows);
        Assert.Equal(ReconcileStatus.연결함, row.Status);
        Assert.Equal(200m, row.Diff);
        Assert.Equal(0, again.Summary.CheckCount);
        Assert.Equal(1, again.Summary.OkCount);

        var (p2, s2) = ReconcileLinks.Split(row);
        Assert.Equal(p.PanKey, p2.PanKey);
        Assert.Equal(s.SevKey, s2.SevKey);
        Assert.Equal(ReconcileStatus.세븐에없음, p2.Status);
        Assert.Equal(ReconcileStatus.판매박사에없음, s2.Status);
    }

    [Fact]
    public void 저장소_연결하면_조회도_한건_풀면_다시_두건()
    {
        var repo = new CloseRepository(_db);
        var result = Run([Pan("A점 100", -5_000, D(12, 10)), Pan("A점 100", 1_000, D(12, 3))],
                         [Sev("100", -5_000, D(12, 11), "반품"), Sev("100", 1_000, D(12, 3))],
                         new ClosePeriod(D(12, 11), D(12, 10)));   // 12/11 정산이라 11일 반품은 늦은 입력 범위(=오늘)
        // 늦은 입력이 같은 금액이라 이미 일치 → 연결할 건 없음
        Assert.DoesNotContain(result.Rows, x => x.Status.NeedsCheck());

        var r2 = Run([Pan("A점 100", -5_000, D(12, 10)), Pan("A점 100", 1_000, D(12, 3))],
                     [Sev("100", -4_000, D(12, 9), "반품"), Sev("100", 1_000, D(12, 3))], new ClosePeriod(D(12, 11), D(12, 10)));
        repo.SaveResult(r2, null);
        var pan = Assert.Single(r2.Rows, ReconcileLinks.IsPanOnly);
        var sev = Assert.Single(r2.Rows, ReconcileLinks.IsSevOnly);
        var linked = repo.Link(D(12, 10), pan, sev, "12/10 반품 ↔ 세븐 12/9 반품 (직접 연결)");
        Assert.Equal(ReconcileStatus.연결함, linked.Status);

        var days = repo.LoadDays(D(12, 1), D(12, 31));
        var rows = days.SelectMany(d => d.Result.Rows).ToList();
        Assert.Single(rows, x => x.Status == ReconcileStatus.연결함);
        Assert.DoesNotContain(rows, x => x.Status.NeedsCheck());
        Assert.All(repo.GetMonthStatuses(2026, 12).Values, st => Assert.Equal(0, st.CheckCount));   // 홈 달력도 확인 필요 0

        repo.Unlink(D(12, 10), linked);
        rows = repo.LoadDays(D(12, 1), D(12, 31)).SelectMany(d => d.Result.Rows).ToList();
        Assert.Equal(2, rows.Count(x => x.Status.NeedsCheck()));
        Assert.Contains(repo.GetMonthStatuses(2026, 12).Values, st => st.CheckCount > 0);
    }

    // ---- 세븐끼리 지우기 (2026-12-17) : 세븐 1일 반품을 점주가 10일 입고로 되돌림 ----

    [Fact]
    public void 세븐건_후보에는_반대구분_세븐건도_나오고_합계0이_먼저()
    {
        var r = Run([Pan("A점 100", 5_000, D(12, 3))],
                    [Sev("100", -11_690, D(12, 1), "반품"), Sev("100", 11_690, D(12, 10)), Sev("100", 9_000, D(12, 9)),
                     Sev("100", -500, D(12, 2), "반품"), Sev("200", 11_690, D(12, 10))],
                    P14);
        var ret = Assert.Single(r.Rows, x => x.SevDate == D(12, 1));
        var c = ReconcileLinks.Candidates(r.Rows, ret);
        // 입고 12/10(합계 0) → 세븐 12/9(−2,690) → 판매박사만 있는 12/3 입고(−16,690) 순, 같은 구분(반품 12/2)·다른 점포는 빠짐
        Assert.Equal([D(12, 10), D(12, 9), D(12, 3)], c.Select(x => (x.SevDate ?? x.PanDate)!.Value));
        Assert.All(c, x => Assert.Equal(TradeKind.입고, x.Kind));
        Assert.Equal(0m, ReconcileLinks.RemainDiff(ret, c[0]));
    }

    [Fact]
    public void 세븐끼리_연결은_두줄_모두_연결함이고_다음_정산에도_이어짐()
    {
        IReadOnlyList<SevRow> sev = [Sev("100", -11_690, D(12, 1), "반품"), Sev("100", 11_690, D(12, 10))];
        var r = Run([], sev, P14);
        Assert.Equal(2, r.Rows.Count(x => x.Status.NeedsCheck()));
        var link = new ReconcileLink("100|반품|S|2026-12-01", "100|입고|S|2026-12-10");
        Assert.True(ReconcileLinks.IsOffsetLink(link));

        var r2 = Run([], sev, P14, [link]);
        Assert.Equal(2, r2.Rows.Count);
        Assert.All(r2.Rows, x => Assert.Equal(ReconcileStatus.연결함, x.Status));
        Assert.All(r2.Rows, x => Assert.True(ReconcileLinks.IsOffset(x)));
        Assert.Contains("서로 지움", r2.Rows[0].Note);
        Assert.Equal(0m, r2.Summary.SevSum);
        Assert.Equal(0, r2.Summary.CheckCount);

        // 저장된 결과를 되돌리면 원래 두 건
        var back = ReconcileLinks.Unapply(r2.Rows);
        Assert.Equal(2, back.Count(ReconcileLinks.IsSevOnly));
    }

    [Fact]
    public void 저장소_세븐끼리_연결하고_풀기()
    {
        var repo = new CloseRepository(_db);
        var r = Run([Pan("A점 100", 1_000, D(12, 3))], [Sev("100", -11_690, D(12, 1), "반품"), Sev("100", 11_690, D(12, 10)), Sev("100", 1_000, D(12, 3))], P14);
        repo.SaveResult(r, null);
        var ret = Assert.Single(r.Rows, x => x.Kind == TradeKind.반품);
        var inn = Assert.Single(r.Rows, x => x.SevDate == D(12, 10));
        var (a, b) = repo.LinkOffset(D(12, 1), ret, inn, "세븐 12/1 반품 ↔ 세븐 12/10 입고 서로 지움 (직접 연결)");
        Assert.True(ReconcileLinks.IsOffset(a) && ReconcileLinks.IsOffset(b));

        var rows = repo.LoadDays(D(12, 1), D(12, 31)).SelectMany(d => d.Result.Rows).ToList();
        Assert.Equal(2, rows.Count(ReconcileLinks.IsOffset));
        Assert.DoesNotContain(rows, x => x.Status.NeedsCheck());
        Assert.All(repo.GetMonthStatuses(2026, 12).Values, st => Assert.Equal(0, st.CheckCount));   // 홈 달력도 확인 필요 0

        // 다음 정산(엔진)에서도 연결이 이어짐
        var again = Run([Pan("A점 100", 1_000, D(12, 3))], [Sev("100", -11_690, D(12, 1), "반품"), Sev("100", 11_690, D(12, 10)), Sev("100", 1_000, D(12, 3))],
                        P14, repo.GetLinks());
        Assert.Equal(2, again.Rows.Count(ReconcileLinks.IsOffset));

        var (row, partner) = repo.UnlinkOffset(D(12, 10), b);
        Assert.Equal("100|반품|S|2026-12-01", partner);
        Assert.True(ReconcileLinks.IsSevOnly(row));
        Assert.Empty(repo.GetLinks());
        rows = repo.LoadDays(D(12, 1), D(12, 31)).SelectMany(d => d.Result.Rows).ToList();
        Assert.Equal(2, rows.Count(x => x.Status.NeedsCheck()));
        Assert.Contains(repo.GetMonthStatuses(2026, 12).Values, st => st.CheckCount > 0);
    }

    [Fact]
    public void 같은날_입고차이와_반품차이가_서로_지워지면_연결()
    {
        // 반품 품목을 세븐 입고에도 넣고 반품도 두 번 잡힘 : 입고 +2,000, 반품 −2,000 (합성 자료)
        var r = Run([Pan("A점 100", 10_000, D(12, 2)), Pan("A점 100", -2_000, D(12, 2))],
                    [Sev("100", 12_000, D(12, 2)), Sev("100", -4_000, D(12, 2), "반품")], P14);
        var inn = Assert.Single(r.Rows, x => x.Kind == TradeKind.입고);
        var ret = Assert.Single(r.Rows, x => x.Kind == TradeKind.반품);
        Assert.Equal(ReconcileStatus.금액다름, inn.Status);
        Assert.True(ReconcileLinks.CanStart(inn));
        var c = Assert.Single(ReconcileLinks.Candidates(r.Rows, inn));
        Assert.Same(ret, c);
        Assert.True(ReconcileLinks.IsOffsetCandidate(inn, c));
        Assert.Equal(0m, ReconcileLinks.RemainDiff(inn, c));

        var repo = new CloseRepository(_db);
        repo.SaveResult(r, null);
        var (a, b) = repo.LinkOffset(D(12, 2), inn, ret, "서로 지움");
        Assert.True(ReconcileLinks.IsOffset(a) && ReconcileLinks.IsOffset(b));
        Assert.Equal(10_000m, a.PanAmount);   // 금액은 그대로
        var rows = repo.LoadDays(D(12, 1), D(12, 31)).SelectMany(d => d.Result.Rows).ToList();
        Assert.Equal(2, rows.Count(ReconcileLinks.IsOffset));
        Assert.All(repo.GetMonthStatuses(2026, 12).Values, st => Assert.Equal(0, st.CheckCount));

        // 다음 정산에도 이어짐
        var again = Run([Pan("A점 100", 10_000, D(12, 2)), Pan("A점 100", -2_000, D(12, 2))],
                        [Sev("100", 12_000, D(12, 2)), Sev("100", -4_000, D(12, 2), "반품")], P14, repo.GetLinks());
        Assert.Equal(2, again.Rows.Count(ReconcileLinks.IsOffset));
        Assert.Equal(0, again.Summary.CheckCount);

        // 풀면 다시 금액 불일치 두 건
        var (row, partner) = repo.UnlinkOffset(D(12, 2), a);
        Assert.Equal(ReconcileStatus.금액다름, row.Status);
        Assert.NotNull(partner);
        rows = repo.LoadDays(D(12, 1), D(12, 31)).SelectMany(d => d.Result.Rows).ToList();
        Assert.Equal(2, rows.Count(x => x.Status == ReconcileStatus.금액다름));
        Assert.Contains(repo.GetMonthStatuses(2026, 12).Values, st => st.CheckCount > 0);
    }
}
