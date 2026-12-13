using System.Drawing.Printing;
using SmileStore.Core.Course;
using SmileStore.Core.Logging;
using SmileStore.Core.Storage;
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

    /// <summary>
    /// 미리보기 창을 띄운다. 위쪽 [프린터 고르고 인쇄]로 프린터·장수·프린터 설정(드라이버 옵션)을 고른 뒤 인쇄한다
    /// (2026-12-13 : 사무 PC에 프린터 드라이버가 여러 개). 고른 프린터는 기억해 다음에도 먼저 고른다.
    /// </summary>
    public static void ShowPreview(IWin32Window? owner, IReadOnlyList<OrderSheet> sheets, SettingsRepository settings, AppLog log)
    {
        using var doc = CreateDocument(sheets);
        if (PrinterSettings.InstalledPrinters.Count == 0)
            throw new InvalidOperationException("이 PC에 연결된 프린터가 없어 인쇄할 수 없습니다.\n프린터를 연결·설정한 뒤 다시 해 주세요.");

        // 지난번에 고른 프린터가 아직 있으면 그 프린터로 (없으면 Windows 기본 프린터)
        var saved = settings.Get(SettingsRepository.KeyOrderPrinter);
        if (!string.IsNullOrWhiteSpace(saved) && PrinterSettings.InstalledPrinters.Cast<string>().Contains(saved))
        {
            doc.PrinterSettings.PrinterName = saved;
            UseA4(doc);
        }
        if (!doc.PrinterSettings.IsValid)
            throw new InvalidOperationException("기본 프린터를 쓸 수 없어 인쇄할 수 없습니다.\nWindows 설정에서 프린터를 확인한 뒤 다시 해 주세요.");

        using var dlg = new PrintPreviewDialog
        {
            Document = doc,
            Text = "발주서 인쇄 미리보기 - 위쪽 [프린터 고르고 인쇄]를 누르세요",
            WindowState = FormWindowState.Maximized,
            UseAntiAlias = true,
            ShowIcon = false,
        };
        dlg.PrintPreviewControl.Zoom = 1.0;

        // 기본 인쇄 단추(누르면 바로 기본 프린터로 인쇄)는 숨기고, 프린터를 고르는 단추로 바꾼다
        if (dlg.Controls.OfType<ToolStrip>().FirstOrDefault() is { } bar)
        {
            foreach (var item in bar.Items.OfType<ToolStripButton>().Where(b => b.Name == "printToolStripButton").ToList())
                item.Visible = false;
            var printer = new ToolStripLabel { Font = AppStyle.Font(10.5f), Margin = new Padding(12, 0, 4, 0) };
            void ShowPrinter() => printer.Text = "프린터 : " + doc.PrinterSettings.PrinterName;
            ShowPrinter();
            var go = new ToolStripButton("프린터 고르고 인쇄")
            {
                DisplayStyle = ToolStripItemDisplayStyle.Text, Font = AppStyle.Font(11f, true), ForeColor = AppStyle.Pine,
                Padding = new Padding(10, 4, 10, 4), Margin = new Padding(4, 2, 4, 2),
            };
            go.Click += (_, _) =>
            {
                using var pick = new PrintDialog { Document = doc, UseEXDialog = true, AllowSomePages = false, AllowSelection = false };
                if (pick.ShowDialog(dlg) != DialogResult.OK) { log.Info("발주서 인쇄 : 프린터 고르기 창에서 취소"); return; }
                UseA4(doc);
                ShowPrinter();
                try { settings.Set(SettingsRepository.KeyOrderPrinter, doc.PrinterSettings.PrinterName); }
                catch (Exception ex) { log.Error("발주서 인쇄 프린터 기억", ex); }
                log.Info($"발주서 인쇄 : {doc.PrinterSettings.PrinterName} {doc.PrinterSettings.Copies}부");
                try { doc.Print(); }
                catch (Exception ex)
                {
                    log.Error("발주서 인쇄", ex);
                    Ui.Warn(dlg, $"인쇄하지 못했어요.\n프린터({doc.PrinterSettings.PrinterName})가 켜져 있고 연결됐는지 확인해 주세요.\n\n오류 : {ex.Message}");
                }
            };
            bar.Items.Insert(0, go);
            bar.Items.Insert(1, printer);
            bar.Items.Insert(2, new ToolStripSeparator());
        }
        dlg.ShowDialog(owner);
    }

    /// <summary>고른 프린터의 A4 용지로 맞춘다 (프린터마다 용지 목록이 다름).</summary>
    private static void UseA4(PrintDocument doc)
    {
        if (!doc.PrinterSettings.IsValid) return;
        var a4 = doc.PrinterSettings.PaperSizes.Cast<PaperSize>().FirstOrDefault(p => p.Kind == PaperKind.A4);
        if (a4 is not null) doc.DefaultPageSettings.PaperSize = a4;
        doc.DefaultPageSettings.Landscape = false;
    }
}
