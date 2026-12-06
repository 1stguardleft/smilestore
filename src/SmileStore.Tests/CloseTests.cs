using ClosedXML.Excel;
using SmileStore.Core;
using SmileStore.Core.Excel;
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

    private static ReconcileResult SampleResult()
    {
        var engine = new ReconcileEngine();
        var pan = new[] { new PanRow("A 100", 10000, new DateOnly(2026, 11, 27), "세븐일레븐") };
        var sev = new[] { new SevRow("100", "A점", new DateOnly(2026, 11, 27), "입고", 1, 9000, null) };
        return engine.Run(pan, sev);
    }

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

        // 메모가 들어갔으므로 달력의 '확인 필요(메모 없음)'는 0건
        var st = repo.GetMonthStatuses(2026, 12);
        Assert.Equal(0, st[new DateOnly(2026, 12, 3)].CheckCount);
    }

    [Fact]
    public void 메모_삭제하면_다시_불러와도_비어있고_달력도_확인필요로_돌아간다()
    {
        var repo = new CloseRepository(_db);
        var engine = new MatchReconcileEngine();
        var pan = new[] { new PanRow("A 100", 10000, new DateOnly(2026, 12, 2), "세븐일레븐") };
        var sev = new[] { new SevRow("100", "A점", new DateOnly(2026, 12, 2), "입고", 1, 9000, null) };
        var result = engine.Run(pan, sev, new ClosePeriod(new DateOnly(2026, 12, 3), new DateOnly(2026, 12, 2)));
        repo.SaveResult(result, null);
        var row = result.Rows.Single();

        repo.SaveMemo(result.CloseDate, row, "점주 확인 중");
        Assert.Equal(0, repo.GetMonthStatuses(2026, 12)[new DateOnly(2026, 12, 2)].CheckCount);

        repo.DeleteMemo(result.CloseDate, row);
        Assert.Equal("", row.Memo);

        var again = engine.Run(pan, sev, new ClosePeriod(new DateOnly(2026, 12, 3), new DateOnly(2026, 12, 2)));
        repo.ApplyMemos(again.CloseDate, again.Rows);
        Assert.Equal("", again.Rows.Single().Memo);
        Assert.Equal(1, repo.GetMonthStatuses(2026, 12)[new DateOnly(2026, 12, 2)].CheckCount);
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
            new("500", "E점", D(4), "입고", 1, 3000, null), // 기준 출고일(12/3) 이후 입고 → 그 입고일(12/4) 건으로 셈
        };

        // 12/3 정산(기준 출고일 12/2) → 12/4 정산(기준 출고일 12/3)
        repo.SaveResult(engine.Run(pan.Where(p => p.Date <= D(2)).ToList(), sev, new ClosePeriod(D(3), D(2))), null);
        repo.SaveResult(engine.Run(pan, sev, new ClosePeriod(D(4), D(3))), null);

        var st = repo.GetMonthStatuses(2026, 12);
        Assert.Equal(1, st[D(2)].CheckCount);
        Assert.Equal(2, st[D(2)].Total);
        Assert.Equal(2, st[D(3)].CheckCount);
        Assert.Equal(2, st[D(3)].Total);
        Assert.Equal(1, st[D(4)].CheckCount);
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
    public void 결과엑셀_생성_결과시트와_원본시트_포함()
    {
        var result = SampleResult();
        var pan = new[] { new PanRow("A 100", 10000, new DateOnly(2026, 11, 27), "세븐일레븐") };
        var sev = new[] { new SevRow("100", "A점", new DateOnly(2026, 11, 27), "입고", 1, 9000, null) };
        var outPath = Path.Combine(_root, "완료", "2026-11-27", "일정산결과_2026-11-27.xlsx");

        ResultExcelWriter.Write(outPath, result, pan, sev, new DateTime(2026, 11, 27, 9, 0, 0));

        Assert.True(File.Exists(outPath));
        using var wb = new XLWorkbook(outPath);
        Assert.Contains("결과", wb.Worksheets.Select(w => w.Name));
        Assert.Contains("판매박사_원본", wb.Worksheets.Select(w => w.Name));
        Assert.Contains("세븐_원본", wb.Worksheets.Select(w => w.Name));
        // 요약 '전체'=1, 상세에 금액 다름 상태 존재
        var ws = wb.Worksheet("결과");
        Assert.Contains("일정산 결과", ws.Cell(1, 1).GetString());
        var hr = ResultExcelWriter.DetailHeaderRow(ws)!.Value;
        Assert.Equal("금액 불일치", ws.Cell(hr + 1, 1).GetString());
        Assert.Equal("확인메모 (원인/조치)", ws.Cell(hr, 13).GetString());
    }
}
