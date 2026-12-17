using SmileStore.Core;
using SmileStore.Core.DailyClose;
using SmileStore.Core.Excel;
using SmileStore.Core.Reconcile;
using SmileStore.Core.Storage;
using Xunit;

namespace SmileStore.Tests;

/// <summary>
/// 실제 세븐 샘플 자료 + 합성 판매박사 자료로 일정산 전체 흐름을 검증한다
/// (대사 → 저장, 결과 엑셀은 저장된 결과로 필요할 때 만듦). 세븐 샘플이 없으면 건너뛴다.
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

        var svc = new DailyCloseService(_db);
        var output = svc.Run(period, pan, sev, new DateTime(2026, 11, 30, 8, 0, 0));

        // 결과 검증
        Assert.Equal(period, output.Result.Period);
        var m64397 = output.Result.Rows.Single(r => r.StoreCode == "64397" && r.Kind == TradeKind.입고);
        Assert.Equal(ReconcileStatus.일치, m64397.Status);
        var m10250 = output.Result.Rows.Single(r => r.StoreCode == "10250" && r.Kind == TradeKind.입고);
        Assert.Equal(ReconcileStatus.금액다름, m10250.Status);

        // 정산 때 결과 엑셀은 만들지 않음
        Assert.False(Directory.Exists(Path.Combine(_root, "완료")));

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
    public void 정산결과는_날짜별로_나뉘고_엑셀은_DB결과로_만든다()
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
            new("400", "D점", D(5), "입고", 1, 3000, null),   // 기준 출고일 뒤 입고 : 이번 정산에서 안 봄 (2026-12-16)
        };

        var output = new DailyCloseService(_db).Run(period, pan, sev, null);
        Assert.Equal([D(1), D(2), D(4)], output.Days.Select(x => x.Date).ToArray());
        Assert.All(output.Days, x => Assert.Equal(1, x.Result.Summary.Total));

        // 조회 화면처럼 DB에서 그 날짜 결과를 읽고 메모를 붙여 엑셀로 저장
        var repo = new CloseRepository(_db);
        var day4 = repo.LoadDays(D(4), D(4)).Single();
        repo.SaveMemo(D(4), day4.Result.Rows[0], "점주 확인");
        repo.ApplyMemos(D(4), day4.Result.Rows);
        var path = Path.Combine(_root, "완료", "일정산결과_2026-12-04.xlsx");
        ResultExcelWriter.Write(path, day4.Result, null, "2026-12-04 (금) 건");

        using var wb = new ClosedXML.Excel.XLWorkbook(path);
        Assert.Equal(["결과"], wb.Worksheets.Select(w => w.Name).ToArray());   // 원본 시트 없음
        var ws = wb.Worksheet("결과");
        Assert.Contains("2026-12-04", ws.Cell(1, 1).GetString());
        var hr = ResultExcelWriter.DetailHeaderRow(ws)!.Value;
        Assert.Equal("세븐 입고 이력 미존재", ws.Cell(hr + 1, 1).GetString());
        Assert.Equal("점주 확인", ws.Cell(hr + 1, 13).GetString());
    }

    [Fact]
    public void 저장할_엑셀이_열려있으면_쉬운안내()
    {
        var path = Path.Combine(_root, "완료", "일정산결과_2026-11-26.xlsx");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, "x");
        var empty = new ReconcileResult { CloseDate = new DateOnly(2026, 11, 26), Rows = [], Summary = new ReconcileSummary() };

        using (new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            var ex = Assert.Throws<IOException>(() => ResultExcelWriter.Write(path, empty, null, "2026-11-26 (목) 건"));
            Assert.Contains("엑셀에 열려 있어", ex.Message);
            Assert.Contains("일정산결과_2026-11-26.xlsx", ex.Message);
        }

        // 닫으면 정상 저장
        ResultExcelWriter.Write(path, empty, null, "2026-11-26 (목) 건");
        Assert.True(new FileInfo(path).Length > 100);
    }
}
