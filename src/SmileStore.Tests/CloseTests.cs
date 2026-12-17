using ClosedXML.Excel;
using SmileStore.Core;
using SmileStore.Core.Excel;
using SmileStore.Core.Portal;
using SmileStore.Core.Reconcile;
using SmileStore.Core.Storage;
using Xunit;

namespace SmileStore.Tests;

public sealed class CloseTests : IDisposable
{
    private readonly string _root;
    private readonly SmileDatabase _db;

    public CloseTests()
    {
        CoreBootstrap.Initialize();
        _root = Path.Combine(Path.GetTempPath(), "smileclose_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_root);
        _db = new SmileDatabase(Path.Combine(_root, "app.db"));
        _db.EnsureCreated();
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch { }
    }

    /// <summary>예전 하루치 방식 결과 모양(출고일·입고일 없는 행). 예전 기록의 메모를 읽는 경로 검증용.</summary>
    private static ReconcileResult SampleResult() => new()
    {
        CloseDate = new DateOnly(2026, 11, 27),
        Summary = new ReconcileSummary { Total = 1, CheckCount = 1, PanSum = 10000, SevSum = 9000 },
        Rows =
        [
            new ReconcileRow
            {
                Status = ReconcileStatus.금액다름, StoreCode = "100", StoreName = "A", Kind = TradeKind.입고,
                PanAmount = 10000, SevAmount = 9000, Diff = -1000, Quantity = 1, Note = "",
            },
        ],
    };

    [Fact]
    public void 결과저장_후_재정산해도_확인메모_유지()
    {
        var repo = new CloseRepository(_db);
        var result = SampleResult();
        var date = result.CloseDate;

        repo.SaveResult(result, new DateTime(2026, 11, 27, 9, 0, 0));
        repo.SaveMemo(date, "100", TradeKind.입고, "점주 반품 누락 확인");

        // 같은 날짜 재정산
        var again = SampleResult();
        repo.SaveResult(again, new DateTime(2026, 11, 27, 10, 0, 0));

        // 메모 유지되어 적용됨
        repo.ApplyMemos(date, again.Rows);
        Assert.Equal("점주 반품 누락 확인", again.Rows.Single().Memo);
    }

    [Fact]
    public void 누적방식_같은건_메모는_다음_기준출고일_결과에도_이어짐()
    {
        var repo = new CloseRepository(_db);
        var engine = new MatchReconcileEngine();
        var pan = new[] { new PanRow("A 100", 10000, new DateOnly(2026, 12, 2), "세븐일레븐") };
        var sev = new[] { new SevRow("100", "A점", new DateOnly(2026, 12, 2), "입고", 1, 9000, null) };

        var first = engine.Run(pan, sev, new ClosePeriod(new DateOnly(2026, 12, 3), new DateOnly(2026, 12, 2)));
        repo.SaveResult(first, null);
        repo.SaveMemo(first.CloseDate, first.Rows.Single(), "점주에게 확인 중");

        // 다음 날 정산(기준 출고일 12/3) : 같은 건이 다시 나오면 메모가 보인다
        var next = engine.Run(pan, sev, new ClosePeriod(new DateOnly(2026, 12, 4), new DateOnly(2026, 12, 3)));
        repo.SaveResult(next, null);
        repo.ApplyMemos(next.CloseDate, next.Rows);
        Assert.Equal("점주에게 확인 중", next.Rows.Single().Memo);

        // 메모만 적고 처리는 확인 전 → 달력에는 여전히 확인 필요 (2026-12-14 변경)
        var st = repo.GetMonthStatuses(2026, 12);
        Assert.Equal(1, st[new DateOnly(2026, 12, 2)].CheckCount);
    }

    [Fact]
    public void 메모_삭제하면_다시_불러와도_비어있고_달력은_메모와_관계없이_확인필요()
    {
        var repo = new CloseRepository(_db);
        var engine = new MatchReconcileEngine();
        var pan = new[] { new PanRow("A 100", 10000, new DateOnly(2026, 12, 2), "세븐일레븐") };
        var sev = new[] { new SevRow("100", "A점", new DateOnly(2026, 12, 2), "입고", 1, 9000, null) };
        var result = engine.Run(pan, sev, new ClosePeriod(new DateOnly(2026, 12, 3), new DateOnly(2026, 12, 2)));
        repo.SaveResult(result, null);
        var row = result.Rows.Single();

        repo.SaveMemo(result.CloseDate, row, "점주 확인 중");
        Assert.Equal(1, repo.GetMonthStatuses(2026, 12)[new DateOnly(2026, 12, 2)].CheckCount);

        repo.DeleteMemo(result.CloseDate, row);
        Assert.Equal("", row.Memo);

        var again = engine.Run(pan, sev, new ClosePeriod(new DateOnly(2026, 12, 3), new DateOnly(2026, 12, 2)));
        repo.ApplyMemos(again.CloseDate, again.Rows);
        Assert.Equal("", again.Rows.Single().Memo);
        Assert.Equal(1, repo.GetMonthStatuses(2026, 12)[new DateOnly(2026, 12, 2)].CheckCount);
    }

    [Fact]
    public void 정산_뒤_포탈에_입고를_넣으면_달력에서_확인필요에서_빠진다()
    {
        var repo = new CloseRepository(_db);
        var engine = new MatchReconcileEngine();
        var pan = new[] { new PanRow("A 0100", 10000, new DateOnly(2026, 12, 2), "세븐일레븐") };
        var sev = new[] { new SevRow("200", "B점", new DateOnly(2026, 12, 2), "입고", 1, 5000, null) };
        var result = engine.Run(pan, sev, new ClosePeriod(new DateOnly(2026, 12, 3), new DateOnly(2026, 12, 2)));
        repo.SaveResult(result, null);
        Assert.Equal(ReconcileStatus.세븐에없음, result.Rows.Single(r => r.StoreCode == "100").Status);
        var day = new DateOnly(2026, 12, 2);
        Assert.Equal(2, repo.GetMonthStatuses(2026, 12)[day].CheckCount);   // 100 세븐 미존재 + 200 판매박사 미존재

        var inputs = new PortalInputRepository(_db);
        var q = WarhQuery.ForDate("100", "A점", day, new DateOnly(2026, 12, 3));
        WarhChange[] changes = [new(0, "1171360100613", "091530", "스마일)바나나3입", 0, 4)];
        // 정산보다 앞서 넣은 기록은 그 정산이 이미 반영한 것이므로 빼지 않음
        inputs.Record(DateTime.Now.AddHours(-1), q, changes, true, null, false);
        Assert.Equal(2, repo.GetMonthStatuses(2026, 12)[day].CheckCount);
        // 실패한 입력도 빼지 않음
        inputs.Record(DateTime.Now.AddMinutes(1), q, changes, false, "오류", false);
        Assert.Equal(2, repo.GetMonthStatuses(2026, 12)[day].CheckCount);
        // 정산 뒤 성공 → 처리한 것
        inputs.Record(DateTime.Now.AddMinutes(2), q, changes, true, null, false);
        Assert.Equal(1, repo.GetMonthStatuses(2026, 12)[day].CheckCount);
    }

    [Fact]
    public void 확인완료_체크는_다음정산에도_이어지고_달력에서_확인필요에서_빠진다()
    {
        var repo = new CloseRepository(_db);
        var engine = new MatchReconcileEngine();
        var pan = new[] { new PanRow("A 100", 10000, new DateOnly(2026, 12, 2), "세븐일레븐") };
        var sev = new[] { new SevRow("100", "A점", new DateOnly(2026, 12, 2), "입고", 1, 9000, null) };
        var result = engine.Run(pan, sev, new ClosePeriod(new DateOnly(2026, 12, 3), new DateOnly(2026, 12, 2)));
        repo.SaveResult(result, null);
        var row = result.Rows.Single();
        Assert.Equal(1, repo.GetMonthStatuses(2026, 12)[new DateOnly(2026, 12, 2)].CheckCount);

        repo.SetConfirmed(result.CloseDate, row, true);
        Assert.Equal(0, repo.GetMonthStatuses(2026, 12)[new DateOnly(2026, 12, 2)].CheckCount);

        // 메모를 쓰고 지워도 확인 완료는 남는다
        repo.SaveMemo(result.CloseDate, row, "확인함");
        repo.DeleteMemo(result.CloseDate, row);

        var next = engine.Run(pan, sev, new ClosePeriod(new DateOnly(2026, 12, 4), new DateOnly(2026, 12, 3)));
        repo.SaveResult(next, null);
        repo.ApplyMemos(next.CloseDate, next.Rows);
        Assert.True(next.Rows.Single().Confirmed);
        Assert.Equal("", next.Rows.Single().Memo);
        Assert.Equal(0, repo.GetMonthStatuses(2026, 12)[new DateOnly(2026, 12, 2)].CheckCount);

        repo.SetConfirmed(next.CloseDate, next.Rows.Single(), false);
        Assert.Equal(1, repo.GetMonthStatuses(2026, 12)[new DateOnly(2026, 12, 2)].CheckCount);
    }

    [Fact]
    public void 내_확인건은_다음정산에도_이어지고_확인필요_건수와_관계없다()
    {
        var repo = new CloseRepository(_db);
        var engine = new MatchReconcileEngine();
        var pan = new[] { new PanRow("A 100", 10000, new DateOnly(2026, 12, 2), "세븐일레븐") };
        var sev = new[] { new SevRow("100", "A점", new DateOnly(2026, 12, 2), "입고", 1, 9000, null) };
        var result = engine.Run(pan, sev, new ClosePeriod(new DateOnly(2026, 12, 3), new DateOnly(2026, 12, 2)));
        repo.SaveResult(result, null);
        repo.SetMine(result.CloseDate, result.Rows.Single(), true);
        repo.SaveMemo(result.CloseDate, result.Rows.Single(), "내가 전화함");
        Assert.Equal(1, repo.GetMonthStatuses(2026, 12)[new DateOnly(2026, 12, 2)].CheckCount);

        var next = engine.Run(pan, sev, new ClosePeriod(new DateOnly(2026, 12, 4), new DateOnly(2026, 12, 3)));
        repo.SaveResult(next, null);
        repo.ApplyMemos(next.CloseDate, next.Rows);
        Assert.True(next.Rows.Single().Mine);
        Assert.False(next.Rows.Single().Confirmed);
        Assert.Equal("내가 전화함", next.Rows.Single().Memo);

        repo.SetMine(next.CloseDate, next.Rows.Single(), false);
        var again = engine.Run(pan, sev, new ClosePeriod(new DateOnly(2026, 12, 4), new DateOnly(2026, 12, 3)));
        repo.ApplyMemos(again.CloseDate, again.Rows);
        Assert.False(again.Rows.Single().Mine);
    }

    [Fact]
    public void 짝이_바뀌어도_메모는_이어지고_상태는_대사결과대로()
    {
        var repo = new CloseRepository(_db);
        var engine = new MatchReconcileEngine();
        DateOnly D(int d) => new(2026, 12, d);
        var pan = new[] { new PanRow("A 100", 10000, D(2), "세븐일레븐") };
        var sevOther = new SevRow("900", "Z점", D(2), "입고", 1, 1000, null); // 세븐 자료가 비지 않게

        // 12/3 정산 : 세븐에 아직 없음 → 메모
        var first = engine.Run(pan, [sevOther], new ClosePeriod(D(3), D(2)));
        repo.SaveResult(first, null);
        var row1 = first.Rows.Single(r => r.StoreCode == "100");
        Assert.Equal(ReconcileStatus.세븐에없음, row1.Status);
        repo.SaveMemo(first.CloseDate, row1, "점주 입고 누락, 전화함");

        // 12/4 정산 : 점주가 12/3 입고로 넣어 짝이 맞음 → 상태는 일치, 메모는 이어짐
        var sev = new[] { sevOther, new SevRow("100", "A점", D(3), "입고", 1, 10000, null) };
        var next = engine.Run(pan, sev, new ClosePeriod(D(4), D(3)));
        repo.SaveResult(next, null);
        repo.ApplyMemos(next.CloseDate, next.Rows);
        var row2 = next.Rows.Single(r => r.StoreCode == "100");
        Assert.Equal(ReconcileStatus.일치, row2.Status);
        Assert.Equal("점주 입고 누락, 전화함", row2.Memo);
    }

    [Fact]
    public void 확인완료는_새로_짝이된_쪽이_확인되지_않았으면_다시_확인필요()
    {
        var repo = new CloseRepository(_db);
        var engine = new MatchReconcileEngine();
        DateOnly D(int d) => new(2026, 12, d);
        var sev = new[] { new SevRow("100", "A점", D(2), "입고", 1, 9000, null) };

        // 판매박사 전표 없음 → 확인 완료 체크
        var first = engine.Run([new PanRow("B 200", 5000, D(2), "세븐일레븐")], sev, new ClosePeriod(D(3), D(2)));
        repo.SaveResult(first, null);
        repo.SetConfirmed(first.CloseDate, first.Rows.Single(r => r.StoreCode == "100"), true);

        // 판매박사 전표가 금액이 다르게 들어옴 → 금액 불일치(새 문제)는 확인 완료로 덮지 않음
        var pan = new[] { new PanRow("B 200", 5000, D(2), "세븐일레븐"), new PanRow("A 100", 10000, D(2), "세븐일레븐") };
        var next = engine.Run(pan, sev, new ClosePeriod(D(4), D(3)));
        repo.SaveResult(next, null);
        repo.ApplyMemos(next.CloseDate, next.Rows);
        var row = next.Rows.Single(r => r.StoreCode == "100");
        Assert.Equal(ReconcileStatus.금액다름, row.Status);
        Assert.False(row.Confirmed);
        // 12/2 확인 필요 : A점 금액 불일치 + B점 세븐에 없음 = 2건
        Assert.Equal(2, repo.GetMonthStatuses(2026, 12)[D(2)].CheckCount);

        // 이 행을 확인 완료하면 두 쪽 모두 확인 → 달력에서도 빠짐(B점만 남음)
        repo.SetConfirmed(next.CloseDate, row, true);
        Assert.Equal(1, repo.GetMonthStatuses(2026, 12)[D(2)].CheckCount);
    }

    [Fact]
    public void 예전_메모키는_판매박사쪽_세븐쪽_키로_옮겨진다()
    {
        using (var conn = _db.OpenConnection())
        using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = """
                INSERT INTO close_item_memo (memo_key, store_code, kind, memo, close_date, updated_at, confirmed)
                VALUES ('100|입고|20261202|20261203|10000|9000', '100', '입고', '예전 메모', '2026-12-03', '2026-12-03 10:00:00', 0)
                """;
            cmd.ExecuteNonQuery();
        }
        _db.EnsureCreated(); // 프로그램 시작 때처럼

        var row = new ReconcileRow
        {
            Status = ReconcileStatus.금액다름, StoreCode = "100", StoreName = "A점", Kind = TradeKind.입고,
            PanDate = new DateOnly(2026, 12, 2), SevDate = new DateOnly(2026, 12, 3), PanAmount = 10000, SevAmount = 9000, Diff = -1000,
        };
        new CloseRepository(_db).ApplyMemos(new DateOnly(2026, 12, 3), [row]);
        Assert.Equal("예전 메모", row.Memo);

        using var c2 = _db.OpenConnection();
        using var q = c2.CreateCommand();
        q.CommandText = "SELECT COUNT(*) FROM close_item_memo WHERE memo_key LIKE '%|20261202|%'";
        Assert.Equal(0L, (long)q.ExecuteScalar()!);
    }

