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
    /// bounds(포인트, 그릴 영역) 안에 sheet의 pageIndex쪽을 1쪽에 맞춰 그린다.
    /// 세로(또는 가로)가 먼저 차는 배율로 글자·줄 높이를 정하고, 가로가 남으면 칸 너비만 넓혀 가로를 꽉 채운다
    /// (2026-12-14 사용자 요청 : 글자 모양은 그대로, 왼쪽·오른쪽 여백을 줄이면 그만큼 칸이 넓어짐).
    /// g.PageUnit은 Point여야 한다.
    /// </summary>
    public static void DrawPage(Graphics g, RectangleF bounds, OrderSheet sheet, int pageIndex)
    {
        var pages = sheet.Pages;
        var stores = pages[pageIndex];
        int itemRows = sheet.ItemRows;

        // 바깥 굵은 선은 칸 테두리 가운데에 그려져 절반이 바깥으로 나가므로, 그만큼 안쪽에 그린다
        // (2026-12-15 : 가로를 꽉 채운 뒤 맨 오른쪽 굵은 선이 인쇄 영역 끝에 걸려 잘렸음)
        float edge = MediumPt;
        bounds = RectangleF.FromLTRB(bounds.Left + edge, bounds.Top + edge, bounds.Right - edge, bounds.Bottom - edge);
        if (bounds.Width <= 0 || bounds.Height <= 0) return;

        float width = StorePt * L.StoresPerRow;
        float height = (float)L.PageHeight(itemRows);
        float scale = Math.Min(bounds.Width / width, bounds.Height / height);
        // 가로로 남는 만큼 칸 너비를 넓힘(배율 scale 안 좌표). 글자는 같은 배율이라 모양이 그대로
        float widen = Math.Max(1f, bounds.Width / scale / width);
        var cols = new Cols(ItemPt * widen, QtyPt * widen);

        var state = g.Save();
        g.SmoothingMode = SmoothingMode.None;
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
        g.TranslateTransform(bounds.X + (bounds.Width - cols.Store * L.StoresPerRow * scale) / 2, bounds.Y);
        g.ScaleTransform(scale, scale);

        using var thin = new Pen(Color.Black, ThinPt / scale);
        using var medium = new Pen(Color.Black, MediumPt / scale);
        using var fill = new SolidBrush(StoreFill);

        // 제목 줄
        float y = 0;
        var title = pages.Count == 1 ? sheet.Title : $"{sheet.Title} ({pageIndex + 1}/{pages.Count})";
        var titleRect = new RectangleF(0, y, cols.Item * 2 + cols.Qty * 3, (float)L.TitleHeight);   // 엑셀 A~E
        DrawText(g, title, titleRect, (float)L.TitleFont, FontStyle.Bold, center: true);
        g.DrawLine(medium, titleRect.Left, titleRect.Bottom, titleRect.Right, titleRect.Bottom);
        var dateRect = new RectangleF(cols.Store * 4, y, cols.Store * 2, (float)L.TitleHeight);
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
                DrawStore(g, cols, store, sheet.Items, itemRows, cols.Store * s, top, thin, medium, fill);
            }
        }
        g.Restore(state);
    }

    /// <summary>이번 쪽의 열 너비(pt) : 품목 열, 수량 열 하나, 매장 칸 하나.</summary>
    private readonly record struct Cols(float Item, float Qty)
    {
        public float Store => Item + Qty * (L.ColumnsPerStore - 1);
    }

    private static void DrawStore(Graphics g, Cols cols, OrderSheetStore? store, IReadOnlyList<string> items, int itemRows,
                                  float x, float top, Pen thin, Pen medium, Brush fill)
    {
        float w = cols.Store;
        int n = L.ColumnsPerStore;
        var colX = Enumerable.Range(0, n).Select(k => k == 0 ? x : x + cols.Item + cols.Qty * (k - 1)).ToArray();
        var colW = Enumerable.Range(0, n).Select(k => k == 0 ? cols.Item : cols.Qty).ToArray();
        float y = top;

        // 매장 이름
        var nameRect = new RectangleF(x, y, w, (float)L.StoreNameHeight);
        g.FillRectangle(fill, nameRect);
        // 점포명 : 굵게, 이름 칸 안에서 가장 크게 (2026-12-15 사용자 요청)
        if (store is not null) DrawFitted(g, store.Name, nameRect, FontStyle.Bold, padX: 20, padY: 7);
        y += nameRect.Height;
        g.DrawLine(thin, x, y, x + w, y);

        // 연락처
        var contactRect = new RectangleF(x, y, w, (float)L.ContactHeight);
        if (store is not null && store.Contact.Length > 0)
            DrawFitted(g, store.Contact, contactRect, FontStyle.Bold, padX: 10, padY: 4); // 연락처 칸을 꽉 채움 (2026-12-15)
        y += contactRect.Height;
        g.DrawLine(thin, x, y, x + w, y);

        // 품목 / 재고 / 반품 / 출고 + 품목 행
        float gridTop = y;
        for (int k = 0; k < n; k++)
            DrawText(g, L.Heads[k], new RectangleF(colX[k], y, colW[k], (float)L.HeaderHeight),
                     (float)L.HeaderFont, FontStyle.Regular, center: true);
        y += (float)L.HeaderHeight;
        g.DrawLine(thin, x, y, x + w, y);
        for (int i = 0; i < itemRows; i++)
        {
            if (i < items.Count)
                DrawText(g, items[i], new RectangleF(x + 2, y, cols.Item - 4, (float)L.ItemHeight),
                         (float)L.ItemFont, FontStyle.Regular, center: false);
            if (store is not null)
            {
                // 재고·반품·출고 숫자 : 모두 굵게, 칸을 꽉 채움 (2026-12-15 사용자 요청)
                for (int k = 1; k < n; k++)
                    DrawFitted(g, store.QtyAt(k, i), new RectangleF(colX[k], y, colW[k], (float)L.ItemHeight),
                               FontStyle.Bold, padX: 7, padY: 3);
            }
            y += (float)L.ItemHeight;
            g.DrawLine(thin, x, y, x + w, y);
        }
        for (int k = 1; k < n; k++) g.DrawLine(thin, colX[k], gridTop, colX[k], y);

        // 메모 칸 (매장 메모, 없으면 빈 칸) + 매장 칸 바깥 굵은 선
        var memoRect = new RectangleF(x + 2, y, w - 4, (float)(L.Memo1Height + L.Memo2Height));
        // 메모 : 굵게, 메모 칸을 꽉 채움 (2026-12-15 사용자 요청)
        if (store is not null && store.Memo.Length > 0)
            DrawFitted(g, store.Memo.ReplaceLineEndings(" "), memoRect, FontStyle.Bold, padX: 8, padY: 5);
        y += (float)(L.Memo1Height + L.Memo2Height);
        g.DrawRectangle(medium, x, top, w, y - top);
    }

    /// <summary>
    /// 칸 안에 글자를 실제 찍히는 모양(잉크 크기) 기준으로 가능한 한 크게, 가운데에 그린다(글자 비율 유지).
    /// 위아래·좌우 여유(padX, padY, 그리는 좌표 단위)를 빼고 칸을 넘지 않는다.
    /// </summary>
    private static void DrawFitted(Graphics g, string text, RectangleF rect, FontStyle style, float padX, float padY)
    {
        if (string.IsNullOrWhiteSpace(text)) return;
        float availW = rect.Width - padX * 2, availH = rect.Height - padY * 2;
        if (availW <= 0 || availH <= 0) return;
        using var family = new FontFamily(L.FontName);
        using var path = new GraphicsPath();
        path.AddString(text, family, (int)style, 100f, PointF.Empty, StringFormat.GenericTypographic);
        var b = path.GetBounds();
        if (b.Width <= 0 || b.Height <= 0) return;
        float s = Math.Min(availW / b.Width, availH / b.Height);
        using var m = new Matrix();
        m.Translate(rect.X + rect.Width / 2, rect.Y + rect.Height / 2);
        m.Scale(s, s);
        m.Translate(-(b.X + b.Width / 2), -(b.Y + b.Height / 2));
        path.Transform(m);
        var mode = g.SmoothingMode;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.FillPath(Brushes.Black, path);
        g.SmoothingMode = mode;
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
