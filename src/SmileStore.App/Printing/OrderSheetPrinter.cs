using System.Drawing.Printing;
using SmileStore.Core.Course;
using L = SmileStore.Core.Course.OrderSheetLayout;

namespace SmileStore.App.Printing;

/// <summary>
/// 발주서 바로 인쇄 (requirement 8.5). 여러 코스를 한 번에 A4 세로로 인쇄하며,
/// 인쇄 전에 미리보기 창을 띄운다. 엑셀이 없어도 된다.
/// </summary>
internal static class OrderSheetPrinter
{
    /// <summary>인쇄할 문서를 만든다 (코스 순서대로, 코스마다 쪽 수만큼).</summary>
    public static PrintDocument CreateDocument(IReadOnlyList<OrderSheet> sheets)
    {
        var pages = sheets.SelectMany(s => Enumerable.Range(0, s.Pages.Count).Select(p => (Sheet: s, Page: p))).ToList();
        var doc = new PrintDocument { DocumentName = "발주서" };
        doc.DefaultPageSettings.Landscape = false;
        // 여백 : 1/100 인치
        doc.DefaultPageSettings.Margins = new Margins(
            (int)(L.MarginLeft * 100), (int)(L.MarginRight * 100), (int)(L.MarginTop * 100), (int)(L.MarginBottom * 100));
        var a4 = doc.PrinterSettings.IsValid
            ? doc.PrinterSettings.PaperSizes.Cast<PaperSize>().FirstOrDefault(p => p.Kind == PaperKind.A4)
            : null;
        if (a4 is not null) doc.DefaultPageSettings.PaperSize = a4;

        int next = 0;
        doc.BeginPrint += (_, _) => next = 0;
        doc.PrintPage += (_, e) =>
        {
            if (pages.Count == 0 || e.Graphics is null) { e.HasMorePages = false; return; }
            var g = e.Graphics;
            // 실제 인쇄는 원점이 용지 끝이 아니라 인쇄 가능 영역 시작점이므로 하드 여백만큼 당긴다
            bool preview = doc.PrintController?.IsPreview ?? false;
            float hx = preview ? 0 : e.PageSettings.HardMarginX;
            float hy = preview ? 0 : e.PageSettings.HardMarginY;
            var m = e.MarginBounds;
            g.PageUnit = GraphicsUnit.Point;
            // 1/100 인치 → pt (×0.72)
            var bounds = new RectangleF((m.X - hx) * 0.72f, (m.Y - hy) * 0.72f, m.Width * 0.72f, m.Height * 0.72f);
            var (sheet, page) = pages[next];
            OrderSheetRenderer.DrawPage(g, bounds, sheet, page);
            next++;
            e.HasMorePages = next < pages.Count;
        };
        return doc;
    }

    /// <summary>미리보기 창을 띄운다. 창 위쪽 프린터 단추로 인쇄한다.</summary>
    public static void ShowPreview(IWin32Window? owner, IReadOnlyList<OrderSheet> sheets)
    {
        using var doc = CreateDocument(sheets);
        if (!doc.PrinterSettings.IsValid)
            throw new InvalidOperationException("이 PC에 연결된 프린터가 없어 인쇄할 수 없습니다.\n프린터를 연결·설정한 뒤 다시 해 주세요.");
        using var dlg = new PrintPreviewDialog
        {
            Document = doc,
            Text = "발주서 인쇄 미리보기 - 왼쪽 위 프린터 단추를 누르면 인쇄됩니다",
            WindowState = FormWindowState.Maximized,
            UseAntiAlias = true,
            ShowIcon = false,
        };
        dlg.PrintPreviewControl.Zoom = 1.0;
        dlg.ShowDialog(owner);
    }
}