    [Fact]
    public void 홈달력_확인필요는_누적이_아니라_날짜별로_나눠_센다()
    {
        var repo = new CloseRepository(_db);
        var engine = new MatchReconcileEngine();
        DateOnly D(int d) => new(2026, 12, d);

        // 12/2 : 확인 필요 1건(금액 불일치), 일치 1건 / 12/3 : 확인 필요 2건
        var pan = new List<PanRow>
        {
            new("A 100", 10000, D(2), "세븐일레븐"),
            new("B 200", 5000, D(2), "세븐일레븐"),
            new("C 300", 7000, D(3), "세븐일레븐"),
            new("D 400", 8000, D(3), "세븐일레븐"),
        };
        var sev = new List<SevRow>
        {
            new("100", "A점", D(2), "입고", 1, 9000, null),
            new("200", "B점", D(2), "입고", 1, 5000, null),
            new("500", "E점", D(4), "입고", 1, 3000, null), // 기준 출고일(12/3) 뒤 입고 → 안 봄 (2026-12-16)
        };

        // 12/3 정산(기준 출고일 12/2) → 12/4 정산(기준 출고일 12/3)
        repo.SaveResult(engine.Run(pan.Where(p => p.Date <= D(2)).ToList(), sev, new ClosePeriod(D(3), D(2))), null);
        repo.SaveResult(engine.Run(pan, sev, new ClosePeriod(D(4), D(3))), null);

        var st = repo.GetMonthStatuses(2026, 12);
        Assert.Equal(1, st[D(2)].CheckCount);
        Assert.Equal(2, st[D(2)].Total);
        Assert.Equal(2, st[D(3)].CheckCount);
        Assert.Equal(2, st[D(3)].Total);
        Assert.False(st.ContainsKey(D(4)));
    }

