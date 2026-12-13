using System.Drawing.Drawing2D;
using SmileStore.Core.Course;
using L = SmileStore.Core.Course.OrderSheetLayout;

namespace SmileStore.App.Printing;

/// <summary>
/// 발주서 1쪽을 그린다 (바로 인쇄·미리보기용, plan 6.5). 엑셀 발주서와 같은 배치(OrderSheetLayout)를
/// 엑셀 없이 직접 그려 엑셀 설치 여부와 무관하게 인쇄한다. 좌표 단위는 포인트(pt).
/// </summary>
internal static class OrderSheetRenderer
{
    /// <summary>품목·수량(재고·출고·반품) 열 너비(pt). 엑셀 열 너비와 같게 맞춘다.</summary>
    private static readonly float ItemPt = (float)L.WidthToPoints(L.ItemColumnWidth);
    private static readonly float QtyPt = (float)L.WidthToPoints(L.QtyColumnWidth);

    /// <summary>매장 칸 1개 너비(pt).</summary>
    private static float StorePt => ItemPt + QtyPt * (L.ColumnsPerStore - 1);

    /// <summary>실제 선 굵기(pt). 축소해서 그려도 이 굵기로 보이도록 배율로 나눠 쓴다.</summary>
    private const float ThinPt = 0.5f, MediumPt = 1.5f;

    private static readonly Color StoreFill = ColorTranslator.FromHtml(L.StoreFillHex);

    /// <summary>
    /// bounds(포인트, 그릴 영역) 안에 sheet의 pageIndex쪽을 1쪽에 맞춰 그린다(가로 가운데).
    /// g.PageUnit은 Point여야 한다.
    /// </summary>
    public static void DrawPage(Graphics g, RectangleF bounds, OrderSheet sheet, int pageIndex)
    {
        var pages = sheet.Pages;
        var stores = pages[pageIndex];
        int itemRows = sheet.ItemRows;

        float width = StorePt * L.StoresPerRow;
        float height = (float)L.PageHeight(itemRows);
        float scale = Math.Min(bounds.Width / width, bounds.Height / height);

        var state = g.Save();
        g.SmoothingMode = SmoothingMode.None;
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
        g.TranslateTransform(bounds.X + (bounds.Width - width * scale) / 2, bounds.Y);
        g.ScaleTransform(scale, scale);

        using var thin = new Pen(Color.Black, ThinPt / scale);
        using var medium = new Pen(Color.Black, MediumPt / scale);
        using var fill = new SolidBrush(StoreFill);

        // 제목 줄
        float y = 0;
        var title = pages.Count == 1 ? sheet.Title : $"{sheet.Title} ({pageIndex + 1}/{pages.Count})";
        var titleRect = new RectangleF(0, y, ItemPt * 2 + QtyPt * 3, (float)L.TitleHeight);   // 엑셀 A~E
        DrawText(g, title, titleRect, (float)L.TitleFont, FontStyle.Bold, center: true);
        g.DrawLine(medium, titleRect.Left, titleRect.Bottom, titleRect.Right, titleRect.Bottom);
        var dateRect = new RectangleF(StorePt * 4, y, StorePt * 2, (float)L.TitleHeight);
        DrawText(g, sheet.DateText, dateRect, (float)L.DateFont, FontStyle.Regular, center: true);
        g.DrawLine(medium, dateRect.Left, dateRect.Bottom, dateRect.Right, dateRect.Bottom);
        y += (float)L.TitleHeight;

        float blockH = (float)L.BlockHeight(itemRows);
        for (int b = 0; b < L.BlocksPerPage; b++)
        {
            float top = y + b * blockH;
            for (int s = 0; s < L.StoresPerRow; s++)
            {
                int index = b * L.StoresPerRow + s;
                var store = index < stores.Count ? stores[index] : null;
                DrawStore(g, store, sheet.Items, itemRows, StorePt * s, top, thin, medium, fill);
            }
        }
        g.Restore(state);
    }

