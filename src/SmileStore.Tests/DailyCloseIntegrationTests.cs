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

        var date = new DateOnly(2026, 11, 30); // 세븐 샘플 입고일자 = 기준 출고일
        var period = new ClosePeriod(new DateOnly(2026, 12, 1), date); // 12/1 정산 → 11월분
        var sev = ExcelInputReader.ReadSev(TestPaths.SampleSev);

        // 합성 판매박사: 64397은 세븐과 동일(473,650)→일치, 10250은 다르게→금액 다름
        var pan = new List<PanRow>
        {
            new("New Wave 명동점 64397", 473_650, date, "세븐일레븐"),
            new("New Wave 소공점 10250", 600_000, date, "세븐일레븐"),
        };

        var svc = new DailyCloseService(_db, _root);
        var output = svc.Run(period, pan, sev, new DateTime(2026, 11, 30, 8, 0, 0));

        // 결과 검증
        Assert.Equal(period, output.Result.Period);
        var m64397 = output.Result.Rows.Single(r => r.StoreCode == "64397" && r.Kind == TradeKind.입고);
        Assert.Equal(ReconcileStatus.일치, m64397.Status);
        var m10250 = output.Result.Rows.Single(r => r.StoreCode == "10250" && r.Kind == TradeKind.입고);
        Assert.Equal(ReconcileStatus.금액다름, m10250.Status);

        // 결과 엑셀 생성
        Assert.True(File.Exists(output.ExcelPath));
        Assert.EndsWith("일정산결과_2026-11-30.xlsx", output.ExcelPath);

        // close_run 1건 저장
        using var conn = _db.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT COUNT(*) FROM close_run WHERE close_date = '2026-11-30'";
        Assert.Equal(1L, (long)cmd.ExecuteScalar()!);

        // close_result 전체 행 저장, 출고일·입고일 포함
        cmd.CommandText = "SELECT COUNT(*) FROM close_result";
        Assert.Equal((long)output.Result.Summary.Total, (long)cmd.ExecuteScalar()!);
        cmd.CommandText = "SELECT pan_date || '/' || sev_date FROM close_result WHERE store_code = '64397' AND kind = '입고'";
        Assert.Equal("2026-11-30/2026-11-30", (string)cmd.ExecuteScalar()!);
        cmd.CommandText = "SELECT settle_date FROM close_run";
        Assert.Equal("2026-12-01", (string)cmd.ExecuteScalar()!);
    }

    [Fact]
    public void 결과엑셀은_날짜별로_나눠_저장된다()
    {
        DateOnly D(int d) => new(2026, 12, d);
        var period = new ClosePeriod(D(6), D(4)); // 12/6 정산, 기준 출고일 12/4
        var pan = new List<PanRow>
        {
            new("A 100", 10000, D(1), "세븐일레븐"),
            new("B 200", 5000, D(2), "세븐일레븐"),
            new("C 300", 7000, D(4), "세븐일레븐"),
        };
        var sev = new List<SevRow>
        {
            new("100", "A점", D(1), "입고", 1, 10000, null),
            new("200", "B점", D(3), "입고", 1, 5000, null),   // 12/2 출고 → 12/3 입고 : 12/2 건
            new("400", "D점", D(5), "입고", 1, 3000, null),   // 기준 출고일 이후 입고 : 12/5 엑셀
        };

        var output = new DailyCloseService(_db, _root).Run(period, pan, sev, null);

        Assert.Equal([D(1), D(2), D(4), D(5)], output.DayExcels.Select(x => x.Date).ToArray());
        Assert.Equal(output.ExcelPath, output.DayExcels.Single(x => x.Date == D(4)).Path);
        Assert.Equal(1, output.DayExcels.Single(x => x.Date == D(1)).Result.Summary.Total);
        Assert.Equal(1, output.DayExcels.Single(x => x.Date == D(4)).Result.Summary.Total);
        Assert.Equal(1, output.DayExcels.Single(x => x.Date == D(5)).Result.Summary.Total);
        Assert.False(File.Exists(Path.Combine(_root, "완료", "2026-12-03", "일정산결과_2026-12-03.xlsx")));

        using var wb = new ClosedXML.Excel.XLWorkbook(output.DayExcels.Single(x => x.Date == D(2)).Path);
        Assert.Contains("2026-12-02", wb.Worksheet("결과").Cell(1, 1).GetString());
        var ws2 = wb.Worksheet("결과");
        Assert.Equal("일치", ws2.Cell(SmileStore.Core.Excel.ResultExcelWriter.DetailHeaderRow(ws2)!.Value + 1, 1).GetString());
        Assert.Equal("기준 출고일", ws2.Cell(4, 1).GetString());
        Assert.Contains("2026-12-04", ws2.Cell(4, 2).GetString());

        // 메모 반영 : 정보 표 줄 수와 상관없이 상세 표의 확인메모 열에 들어간다
        var day4 = output.DayExcels.Single(x => x.Date == D(4));
        day4.Result.Rows[0].Memo = "점주 확인";
        SmileStore.Core.Excel.ResultExcelWriter.UpdateMemos(day4.Path, day4.Result);
        using var wb4 = new ClosedXML.Excel.XLWorkbook(day4.Path);
        var ws4 = wb4.Worksheet("결과");
        Assert.Equal("점주 확인", ws4.Cell(SmileStore.Core.Excel.ResultExcelWriter.DetailHeaderRow(ws4)!.Value + 1, 13).GetString());
    }

    [Fact]
    public void 결과엑셀이_열려있으면_쉬운안내로_중단하고_기록도_남기지_않음()
    {
        var date = new DateOnly(2026, 11, 26);
        var period = new ClosePeriod(new DateOnly(2026, 11, 27), date);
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
            var ex = Assert.Throws<ReconcileException>(() => svc.Run(period, pan, sev, null));
            Assert.Contains("엑셀에 열려 있어", ex.Message);
            Assert.Contains("일정산결과_2026-11-26.xlsx", ex.Message);
        }

        using var conn = _db.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT COUNT(*) FROM close_run WHERE close_date = '2026-11-26'";
        Assert.Equal(0L, (long)cmd.ExecuteScalar()!);

        // 닫으면 정상 실행
        Assert.False(SmileStore.Core.IO.FileGuard.IsLocked(outPath));
        var output = svc.Run(period, pan, sev, null);
        Assert.True(File.Exists(output.ExcelPath));
    }
}