    [Fact]
    public void 결과저장_같은날짜_중복되지_않고_교체()
    {
        var repo = new CloseRepository(_db);
        repo.SaveResult(SampleResult(), null);
        repo.SaveResult(SampleResult(), null);

        using var conn = _db.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT COUNT(*) FROM close_run WHERE close_date = '2026-11-27'";
        Assert.Equal(1L, (long)cmd.ExecuteScalar()!);
    }

    [Fact]
    public void 일정산조회_DB에서_날짜별로_읽으면_최근_결과를_나눈_것과_같다()
    {
        var repo = new CloseRepository(_db);
        var engine = new MatchReconcileEngine();
        DateOnly D(int d) => new(2026, 12, d);
        var pan = new List<PanRow>
        {
            new("A 100", 10000, D(2), "세븐일레븐"),
            new("B 200", 5000, D(2), "세븐일레븐"),
            new("C 300", 7000, D(3), "세븐일레븐"),
        };
        var sev = new List<SevRow>
        {
            new("100", "A점", D(2), "입고", 1, 9000, null),
            new("200", "B점", D(3), "입고", 2, 5000, D(4)),
            new("500", "E점", D(4), "입고", 1, 3000, null), // 기준 출고일 뒤 입고 → 안 봄 (2026-12-16)
        };

        // 앞선 정산(기준 출고일 12/2) → 최근 정산(기준 출고일 12/3). 조회는 최근 결과를 날짜별로 나눈 것
        repo.SaveResult(engine.Run(pan.Where(p => p.Date <= D(2)).ToList(), sev, new ClosePeriod(D(3), D(2))), null);
        var latest = engine.Run(pan, sev, new ClosePeriod(D(5), D(3)));
        repo.SaveResult(latest, new DateTime(2026, 12, 5, 8, 30, 0));
        var expected = latest.SplitByDay();

        var days = repo.LoadDays(D(1), D(31));

        Assert.Equal(expected.Select(x => x.CloseDate), days.Select(x => x.Date));
        foreach (var (e, a) in expected.Zip(days))
        {
            Assert.Equal(new DateTime(2026, 12, 5, 8, 30, 0), a.PanmaeDbTime);
            Assert.Equal(D(5), a.Result.Period!.SettleDate);
            Assert.Equal(e.Summary, a.Result.Summary);
            Assert.Equal(e.Rows.Count, a.Result.Rows.Count);
            for (int i = 0; i < e.Rows.Count; i++)
            {
                var x = e.Rows[i];
                var y = a.Result.Rows[i];
                Assert.Equal((x.Status, x.StoreCode, x.StoreName, x.Kind, x.PanDate, x.SevDate, x.PanAmount, x.SevAmount, x.Diff, x.Quantity, x.AdjustDate, x.Note),
                             (y.Status, y.StoreCode, y.StoreName, y.Kind, y.PanDate, y.SevDate, y.PanAmount, y.SevAmount, y.Diff, y.Quantity, y.AdjustDate, y.Note));
                Assert.Equal(x.MemoKey, y.MemoKey); // 조회 화면에서 메모 저장·삭제가 같은 건으로 이어지도록
            }
        }

        // 기간 조회·최근 결과 날짜
        Assert.Single(repo.LoadDays(D(3), D(3)));
        Assert.Empty(repo.LoadDays(D(10), D(20)));
        Assert.Equal(D(3), repo.LatestDay(D(31)));   // 12/4 입고는 기준 출고일(12/3) 뒤라 안 봄 (2026-12-16)
        Assert.Equal(D(2), repo.LatestDay(D(2)));
        Assert.Null(repo.LatestDay(D(1)));
    }

