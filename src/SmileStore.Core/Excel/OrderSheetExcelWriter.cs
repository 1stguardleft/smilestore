using ClosedXML.Excel;
using SmileStore.Core.Course;
using SmileStore.Core.IO;
using L = SmileStore.Core.Course.OrderSheetLayout;

namespace SmileStore.Core.Excel;

/// <summary>
/// 발주서 엑셀 만들기 (requirement 8.5, plan 6.5). 기존 발주서와 같은 양식, 코스 1개 = 파일 1개,
/// 매장 18곳마다 시트(= A4 1쪽) 1개. 재고·출고·반품 칸은 발주서 작성 화면 값(없으면 빈 칸).
/// </summary>
public static class OrderSheetExcelWriter
{
    /// <summary>발주서 파일 경로 : 데이터 폴더\발주서\yyyy-MM-dd\발주서_yyyy-MM-dd(요일)_기사.xlsx</summary>
    public static string PathFor(string dataRootDir, OrderSheet sheet)
    {
        var folder = Path.Combine(dataRootDir, "발주서", sheet.Date.ToString("yyyy-MM-dd"));
        return Path.Combine(folder, $"발주서_{sheet.Date:yyyy-MM-dd}({DayText.Short(sheet.Date.DayOfWeek)})_{SafeFileName(sheet.Driver)}.xlsx");
    }

    /// <summary>발주서를 저장한다. 같은 파일이 엑셀에 열려 있으면 쉬운 안내 예외(IOException).</summary>
    public static void Save(OrderSheet sheet, string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        if (FileGuard.IsLocked(path))
            throw new IOException(FileGuard.OpenFileMessage(path));

        using var wb = Build(sheet);
        wb.SaveAs(path);
    }

    /// <summary>발주서 통합 문서를 만든다 (저장은 호출한 쪽에서).</summary>
    public static XLWorkbook Build(OrderSheet sheet)
    {
        var wb = new XLWorkbook();
        wb.Style.Font.FontName = L.FontName;
        var pages = sheet.Pages;
        for (int p = 0; p < pages.Count; p++)
        {
            var name = pages.Count == 1 ? DayText.CourseName(sheet.Driver, sheet.Day) : $"{DayText.CourseName(sheet.Driver, sheet.Day)} {p + 1}";
            var ws = wb.Worksheets.Add(SafeSheetName(name));
            var title = pages.Count == 1 ? sheet.Title : $"{sheet.Title} ({p + 1}/{pages.Count})";
            WritePage(ws, sheet, title, pages[p]);
        }
        return wb;
    }

