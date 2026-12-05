using SmileStore.Core;
using SmileStore.Core.DailyClose;
using SmileStore.Core.Excel;
using SmileStore.Core.Reconcile;
using SmileStore.Core.Storage;
using Xunit;

namespace SmileStore.Tests;

/// <summary>
/// 실제 세븐 샘플 자료 + 합성 판매박사 자료로 일정산 전체 흐름을 검증한다
/// (대사 → 저장 → 결과 엑셀). 세븐 샘플이 없으면 건너뛴다.
/// </summary>
public sealed class DailyCloseIntegrationTests : IDisposable
{
    private readonly string _root;
    private readonly SmileDatabase _db;

    public DailyCloseIntegrationTests()
    {
        CoreBootstrap.Initialize();
        _root = Path.Combine(Path.GetTempPath(), "smileint_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_root);
        _db = new SmileDatabase(Path.Combine(_root, "app.db"));
        _db.EnsureCreated();
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch { }
    }

    [Fact]
    public void 전체흐름_세븐샘플_합성판매박사_대사_저장_엑셀()
    {
        if (!File.Exists(TestPaths.SampleSev))
            Assert.Skip("세븐 샘플이 없어 건너뜁니다.");

        var date = new DateOnly(2026, 11, 30); // 세븐 샘플 입고일자
        var sev = ExcelInputReader.ReadSev(TestPaths.SampleSev);

        // 합성 판매박사: 64397은 세븐과 동일(473,650)→일치, 10250은 다르게→금액 다름
        var pan = new List<PanRow>
        {
            new("New Wave 명동점 64397", 473_650, date, "세븐일레븐"),
            new("New Wave 소공점 10250", 600_000, date, "세븐일레븐"),
        };

        var svc = new DailyCloseService(_db, _root);
        var output = svc.Run(date, pan, sev, new DateTime(2026, 11, 30, 8, 0, 0));

        // 결과 검증
        Assert.Equal(66, output.Result.Summary.Total); // 세븐 66개 점포(판매박사 2개는 포함됨)
        var m64397 = output.Result.Rows.Single(r => r.StoreCode == "64397");
        Assert.Equal(ReconcileStatus.일치, m64397.Status);
        var m10250 = output.Result.Rows.Single(r => r.StoreCode == "10250");
        Assert.Equal(ReconcileStatus.금액다름, m10250.Status);

        // 결과 엑셀 생성
        Assert.True(File.Exists(output.ExcelPath));
        Assert.EndsWith("일정산결과_2026-11-30.xlsx", output.ExcelPath);

        // close_run 1건 저장
        using var conn = _db.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT COUNT(*) FROM close_run WHERE close_date = '2026-11-30'";
        Assert.Equal(1L, (long)cmd.ExecuteScalar()!);

        // close_result 66건 저장
        cmd.CommandText = "SELECT COUNT(*) FROM close_result";
        Assert.Equal(66L, (long)cmd.ExecuteScalar()!);
    }

    [Fact]
    public void 결과엑셀이_열려있으면_쉬운안내로_중단하고_기록도_남기지_않음()
    {
        var date = new DateOnly(2026, 11, 26);
        var svc = new DailyCloseService(_db, _root);
        var outPath = svc.ResultExcelPath(date);
        Directory.CreateDirectory(Path.GetDirectoryName(outPath)!);
        File.WriteAllText(outPath, "x");

        var pan = new List<PanRow> { new("New Wave 명동점 64397", 1000, date, "세븐일레븐") };
        var sev = new List<SevRow> { new("64397", "New Wave 명동점", date, "입고", 0, 1000, null) };

        // 엑셀이 파일을 연 것처럼 잠가 둔다
        using (new FileStream(outPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            Assert.True(SmileStore.Core.IO.FileGuard.IsLocked(outPath));
            var ex = Assert.Throws<ReconcileException>(() => svc.Run(date, pan, sev, null));
            Assert.Contains("엑셀에 열려 있어", ex.Message);
            Assert.Contains("일정산결과_2026-11-26.xlsx", ex.Message);
        }

        using var conn = _db.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT COUNT(*) FROM close_run WHERE close_date = '2026-11-26'";
        Assert.Equal(0L, (long)cmd.ExecuteScalar()!);

        // 닫으면 정상 실행
        Assert.False(SmileStore.Core.IO.FileGuard.IsLocked(outPath));
        var output = svc.Run(date, pan, sev, null);
        Assert.True(File.Exists(output.ExcelPath));
    }
}