    [Fact]
    public void 일정산조회_예전_하루치_결과도_읽고_메모를_붙일_수_있다()
    {
        var repo = new CloseRepository(_db);
        var result = SampleResult();
        repo.SaveResult(result, null);
        repo.SaveMemo(result.CloseDate, "100", TradeKind.입고, "예전 메모");

        var day = Assert.Single(repo.LoadDays(new DateOnly(2026, 11, 1), new DateOnly(2026, 11, 30)));
        Assert.Equal(new DateOnly(2026, 11, 27), day.Date);
        Assert.Null(day.Result.Period);
        repo.ApplyMemos(day.Date, day.Result.Rows);
        Assert.Equal("예전 메모", Assert.Single(day.Result.Rows).Memo);
    }

    [Fact]
    public void 결과엑셀_생성_결과시트만()
    {
        var result = SampleResult();
        var outPath = Path.Combine(_root, "완료", "일정산결과_2026-11-27.xlsx");

        ResultExcelWriter.Write(outPath, result, new DateTime(2026, 11, 27, 9, 0, 0), "2026-11-27 (금) 건");

        Assert.True(File.Exists(outPath));
        using var wb = new XLWorkbook(outPath);
        Assert.Equal(["결과"], wb.Worksheets.Select(w => w.Name).ToArray());
        // 요약 '전체'=1, 상세에 금액 다름 상태 존재
        var ws = wb.Worksheet("결과");
        Assert.Contains("일정산 결과", ws.Cell(1, 1).GetString());
        var hr = ResultExcelWriter.DetailHeaderRow(ws)!.Value;
        Assert.Equal("금액 불일치", ws.Cell(hr + 1, 1).GetString());
        Assert.Equal("확인메모 (원인/조치)", ws.Cell(hr, 13).GetString());
    }
}