    private static void WritePage(IXLWorksheet ws, OrderSheet sheet, string title, IReadOnlyList<OrderSheetStore> stores)
    {
        int itemRows = sheet.ItemRows;
        int blockRows = L.BlockRows(itemRows);
        int lastRow = 1 + blockRows * L.BlocksPerPage;

        for (int c = 1; c <= L.Columns; c++) ws.Column(c).Width = L.ColumnWidth((c - 1) % L.ColumnsPerStore);

        // 제목 줄 : 코스 이름(A~E 병합), 날짜(오른쪽 매장 2곳 너비 병합)
        ws.Row(1).Height = L.TitleHeight;
        var t = ws.Range(1, 1, 1, 5).Merge();
        t.Value = title;
        t.Style.Font.SetFontSize(L.TitleFont).Font.SetBold();
        Center(t);
        t.Style.Border.BottomBorder = XLBorderStyleValues.Medium;
        var d = ws.Range(1, L.Columns - 2 * L.ColumnsPerStore + 1, 1, L.Columns).Merge();
        d.Value = sheet.DateText;
        d.Style.Font.SetFontSize(L.DateFont);
        Center(d);
        d.Style.Border.BottomBorder = XLBorderStyleValues.Medium;

        for (int b = 0; b < L.BlocksPerPage; b++)
        {
            int top = 2 + b * blockRows;
            int rName = top, rContact = top + 1, rHeader = top + 2, rItem = top + 3, rMemo = rItem + itemRows;
            ws.Row(rName).Height = L.StoreNameHeight;
            ws.Row(rContact).Height = L.ContactHeight;
            ws.Row(rHeader).Height = L.HeaderHeight;
            for (int i = 0; i < itemRows; i++) ws.Row(rItem + i).Height = L.ItemHeight;
            ws.Row(rMemo).Height = L.Memo1Height;
            ws.Row(rMemo + 1).Height = L.Memo2Height;

            for (int s = 0; s < L.StoresPerRow; s++)
            {
                int c0 = 1 + s * L.ColumnsPerStore;
                int cEnd = c0 + L.ColumnsPerStore - 1;
                int index = b * L.StoresPerRow + s;
                var store = index < stores.Count ? stores[index] : null;

                // 매장 이름 (4열 병합, 연한 파랑)
                var name = ws.Range(rName, c0, rName, cEnd).Merge();
                if (store is not null) name.Value = store.Name;
                name.Style.Font.SetFontSize(L.StoreNameFont).Font.SetBold();
                name.Style.Fill.BackgroundColor = XLColor.FromHtml(L.StoreFillHex);
                name.Style.Alignment.ShrinkToFit = true;
                Center(name);

                // 연락처 (4열 병합)
                var contact = ws.Range(rContact, c0, rContact, cEnd).Merge();
                if (store is not null && store.Contact.Length > 0) contact.Value = store.Contact;
                contact.Style.Font.SetFontSize(L.ContactFont).Font.SetBold();
                contact.Style.Alignment.ShrinkToFit = true;
                Center(contact);

                // 품목 / 재고 / 반품 / 출고
                for (int k = 0; k < L.ColumnsPerStore; k++)
                {
                    var h = ws.Cell(rHeader, c0 + k);
                    h.Value = L.Heads[k];
                    h.Style.Font.SetFontSize(L.HeaderFont);
                    Center(h.AsRange());
                }

                // 품목 행 (모든 매장 같은 품목, 남는 행은 빈 칸)
                for (int i = 0; i < itemRows; i++)
                {
                    var item = ws.Cell(rItem + i, c0);
                    if (i < sheet.Items.Count) item.Value = sheet.Items[i];
                    item.Style.Font.SetFontSize(L.ItemFont);
                    item.Style.Alignment.SetVertical(XLAlignmentVerticalValues.Center);
                    item.Style.Alignment.ShrinkToFit = true;
                    // 발주서 작성 화면에서 채운 재고·출고·반품 (2026-12-11, 반품 2026-12-13, 없으면 빈 칸)
                    for (int k = 1; k < L.ColumnsPerStore; k++)
                    {
                        var q = ws.Cell(rItem + i, c0 + k);
                        var text = store is null ? "" : store.QtyAt(k, i);
                        if (int.TryParse(text, out var n)) q.Value = n;
                        q.Style.Font.SetFontSize(L.ItemFont);
                        q.Style.Font.SetBold(); // 재고·반품·출고 숫자 모두 굵게 (2026-12-15 사용자 요청, 바로 인쇄와 같음)
                        Center(q.AsRange());
                    }
                }

                // 안쪽 가는 선, 매장 칸 바깥 굵은 선
                var inner = ws.Range(rName, c0, rMemo - 1, cEnd);
                inner.Style.Border.InsideBorder = XLBorderStyleValues.Thin;
                inner.Style.Border.OutsideBorder = XLBorderStyleValues.Thin;

                // 메모 (4열 × 2행 병합)
                var memo = ws.Range(rMemo, c0, rMemo + 1, cEnd).Merge();
                memo.Style.Font.SetFontSize(L.MemoFont);
                memo.Style.Alignment.WrapText = true;
                memo.Style.Alignment.SetVertical(XLAlignmentVerticalValues.Center);
                if (store is not null && store.Memo.Length > 0) memo.Value = store.Memo;

                var box = ws.Range(rName, c0, rMemo + 1, cEnd);
                box.Style.Border.OutsideBorder = XLBorderStyleValues.Medium;
            }
        }

        // 인쇄 : A4 세로, 1쪽에 맞춤, 기존 여백
        var ps = ws.PageSetup;
        ps.PaperSize = XLPaperSize.A4Paper;
        ps.PageOrientation = XLPageOrientation.Portrait;
        ps.FitToPages(1, 1);
        ps.Margins.Left = L.MarginLeft;
        ps.Margins.Right = L.MarginRight;
        ps.Margins.Top = L.MarginTop;
        ps.Margins.Bottom = L.MarginBottom;
        ps.Margins.Header = 0.31;
        ps.Margins.Footer = 0.19;
        ps.CenterHorizontally = true;
        ps.PrintAreas.Add(1, 1, lastRow, L.Columns);
    }

    private static void Center(IXLRange r)
    {
        r.Style.Alignment.SetHorizontal(XLAlignmentHorizontalValues.Center);
        r.Style.Alignment.SetVertical(XLAlignmentVerticalValues.Center);
    }

    /// <summary>엑셀 시트 이름에 못 쓰는 글자를 빼고 31자로 자른다.</summary>
    internal static string SafeSheetName(string name)
    {
        var bad = new[] { '\\', '/', '?', '*', '[', ']', ':' };
        var s = new string(name.Where(c => !bad.Contains(c)).ToArray()).Trim();
        if (s.Length == 0) s = "발주서";
        return s.Length > 31 ? s[..31] : s;
    }

    private static string SafeFileName(string name)
    {
        var bad = Path.GetInvalidFileNameChars();
        var s = new string(name.Select(c => bad.Contains(c) ? '_' : c).ToArray()).Trim();
        return s.Length == 0 ? "기사" : s;
    }
}