    private static void DrawStore(Graphics g, OrderSheetStore? store, IReadOnlyList<string> items, int itemRows,
                                  float x, float top, Pen thin, Pen medium, Brush fill)
    {
        float w = StorePt;
        int n = L.ColumnsPerStore;
        var colX = Enumerable.Range(0, n).Select(k => k == 0 ? x : x + ItemPt + QtyPt * (k - 1)).ToArray();
        var colW = Enumerable.Range(0, n).Select(k => k == 0 ? ItemPt : QtyPt).ToArray();
        float y = top;

        // 매장 이름
        var nameRect = new RectangleF(x, y, w, (float)L.StoreNameHeight);
        g.FillRectangle(fill, nameRect);
        if (store is not null) DrawText(g, store.Name, nameRect, (float)L.StoreNameFont, FontStyle.Bold, center: true);
        y += nameRect.Height;
        g.DrawLine(thin, x, y, x + w, y);

        // 연락처
        var contactRect = new RectangleF(x, y, w, (float)L.ContactHeight);
        if (store is not null && store.Contact.Length > 0)
            DrawText(g, store.Contact, contactRect, (float)L.ContactFont, FontStyle.Regular, center: true);
        y += contactRect.Height;
        g.DrawLine(thin, x, y, x + w, y);

        // 품목 / 재고 / 출고 / 반품 + 품목 행
        float gridTop = y;
        for (int k = 0; k < n; k++)
            DrawText(g, L.Heads[k], new RectangleF(colX[k], y, colW[k], (float)L.HeaderHeight),
                     (float)L.HeaderFont, FontStyle.Regular, center: true);
        y += (float)L.HeaderHeight;
        g.DrawLine(thin, x, y, x + w, y);
        for (int i = 0; i < itemRows; i++)
        {
            if (i < items.Count)
                DrawText(g, items[i], new RectangleF(x + 2, y, ItemPt - 4, (float)L.ItemHeight),
                         (float)L.ItemFont, FontStyle.Regular, center: false);
            if (store is not null)
            {
                for (int k = 1; k < n; k++)
                    DrawText(g, store.QtyAt(k, i), new RectangleF(colX[k], y, colW[k], (float)L.ItemHeight), (float)L.ItemFont,
                             k == 2 ? FontStyle.Bold : FontStyle.Regular, center: true);
            }
            y += (float)L.ItemHeight;
            g.DrawLine(thin, x, y, x + w, y);
        }
        for (int k = 1; k < n; k++) g.DrawLine(thin, colX[k], gridTop, colX[k], y);

        // 메모 칸 (매장 메모, 없으면 빈 칸) + 매장 칸 바깥 굵은 선
        var memoRect = new RectangleF(x + 2, y, w - 4, (float)(L.Memo1Height + L.Memo2Height));
        if (store is not null && store.Memo.Length > 0)
            DrawText(g, store.Memo, memoRect, (float)L.ContactFont, FontStyle.Regular, center: false);
        y += (float)(L.Memo1Height + L.Memo2Height);
        g.DrawRectangle(medium, x, top, w, y - top);
    }

    /// <summary>칸 안에 글자를 그린다. 칸보다 길면 글자를 줄여 맞춘다(엑셀 "셀에 맞춤"과 같음).</summary>
    private static void DrawText(Graphics g, string text, RectangleF rect, float sizePt, FontStyle style, bool center)
    {
        if (string.IsNullOrEmpty(text)) return;
        using var format = new StringFormat(StringFormatFlags.NoWrap)
        {
            Alignment = center ? StringAlignment.Center : StringAlignment.Near,
            LineAlignment = StringAlignment.Center,
            Trimming = StringTrimming.None,
        };
        float size = sizePt;
        var font = new Font(L.FontName, size, style, GraphicsUnit.Point);
        try
        {
            var measured = g.MeasureString(text, font, PointF.Empty, format);
            float room = rect.Width - 4;
            if (measured.Width > room && measured.Width > 0)
            {
                size = Math.Max(6f, size * room / measured.Width);
                font.Dispose();
                font = new Font(L.FontName, size, style, GraphicsUnit.Point);
            }
            g.DrawString(text, font, Brushes.Black, rect, format);
        }
        finally
        {
            font.Dispose();
        }
    }
}
