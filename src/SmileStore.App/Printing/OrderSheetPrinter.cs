using System.Drawing.Printing;
using SmileStore.Core.Course;
using SmileStore.Core.Logging;
using SmileStore.Core.Storage;
using L = SmileStore.Core.Course.OrderSheetLayout;

namespace SmileStore.App.Printing;

/// <summary>
/// 발주서 바로 인쇄 (requirement 8.5). 여러 코스를 한 번에 A4 세로로 인쇄하며,
/// 인쇄 전에 인쇄 창(설정 + 미리 보기)을 띄운다. 엑셀이 없어도 된다.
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

        int next = 0, end = pages.Count;
        doc.BeginPrint += (_, e) =>
        {
            // 쪽 지정 인쇄(인쇄 창의 '쪽 지정'). 미리 보기는 늘 모든 쪽
            var ps = doc.PrinterSettings;
            if (e.PrintAction != PrintAction.PrintToPreview && ps.PrintRange == PrintRange.SomePages)
            {
                next = Math.Clamp(ps.FromPage - 1, 0, Math.Max(0, pages.Count - 1));
                end = Math.Clamp(ps.ToPage, next + 1, pages.Count);
            }
            else { next = 0; end = pages.Count; }
        };
        doc.PrintPage += (_, e) =>
        {
            if (pages.Count == 0 || e.Graphics is null) { e.HasMorePages = false; return; }
            var g = e.Graphics;
            // 실제 인쇄는 원점이 용지 끝이 아니라 인쇄 가능 영역 시작점이므로 하드 여백만큼 당긴다
            bool preview = doc.PrintController?.IsPreview ?? false;
            float hx = preview ? 0 : e.PageSettings.HardMarginX;
            float hy = preview ? 0 : e.PageSettings.HardMarginY;
            var m = e.MarginBounds;
            // 여백을 프린터가 찍을 수 없는 가장자리보다 좁게 골랐으면 찍을 수 있는 영역까지만 (잘리지 않게, 2026-12-14 여백 고르기)
            if (!preview)
            {
                // 반올림으로 찍을 수 있는 영역보다 커지지 않게 안쪽으로 맞춤
                var paf = e.PageSettings.PrintableArea;
                var pa = Rectangle.FromLTRB((int)Math.Ceiling(paf.Left), (int)Math.Ceiling(paf.Top), (int)Math.Floor(paf.Right), (int)Math.Floor(paf.Bottom));
                if (pa.Width > 0 && pa.Height > 0 && m.IntersectsWith(pa)) m = Rectangle.Intersect(m, pa);
            }
            g.PageUnit = GraphicsUnit.Point;
            // 1/100 인치 → pt (×0.72)
            var bounds = new RectangleF((m.X - hx) * 0.72f, (m.Y - hy) * 0.72f, m.Width * 0.72f, m.Height * 0.72f);
            var (sheet, page) = pages[next];
            OrderSheetRenderer.DrawPage(g, bounds, sheet, page);
            next++;
            e.HasMorePages = next < end;
        };
        return doc;
    }

    /// <summary>
    /// 인쇄 창을 띄운다 (2026-12-14 : 일반 윈도우 프로그램처럼 왼쪽 인쇄 설정 + 오른쪽 미리 보기, <see cref="Forms.OrderPrintForm"/>).
    /// 지난번에 고른 프린터가 아직 있으면 그 프린터를 먼저 고른다(없으면 Windows 기본 프린터).
    /// </summary>
    public static void ShowPreview(IWin32Window? owner, IReadOnlyList<OrderSheet> sheets, SettingsRepository settings, AppLog log)
    {
        if (PrinterSettings.InstalledPrinters.Count == 0)
            throw new InvalidOperationException("이 PC에 연결된 프린터가 없어 인쇄할 수 없습니다.\n프린터를 연결·설정한 뒤 다시 해 주세요.");
        using var doc = CreateDocument(sheets);

        var saved = settings.Get(SettingsRepository.KeyOrderPrinter);
        if (!string.IsNullOrWhiteSpace(saved) && PrinterSettings.InstalledPrinters.Cast<string>().Contains(saved))
            doc.PrinterSettings.PrinterName = saved;
        else if (!doc.PrinterSettings.IsValid)
            doc.PrinterSettings.PrinterName = PrinterSettings.InstalledPrinters[0]; // 기본 프린터가 없으면 첫 프린터
        UseA4(doc);

        using var form = new Forms.OrderPrintForm(doc, sheets.Sum(s => s.Pages.Count), sheets.Count, settings, log);
        form.ShowDialog(owner);
    }

    /// <summary>고른 프린터의 A4 용지로 맞춘다 (프린터마다 용지 목록이 다름).</summary>
    internal static void UseA4(PrintDocument doc)
    {
        if (!doc.PrinterSettings.IsValid) return;
        var a4 = doc.PrinterSettings.PaperSizes.Cast<PaperSize>().FirstOrDefault(p => p.Kind == PaperKind.A4);
        if (a4 is not null) doc.DefaultPageSettings.PaperSize = a4;
        doc.DefaultPageSettings.Landscape = false;
    }
}
