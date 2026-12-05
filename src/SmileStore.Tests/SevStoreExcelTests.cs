using ClosedXML.Excel;
using SmileStore.Core;
using SmileStore.Core.Excel;
using SmileStore.Core.Reconcile;
using Xunit;

namespace SmileStore.Tests;

/// <summary>
/// 파트너포탈 "직납 매입 매출 조회 › 점포별" 엑셀 읽기.
/// 실제 파일 대신 포탈 그리드와 같은 2줄 머리글 구조로 만든 가짜 파일로 검증한다(가짜 점포·금액).
/// </summary>
public class SevStoreExcelTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "ss-sevstore-" + Guid.NewGuid().ToString("N"));
    private static readonly DateOnly Day = new(2026, 12, 4);

    public SevStoreExcelTests()
    {
        CoreBootstrap.Initialize();
        Directory.CreateDirectory(_dir);
    }

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch { }
    }

    // 점포 1행: (코드, 이름, 입고[과세,부가세,면세,영세], 반품[...])
    private string MakeFile(params (string code, string name, decimal[] inAmt, decimal[] rtAmt)[] stores)
    {
        var path = Path.Combine(_dir, "직납매입매출사업장별.xlsx");
        using var wb = new XLWorkbook();
        var ws = wb.AddWorksheet("sheet1");
        string[] top = ["순번", "점포코드", "점포명", "운영\r\n여부", "거래처\r\n코드(신)", "거래처\r\n코드(구)", "거래처명", "거래처\r\n 구분"];
        for (int i = 0; i < top.Length; i++) { ws.Cell(1, i + 1).Value = top[i]; ws.Range(1, i + 1, 2, i + 1).Merge(); }
        string[] groups = ["입고금액", "반품금액", "실입고금액"];
        string[] subs = ["과세", "부가세", "면세", "영세"];
        for (int g = 0; g < groups.Length; g++)
        {
            int c = 9 + g * 4;
            ws.Cell(1, c).Value = groups[g];
            ws.Range(1, c, 1, c + 3).Merge();
            for (int s = 0; s < 4; s++) ws.Cell(2, c + s).Value = subs[s];
        }
        ws.Cell(1, 21).Value = "판매금액"; ws.Cell(2, 21).Value = "매출";

        int r = 3;
        foreach (var (code, name, inAmt, rtAmt) in stores)
        {
            ws.Cell(r, 1).Value = r - 2;
            ws.Cell(r, 2).Value = code;
            ws.Cell(r, 3).Value = name;
            for (int s = 0; s < 4; s++)
            {
                // 포탈 화면 오류 재현: 입고-영세 칸에는 반품 영세 값이 찍힌다
                ws.Cell(r, 9 + s).Value = s == 3 ? rtAmt[3] : inAmt[s];
                ws.Cell(r, 13 + s).Value = rtAmt[s];
                ws.Cell(r, 17 + s).Value = inAmt[s] - rtAmt[s];
            }
            r++;
        }
        ws.Cell(r, 2).Value = "합계";
        ws.Cell(r, 11).Value = 999999;
        wb.SaveAs(path);
        return path;
    }

    [Fact]
    public void 실제_포탈_다운로드_파일_읽기()
    {
        // 실제 거래 데이터라 git에 없음 → 없으면 건너뜀
        if (!File.Exists(TestPaths.SamplePortalStore))
            Assert.Skip($"샘플 파일이 없어 건너뜁니다: {TestPaths.SamplePortalStore}");

        Assert.Equal(InputKind.SevStore, ExcelInputReader.Detect(TestPaths.SamplePortalStore));
        var rows = ExcelInputReader.ReadSevStore(TestPaths.SamplePortalStore, Day);

        // 포탈 화면에서 센 값(2026-12-04): 입고 금액 있는 점포 18곳, 반품 있는 점포 15곳
        Assert.Equal(18, rows.Count(x => x.PurchaseKind == "입고"));
        Assert.Equal(15, rows.Count(x => x.PurchaseKind == "반품"));
        Assert.All(rows.Where(x => x.PurchaseKind == "입고"), x => Assert.True(x.Amount > 0));
        Assert.All(rows.Where(x => x.PurchaseKind == "반품"), x => Assert.True(x.Amount < 0));
        Assert.All(rows, x => Assert.Matches(@"^\d{5}$", x.StoreCode));
    }

    [Fact]
    public void 종류판별_점포별()
    {
        var path = MakeFile(("10043", "가나점", [0, 0, 1000, 0], [0, 0, 0, 0]));
        Assert.Equal(InputKind.SevStore, ExcelInputReader.Detect(path));
    }

    [Fact]
    public void 점포마다_입고는_양수_반품은_음수로_나눈다()
    {
        var path = MakeFile(
            ("10043", "가나점", [100, 10, 5000, 0], [0, 0, 1200, 0]),
            ("10109", "다라점", [0, 0, 3000, 0], [0, 0, 0, 0]));

        var rows = ExcelInputReader.ReadSevStore(path, Day);

        Assert.Equal(3, rows.Count);
        Assert.All(rows, x => Assert.Equal(Day, x.Date));
        var in1 = Assert.Single(rows, x => x.StoreCode == "10043" && x.PurchaseKind == "입고");
        Assert.Equal(5110m, in1.Amount);
        var rt1 = Assert.Single(rows, x => x.StoreCode == "10043" && x.PurchaseKind == "반품");
        Assert.Equal(-1200m, rt1.Amount);
        var in2 = Assert.Single(rows, x => x.StoreCode == "10109");
        Assert.Equal(3000m, in2.Amount); // 반품 0원은 행을 만들지 않음
    }

    [Fact]
    public void 입고_영세칸_화면오류는_실입고로_바로잡는다()
    {
        // 입고 영세 0, 반품 영세 300 → 화면의 입고-영세 칸엔 300이 찍히지만 실제 입고는 1000
        var path = MakeFile(("10168", "마바점", [0, 0, 1000, 0], [0, 0, 0, 300]));
        var rows = ExcelInputReader.ReadSevStore(path, Day);
        Assert.Equal(1000m, Assert.Single(rows, x => x.PurchaseKind == "입고").Amount);
        Assert.Equal(-300m, Assert.Single(rows, x => x.PurchaseKind == "반품").Amount);
    }

    [Fact]
    public void 합계행은_건너뛴다()
    {
        var path = MakeFile(("10191", "사아점", [0, 0, 700, 0], [0, 0, 0, 0]));
        var rows = ExcelInputReader.ReadSevStore(path, Day);
        Assert.DoesNotContain(rows, x => x.StoreCode.Contains("합계"));
        Assert.Single(rows);
    }

    [Fact]
    public void 대사엔진과_연결_반품은_판매박사_음수전표와_일치()
    {
        var path = MakeFile(("10217", "자차점", [0, 0, 5000, 0], [0, 0, 800, 0]));
        var sev = ExcelInputReader.ReadSevAny(path, Day);
        var pan = new List<PanRow>
        {
            new("자차점 10217", 5000m, Day, "세븐일레븐"),
            new("자차점 10217", -800m, Day, "세븐일레븐"),
        };
        var result = new ReconcileEngine().Run(pan, sev);
        Assert.Equal(2, result.Summary.OkCount);
        Assert.Equal(0, result.Summary.CheckCount);
    }
}
