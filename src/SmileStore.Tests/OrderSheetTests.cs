using ClosedXML.Excel;
using SmileStore.Core.Course;
using SmileStore.Core.Excel;
using Xunit;

namespace SmileStore.Tests;

/// <summary>발주서 엑셀 (requirement 8.5, 기존 발주서 양식).</summary>
public sealed class OrderSheetTests : IDisposable
{
    private readonly string _root;

    public OrderSheetTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "smileorder_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_root);
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch { }
    }

    private static OrderSheet Sheet(int storeCount, int itemCount) => new(
        "기사A", DayOfWeek.Wednesday, new DateOnly(2026, 12, 9),
        Enumerable.Range(1, storeCount).Select(i => new OrderSheetStore($"매장{i}", i == 1 ? "02-000-0000" : "")).ToList(),
        Enumerable.Range(1, itemCount).Select(i => $"품목{i}").ToList());

    [Fact]
    public void 제목_날짜_쪽나누기()
    {
        var s = Sheet(20, 10);
        Assert.Equal("기사A 수요일 코스", s.Title);
        Assert.Equal("2026년 12월 9일 수요일", s.DateText);
        Assert.Equal([18, 2], s.Pages.Select(p => p.Count));
        Assert.Equal(16, s.ItemRows);                 // 품목이 적어도 16행
        Assert.Equal(20, Sheet(1, 20).ItemRows);      // 많으면 늘림
        Assert.Single(Sheet(0, 5).Pages);              // 매장이 없어도 빈 쪽 1개
    }

    [Fact]
    public void 엑셀_양식_매장18곳마다_시트_재고출고_비움()
    {
        var sheet = Sheet(20, 10);
        var path = OrderSheetExcelWriter.PathFor(_root, sheet);
        Assert.EndsWith(Path.Combine("발주서", "2026-12-09", "발주서_2026-12-09(수)_기사A.xlsx"), path);

        OrderSheetExcelWriter.Save(sheet, path);
        using var wb = new XLWorkbook(path);
        Assert.Equal(["기사A 수 1", "기사A 수 2"], wb.Worksheets.Select(w => w.Name));

        var ws = wb.Worksheet(1);
        Assert.Equal("기사A 수요일 코스 (1/2)", ws.Cell("A1").GetString());
        Assert.Equal("2026년 12월 9일 수요일", ws.Cell("Q1").GetString());
        Assert.True(ws.Range("A1:E1").IsMerged());
        Assert.True(ws.Range("Q1:X1").IsMerged());

        // 블록 1 : 2행 매장 이름, 3행 연락처, 4행 머리글, 5~20행 품목 16행, 21~22행 메모
        Assert.Equal("매장1", ws.Cell("A2").GetString());
        Assert.Equal("매장6", ws.Cell("U2").GetString());
        Assert.True(ws.Range("A2:D2").IsMerged());
        Assert.Equal("02-000-0000", ws.Cell("A3").GetString());
        Assert.Equal(["품목", "재고", "출고", "반품"], new[] { "A4", "B4", "C4", "D4" }.Select(a => ws.Cell(a).GetString()));
        Assert.Equal("품목1", ws.Cell("A5").GetString());
        Assert.Equal("품목10", ws.Cell("A14").GetString());
        Assert.True(ws.Cell("A15").IsEmpty());        // 남는 품목 행은 빈 칸
        Assert.True(ws.Range("B5:D20").IsEmpty());     // 재고·출고·반품 비움
        Assert.True(ws.Range("A21:D22").IsMerged());   // 메모
        // 블록 2·3 시작 행 = 23, 44
        Assert.Equal("매장7", ws.Cell("A23").GetString());
        Assert.Equal("매장13", ws.Cell("A44").GetString());
        Assert.Equal("매장18", ws.Cell("U44").GetString());

        var ps = ws.PageSetup;
        Assert.Equal(XLPaperSize.A4Paper, ps.PaperSize);
        Assert.Equal(XLPageOrientation.Portrait, ps.PageOrientation);
        Assert.Equal(1, ps.PagesWide);
        Assert.Equal(1, ps.PagesTall);
        Assert.Equal("A1:X64", ps.PrintAreas.Single().RangeAddress.ToString()!.Replace("$", ""));

        // 2쪽 : 매장 19·20, 나머지 칸은 빈 매장
        var ws2 = wb.Worksheet(2);
        Assert.Equal("기사A 수요일 코스 (2/2)", ws2.Cell("A1").GetString());
        Assert.Equal("매장19", ws2.Cell("A2").GetString());
        Assert.Equal("매장20", ws2.Cell("E2").GetString());
        Assert.True(ws2.Cell("I2").IsEmpty());
        Assert.Equal("품목1", ws2.Cell("I5").GetString());   // 빈 매장 칸에도 품목은 인쇄(손으로 적기)
    }

    [Fact]
    public void 엑셀_한쪽이면_시트이름에_번호_없음_품목많으면_행늘림()
    {
        var sheet = Sheet(3, 20);
        var path = Path.Combine(_root, "a.xlsx");
        OrderSheetExcelWriter.Save(sheet, path);
        using var wb = new XLWorkbook(path);
        var ws = Assert.Single(wb.Worksheets);
        Assert.Equal("기사A 수", ws.Name);
        Assert.Equal("기사A 수요일 코스", ws.Cell("A1").GetString());
        Assert.Equal("품목20", ws.Cell("A24").GetString());
        Assert.Equal("A1:X76", ws.PageSetup.PrintAreas.Single().RangeAddress.ToString()!.Replace("$", ""));  // 1 + (3+20+2)×3
    }

    [Fact]
    public void 매장칸_전체_너비는_예전과_같음()
    {
        Assert.Equal(11.04 * 3, OrderSheetLayout.ItemColumnWidth + OrderSheetLayout.QtyColumnWidth * 3, 2);
    }

    [Fact]
    public void 엑셀이_열려_있으면_쉬운_안내()
    {
        var path = Path.Combine(_root, "열림.xlsx");
        OrderSheetExcelWriter.Save(Sheet(1, 1), path);
        using var hold = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None);
        var ex = Assert.Throws<IOException>(() => OrderSheetExcelWriter.Save(Sheet(1, 1), path));
        Assert.Contains("엑셀에 열려 있어", ex.Message);
    }
}
