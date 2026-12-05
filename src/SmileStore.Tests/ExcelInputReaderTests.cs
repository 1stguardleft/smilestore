using SmileStore.Core;
using SmileStore.Core.Excel;
using SmileStore.Core.Reconcile;
using Xunit;

namespace SmileStore.Tests;

/// <summary>
/// 실제 샘플 엑셀로 리더가 매크로와 같은 방식으로 컬럼을 찾고 값을 읽는지 검증한다.
/// 샘플 파일은 실제 거래 데이터라 git에 포함하지 않으므로, 없으면 테스트를 건너뛴다.
/// </summary>
public class ExcelInputReaderTests
{
    public ExcelInputReaderTests() => CoreBootstrap.Initialize();

    private static void SkipIfMissing(string path)
    {
        if (!File.Exists(path))
            Assert.Skip($"샘플 파일이 없어 건너뜁니다: {path}");
    }

    [Fact]
    public void 판매박사_종류판별()
    {
        SkipIfMissing(TestPaths.SamplePan);
        Assert.Equal(InputKind.Pan, ExcelInputReader.Detect(TestPaths.SamplePan));
    }

    [Fact]
    public void 세븐_종류판별()
    {
        SkipIfMissing(TestPaths.SampleSev);
        Assert.Equal(InputKind.Sev, ExcelInputReader.Detect(TestPaths.SampleSev));
    }

    [Fact]
    public void 판매박사_읽기_단일날짜_2026_11_27()
    {
        SkipIfMissing(TestPaths.SamplePan);
        var rows = ExcelInputReader.ReadPan(TestPaths.SamplePan);
        Assert.NotEmpty(rows);
        var dates = rows.Select(r => r.Date).Distinct().ToList();
        Assert.Equal(new DateOnly(2026, 11, 27), Assert.Single(dates));
        Assert.Contains(rows, r => r.Vendor is not null && r.Vendor.Contains("세븐"));
    }

    [Fact]
    public void 세븐_읽기_66건_합계제외_금액합_6830020()
    {
        SkipIfMissing(TestPaths.SampleSev);
        var rows = ExcelInputReader.ReadSev(TestPaths.SampleSev);
        Assert.Equal(66, rows.Count);
        Assert.DoesNotContain(rows, r => r.StoreCode.Replace(" ", "") == "합계");
        Assert.All(rows, r => Assert.Equal(new DateOnly(2026, 11, 30), r.Date));
        Assert.Equal(6_830_020m, rows.Sum(r => r.Amount));
    }

    [Fact]
    public void 세븐_조정일자_파싱()
    {
        SkipIfMissing(TestPaths.SampleSev);
        var rows = ExcelInputReader.ReadSev(TestPaths.SampleSev);
        // 소공점(10250)은 조정일자 2026-12-02(serial 46358)가 있음
        var adj = rows.Where(r => r.AdjustDate is not null).ToList();
        Assert.Contains(adj, r => r.AdjustDate == new DateOnly(2026, 12, 2));
    }

    [Fact]
    public void 두_샘플은_날짜가_달라_대사시_세븐자료없음_중단()
    {
        SkipIfMissing(TestPaths.SamplePan);
        SkipIfMissing(TestPaths.SampleSev);
        var pan = ExcelInputReader.ReadPan(TestPaths.SamplePan);
        var sev = ExcelInputReader.ReadSev(TestPaths.SampleSev);
        var engine = new ReconcileEngine();
        // 판매박사 27일 / 세븐 30일 → 27일 세븐 자료 없음
        Assert.Throws<ReconcileException>(() => engine.Run(pan, sev));
    }
}
