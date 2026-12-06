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
        Assert.Equal("금액 불일치", ws.Cell(7, 1).GetString());
    }
}
