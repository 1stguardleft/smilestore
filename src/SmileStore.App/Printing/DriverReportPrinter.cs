using System.Drawing.Drawing2D;
using System.Drawing.Printing;
using SmileStore.App.Controls;
using SmileStore.Core.DailyClose;
using SmileStore.Core.Logging;
using SmileStore.Core.Reconcile;
using SmileStore.Core.Storage;

namespace SmileStore.App.Printing;

/// <summary>기사별 보고서 1쪽 : 그 기사의 몇 번째 쪽인지와 그 쪽에 들어갈 건(순번 포함).</summary>
internal sealed record DriverReportSheet(DriverPage Driver, int Index, IReadOnlyList<(DriverCase Case, int No)> Cases)
{
    public int Count { get; set; } = 1;
}

/// <summary>
/// 기사별 보고서 인쇄 (2026-12-17 사용자 요청, requirement 5.7) : A4 세로, 기사마다 새 쪽.
/// 한 건(머리·날짜·코스·전화·금액·품목 비교·확인메모)은 쪽 사이에서 자르지 않는다.
/// 좌표 단위는 포인트(pt), 내용 영역 W × H에 그린 뒤 실제 여백 안에 맞춰 줄이거나 늘린다.
/// </summary>
internal static class DriverReportPrinter
{
    private const float W = 535f, H = 780f;   // A4(595 × 842pt)에서 여백 30 · 31pt를 뺀 영역
    private const float FootH = 16f, Gap = 9f;
    private const string FontName = AppStyle.FontName;

    private static readonly Color Ink = Color.FromArgb(0x1F, 0x24, 0x30);
    private static readonly Color Mute = Color.FromArgb(0x5F, 0x67, 0x75);
    private static readonly Color Line = Color.FromArgb(0xD6, 0xDA, 0xE0);
    private static readonly Color LineSoft = Color.FromArgb(0xEE, 0xF0, 0xF2);
    private static readonly Color HeadFill = Color.FromArgb(0xF3, 0xF4, 0xF6);
    private static readonly Color Red = Color.FromArgb(0xB4, 0x23, 0x18);
    private static readonly Color Memo = Color.FromArgb(0xFF, 0xFB, 0xEB);

    // ---- 인쇄 창 ----

    /// <summary>인쇄 창(발주서 인쇄 창과 같은 모양 + 왼쪽 기사 고르기)을 띄운다.</summary>
    public static void Show(IWin32Window? owner, DriverReportData data, SettingsRepository settings, AppLog log)
    {
        if (PrinterSettings.InstalledPrinters.Count == 0)
            throw new InvalidOperationException("이 PC에 연결된 프린터가 없어 인쇄할 수 없습니다.\n프린터를 연결·설정한 뒤 다시 해 주세요.");

        var withCases = data.Pages.Where(p => p.Cases.Count > 0).Select(p => p.Driver).ToList();
        var chosen = new HashSet<string>(withCases);
        var sheets = Paginate(data, chosen);

        using var doc = new PrintDocument { DocumentName = "기사별 보고서" };
        doc.DefaultPageSettings.Landscape = false;
        doc.DefaultPageSettings.Margins = new Margins(42, 42, 42, 42);   // 1/100 인치 ≈ 10.7mm
        var saved = settings.Get(SettingsRepository.KeyOrderPrinter);
        if (!string.IsNullOrWhiteSpace(saved) && PrinterSettings.InstalledPrinters.Cast<string>().Contains(saved))
            doc.PrinterSettings.PrinterName = saved;
        else if (!doc.PrinterSettings.IsValid)
            doc.PrinterSettings.PrinterName = PrinterSettings.InstalledPrinters[0];
        OrderSheetPrinter.UseA4(doc);

        int next = 0, end = 0;
        doc.BeginPrint += (_, e) =>
        {
            var ps = doc.PrinterSettings;
            if (e.PrintAction != PrintAction.PrintToPreview && ps.PrintRange == PrintRange.SomePages)
            {
                next = Math.Clamp(ps.FromPage - 1, 0, Math.Max(0, sheets.Count - 1));
                end = Math.Clamp(ps.ToPage, next + 1, sheets.Count);
            }
            else { next = 0; end = sheets.Count; }
        };
        doc.PrintPage += (_, e) =>
        {
            if (sheets.Count == 0 || e.Graphics is null) { e.HasMorePages = false; return; }
            bool preview = doc.PrintController?.IsPreview ?? false;
            float hx = preview ? 0 : e.PageSettings.HardMarginX;
            float hy = preview ? 0 : e.PageSettings.HardMarginY;
            var m = e.MarginBounds;
            if (!preview)
            {
                var paf = e.PageSettings.PrintableArea;
                var pa = Rectangle.FromLTRB((int)Math.Ceiling(paf.Left), (int)Math.Ceiling(paf.Top), (int)Math.Floor(paf.Right), (int)Math.Floor(paf.Bottom));
                if (pa.Width > 0 && pa.Height > 0 && m.IntersectsWith(pa)) m = Rectangle.Intersect(m, pa);
            }
            var g = e.Graphics;
            g.PageUnit = GraphicsUnit.Point;
            var bounds = new RectangleF((m.X - hx) * 0.72f, (m.Y - hy) * 0.72f, m.Width * 0.72f, m.Height * 0.72f);
            DrawSheet(g, bounds, data, sheets[next]);
            next++;
            e.HasMorePages = next < end;
        };

        // 왼쪽 : 기사 고르기 (건이 없는 기사는 흐리게)
        var pick = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false, Margin = new Padding(0, 0, 0, 10) };
        pick.Controls.Add(new Label { Text = "기사", AutoSize = true, Font = AppStyle.Font(10.5f, true), ForeColor = AppStyle.TextPrimary, Margin = new Padding(0, 0, 0, 6) });
        Forms.OrderPrintForm? form = null;
        foreach (var p in data.Pages)
        {
            var text = p.Cases.Count > 0 ? $"{p.Driver}  {p.Cases.Count}건" : $"{p.Driver}  0건";
            if (p.Recent > 0) text += $" (최근 {p.Recent}건 뺌)";
            var cb = AntdKit.Check(text, 10.5f);
            cb.Checked = p.Cases.Count > 0;
            cb.Enabled = p.Cases.Count > 0;
            cb.Margin = new Padding(0, 0, 0, 4);
            var driver = p.Driver;
            cb.CheckedChanged += (_, _) =>
            {
                if (cb.Checked) chosen.Add(driver); else chosen.Remove(driver);
                sheets = Paginate(data, chosen);
                log.Info($"기사별 보고서 인쇄 창 : {driver} {(cb.Checked ? "고름" : "뺌")} → {sheets.Count}쪽");
                form?.SetPages(sheets.Count, Describe(data, chosen, sheets.Count));
            };
            pick.Controls.Add(cb);
        }

        form = new Forms.OrderPrintForm(doc, Math.Max(1, sheets.Count), 0, settings, log,
                                        kind: "기사별 보고서", description: Describe(data, chosen, sheets.Count), extra: pick);
        using (form) form.ShowDialog(owner);
    }

    private static string Describe(DriverReportData data, IReadOnlySet<string> chosen, int pages)
    {
        var cases = data.Pages.Where(p => chosen.Contains(p.Driver)).Sum(p => p.Cases.Count);
        var head = $"{PeriodText(data)} · 확인할 건 {cases}건 · {pages}쪽 · A4 세로";
        if (data.StoreFilter is { } s) head += $"\n점포 ‘{s}’만";
        if (data.Warning is { } w) head += $"\n⚠ {w}";
        return chosen.Count == 0 ? $"{PeriodText(data)}\n고른 기사가 없어요. 아래에서 기사를 골라 주세요." : head;
    }

    // ---- 쪽 나누기 ----

    /// <summary>고른 기사들의 쪽을 만든다 : 기사마다 새 쪽, 한 건이 쪽 아래를 넘으면 다음 쪽으로.</summary>
    public static List<DriverReportSheet> Paginate(DriverReportData data, IReadOnlySet<string> drivers)
    {
        using var bmp = new Bitmap(1, 1);
        using var g = Graphics.FromImage(bmp);
        g.PageUnit = GraphicsUnit.Point;
        var result = new List<DriverReportSheet>();
        foreach (var dp in data.Pages.Where(p => drivers.Contains(p.Driver) && p.Cases.Count > 0))
        {
            var mine = new List<DriverReportSheet>();
            var cur = new List<(DriverCase, int)>();
            float y = Header(g, false, data, dp, first: true);
            for (int i = 0; i < dp.Cases.Count; i++)
            {
                float h = Case(g, false, 0, dp.Cases[i], i + 1);
                if (cur.Count > 0 && y + h > H - FootH)
                {
                    mine.Add(new DriverReportSheet(dp, mine.Count, cur));
                    cur = [];
                    y = Header(g, false, data, dp, first: false);
                }
                cur.Add((dp.Cases[i], i + 1));
                y += h + Gap;
            }
            if (cur.Count > 0) mine.Add(new DriverReportSheet(dp, mine.Count, cur));
            foreach (var s in mine) s.Count = mine.Count;
            result.AddRange(mine);
        }
        return result;
    }

    // ---- 그리기 ----

    public static void DrawSheet(Graphics g, RectangleF bounds, DriverReportData data, DriverReportSheet sheet)
    {
        float scale = Math.Min(bounds.Width / W, bounds.Height / H);
        var state = g.Save();
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
        g.TranslateTransform(bounds.X + (bounds.Width - W * scale) / 2, bounds.Y);
        g.ScaleTransform(scale, scale);

        float y = Header(g, true, data, sheet.Driver, sheet.Index == 0);
        foreach (var (c, no) in sheet.Cases)
        {
            float h = Case(g, false, y, c, no);
            Case(g, true, y, c, no);
            y += h + Gap;
        }
        // 아래 : 기사 · 쪽 / 인쇄 시각
        using var f = Font(8f);
        Text(g, true, $"{sheet.Driver.Driver}  {sheet.Index + 1} / {sheet.Count}쪽", f, Mute, new RectangleF(0, H - 11, W / 2, 11));
        Text(g, true, $"{data.PrintedAt:yyyy-MM-dd HH:mm} 인쇄", f, Mute, new RectangleF(W / 2, H - 11, W / 2, 11), right: true);
        g.Restore(state);
    }

    /// <summary>쪽 머리. 첫 쪽은 제목·기간·합계·결과별 건수, 이어지는 쪽은 짧은 제목만. 높이를 돌려준다.</summary>
    private static float Header(Graphics g, bool draw, DriverReportData data, DriverPage dp, bool first)
    {
        float y = 0;
        if (!first)
        {
            using var tf = Font(12f, true);
            Text(g, draw, $"{dp.Driver} · 일정산 확인할 건 (이어서)", tf, Ink, new RectangleF(0, 0, W, 18));
            if (draw) { using var pen = new Pen(Ink, 1f); g.DrawLine(pen, 0, 21, W, 21); }
            return 30;
        }
        using (var tf = Font(17f, true))
            Text(g, draw, $"{dp.Driver} · 일정산 확인할 건", tf, Ink, new RectangleF(0, 0, W * 0.62f, 26));
        using (var mf = Font(8.5f))
        {
            var meta = $"{PeriodText(data)} 일정산 기준\n{data.PrintedAt:M월 d일} ({Dow(DateOnly.FromDateTime(data.PrintedAt))}) {data.PrintedAt:HH:mm} 인쇄";
            if (data.StoreFilter is { } s) meta += $"\n점포 ‘{s}’만";
            Text(g, draw, meta, mf, Mute, new RectangleF(W * 0.5f, 0, W * 0.5f, 40), right: true);
        }
        y = data.StoreFilter is null ? 30 : 38;
        if (draw) { using var pen = new Pen(Ink, 1.5f); g.DrawLine(pen, 0, y, W, y); }
        y += 8;

        // 합계 5칸
        var cells = new (string Label, string Value, bool Red)[]
        {
            ("확인할 건", $"{dp.Cases.Count}건", false),
            ("매장", $"{dp.StoreCount}곳", false),
            ("판매박사 합계", Won(dp.PanSum), false),
            ("세븐 합계", Won(dp.SevSum), false),
            ("차이 합계", Signed(dp.DiffSum), dp.DiffSum != 0),
        };
        float cw = W / cells.Length, ch = 32;
        using (var lf = Font(7.5f))
        using (var vf = Font(12f, true))
        using (var pen = new Pen(Line, 0.6f))
        {
            for (int i = 0; i < cells.Length; i++)
            {
                var r = new RectangleF(i * cw, y, cw, ch);
                if (draw) g.DrawRectangle(pen, r.X, r.Y, r.Width, r.Height);
                Text(g, draw, cells[i].Label, lf, Mute, new RectangleF(r.X + 6, r.Y + 3, r.Width - 12, 10));
                Text(g, draw, cells[i].Value, vf, cells[i].Red ? Red : Ink, new RectangleF(r.X + 6, r.Y + 13, r.Width - 12, 17));
            }
        }
        y += ch + 6;

        // 결과별 건수 · 뺀 건
        var parts = new[] { ReconcileStatus.금액다름, ReconcileStatus.세븐에없음, ReconcileStatus.판매박사에없음 }
            .Select(s => (s, n: dp.Cases.Count(c => c.Row.Status == s))).Where(x => x.n > 0)
            .Select(x => $"{StatusText(x.s)} {x.n}건").ToList();
        if (dp.Recent > 0) parts.Add($"출고 {DriverReport.RecentDays}일이 안 된 세븐 입고 없음 {dp.Recent}건은 뺐어요");
        using (var kf = Font(8.5f))
            y += Text(g, draw, string.Join(" · ", parts), kf, Mute, new RectangleF(0, y, W, 30)) + 2;
        if (data.Warning is { } w)
            using (var wf = Font(8.5f, true))
                y += Text(g, draw, "⚠ " + w, wf, Color.FromArgb(0x8A, 0x53, 0x00), new RectangleF(0, y, W, 30)) + 2;
        return y + 8;
    }

    /// <summary>건 1개를 그린다(draw = false면 높이만 잰다).</summary>
    private static float Case(Graphics g, bool draw, float y0, DriverCase c, int no)
    {
        var r = c.Row;
        float y = y0;
        const float pad = 7;
        using var pen = new Pen(Line, 0.6f);
        using var soft = new Pen(LineSoft, 0.5f);

        // 머리 띠 : 순번 · 결과 칩 · 점포 이름 · 코드·구분 · N일째
        const float headH = 21;
        if (draw) using (var b = new SolidBrush(HeadFill)) g.FillRectangle(b, 0, y, W, headH);
        float x = pad;
        using (var nf = Font(10f, true)) x += Text(g, draw, no.ToString(), nf, Ink, new RectangleF(x, y + 4, 24, 14), measureWidth: true) + 6;
        var (chipFore, chipFill) = ChipColors(r.Status);
        using (var cf = Font(8f, true))
        {
            var label = StatusText(r.Status);
            float tw = g.MeasureString(label, cf).Width;
            if (draw)
            {
                using var path = Round(new RectangleF(x, y + 4, tw + 8, 13), 6);
                using var fb = new SolidBrush(chipFill);
                g.FillPath(fb, path);
                Text(g, true, label, cf, chipFore, new RectangleF(x + 4, y + 5.5f, tw + 2, 12));
            }
            x += tw + 14;
        }
        using (var sf = Font(11f, true)) x += Text(g, draw, r.StoreName, sf, Ink, new RectangleF(x, y + 3, W * 0.45f, 16), measureWidth: true) + 8;
        using (var smf = Font(8.5f))
        {
            Text(g, draw, $"{r.StoreCode} · {r.Kind}", smf, Mute, new RectangleF(x, y + 5.5f, W * 0.25f, 12));
            using var af = Font(8.5f, true);
            Text(g, draw, $"{c.Age}일째", af, c.Age >= 7 ? Red : Mute, new RectangleF(W - 80, y + 5.5f, 80 - pad, 12), right: true);
        }
        y += headH + 5;

        // 날짜 · 코스 · 전화 (네 칸 : 작은 이름 + 값)
        var facts = new (string L, string V)[]
        {
            ("출고일", r.PanDate is { } p ? DateText(p) : "없음"),
            ("입고일", r.SevDate is { } s ? DateText(s) : "없음"),
            ("코스", c.CourseText),
            ("매장 전화", c.Contact.Length > 0 ? c.Contact : "없음"),
        };
        float[] fw = [0.2f, 0.2f, 0.34f, 0.26f];
        float fx = pad, fh = 0;
        using (var lf = Font(7.5f))
        using (var vf = Font(9.5f, true))
        {
            for (int i = 0; i < facts.Length; i++)
            {
                float w = (W - pad * 2) * fw[i];
                Text(g, draw, facts[i].L, lf, Mute, new RectangleF(fx, y, w - 6, 10));
                float vh = Text(g, draw, facts[i].V, vf, Ink, new RectangleF(fx, y + 10, w - 6, 40));
                fh = Math.Max(fh, 10 + vh);
                fx += w;
            }
        }
        y += fh + 5;

        // 금액 세 칸
        const float amtH = 27;
        var amts = new (string L, string V, bool Red)[]
        {
            ("판매박사", r.PanAmount is { } pa ? Won(pa) : "없음", false),
            ("세븐", r.SevAmount is { } sa ? Won(sa) : "없음", false),
            ("차이 (세븐 − 판매박사)", Signed(c.Diff), c.Diff != 0),
        };
        float aw = (W - pad * 2) / 3;
        using (var lf = Font(7.5f))
        using (var vf = Font(11.5f, true))
        {
            for (int i = 0; i < 3; i++)
            {
                var rr = new RectangleF(pad + i * aw, y, aw, amtH);
                if (draw) g.DrawRectangle(soft, rr.X, rr.Y, rr.Width, rr.Height);
                Text(g, draw, amts[i].L, lf, Mute, new RectangleF(rr.X + 6, rr.Y + 2, rr.Width - 12, 10));
                Text(g, draw, amts[i].V, vf, amts[i].Red ? Red : Ink, new RectangleF(rr.X + 6, rr.Y + 11, rr.Width - 12, 15));
            }
        }
        y += amtH + 5;

        // 앞뒤 날짜 두 표 (2026-12-17) : 왼쪽 판매박사 전표, 오른쪽 파트너포탈 입고·반품
        if (c.LedgerFrom != default)
        {
            float half = (W - pad * 2 - 8) / 2;
            float hp = Ledger(g, draw, pad, y, half, "판매박사 전표", "날짜", c, c.PanLedger, "이 기간 판매박사 전표 없음");
            float hs = Ledger(g, draw, pad + half + 8, y, half, "파트너포탈 입고·반품", "입고일", c, c.SevLedger, "이 기간 포탈 입고·반품 없음");
            y += Math.Max(hp, hs) + 2;
            if (c.LedgerNote.Length > 0)
                using (var nf = Font(7.5f))
                    y += Text(g, draw, c.LedgerNote, nf, Mute, new RectangleF(pad, y, W - pad * 2, 12));
            y += 5;
        }

        // 품목 비교
        if (c.Lines.Count > 0)
        {
            float tw = W - pad * 2;
            float[] cols = [0.40f, 0.20f, 0.20f, 0.20f];
            string[] heads = ["품목", "판매박사", "세븐", "차이"];
            const float rowH = 15f;
            using var hf = Font(7.5f, true);
            using var bf = Font(8.5f);
            using var df = Font(8.5f, true);
            if (draw) using (var hb = new SolidBrush(Color.FromArgb(0xF9, 0xFA, 0xFB))) g.FillRectangle(hb, pad, y, tw, rowH);
            float cx = pad;
            for (int i = 0; i < 4; i++)
            {
                Text(g, draw, heads[i], hf, Mute, new RectangleF(cx + 3, y + 2.5f, tw * cols[i] - 6, 10), right: i > 0, oneLine: true);
                cx += tw * cols[i];
            }
            y += rowH;
            if (draw) g.DrawLine(pen, pad, y, pad + tw, y);
            foreach (var l in c.Lines)
            {
                bool both = c.PanItems && c.SevItems;
                bool dif = both && l.Differs;
                var vals = new[]
                {
                    ShortName(l.Name) + (l.Note.Contains("바코드 미등록") ? " (바코드 미등록)" : ""),
                    QtyAmt(l.PanQty, l.PanAmount),
                    QtyAmt(l.SevQty, l.SevAmount),
                    !both ? "" : l.Differs ? $"{Signed(l.QtyDiff, "#,0.##")}개 · {Signed(l.AmountDiff)}" : "같음",
                };
                cx = pad;
                for (int i = 0; i < 4; i++)
                {
                    var color = dif ? Red : (vals[i] == "—" ? Mute : Ink);
                    Text(g, draw, vals[i], dif ? df : bf, color, new RectangleF(cx + 3, y + 2, tw * cols[i] - 6, 12), right: i > 0, oneLine: true);
                    cx += tw * cols[i];
                }
                y += rowH;
                if (draw) g.DrawLine(soft, pad, y, pad + tw, y);
            }
            y += 2;
        }
        using (var capf = Font(7.5f))
            y += Text(g, draw, c.ItemCaption, capf, Mute, new RectangleF(pad, y, W - pad * 2, 20)) + 4;

        // 확인메모
        using (var lf = Font(8f, true))
        using (var mf = Font(9f))
        {
            var memo = r.Memo.Trim();
            float labelW = 46;
            var mr = new RectangleF(pad + labelW, y + 2, W - pad * 2 - labelW - 4, 60);
            float mh = Text(g, false, memo.Length > 0 ? memo : "없음", mf, Ink, mr);
            float boxH = Math.Max(15, mh + 4);
            if (draw && memo.Length > 0) using (var mb = new SolidBrush(Memo)) g.FillRectangle(mb, pad, y, W - pad * 2, boxH);
            Text(g, draw, "확인메모", lf, Mute, new RectangleF(pad + 4, y + 3, labelW, 12));
            Text(g, draw, memo.Length > 0 ? memo : "없음", mf, memo.Length > 0 ? Ink : Mute, mr);
            y += boxH + pad - 2;
        }

        float h = y - y0;
        if (draw) g.DrawRectangle(pen, 0, y0, W, h);
        return h;
    }

    /// <summary>앞뒤 날짜 표 하나 : 제목(+기간), 머리(날짜·구분·금액·맞춤), 줄(이 건 노랑·확인할 건 빨강·맞은 건 회색). 높이를 돌려준다.</summary>
    private static float Ledger(Graphics g, bool draw, float x, float y0, float w, string title, string dateHead,
                                DriverCase c, IReadOnlyList<LedgerLine> lines, string empty)
    {
        float y = y0;
        using (var tf = Font(8.5f, true)) Text(g, draw, title, tf, Ink, new RectangleF(x, y, w * 0.6f, 12), oneLine: true);
        using (var pf = Font(7.5f))
            Text(g, draw, $"{c.LedgerFrom.Month}/{c.LedgerFrom.Day} ~ {c.LedgerTo.Month}/{c.LedgerTo.Day}", pf, Mute, new RectangleF(x + w * 0.5f, y + 1, w * 0.5f, 11), right: true, oneLine: true);
        y += 14;
        float[] cols = [0.25f, 0.13f, 0.26f, 0.36f];
        string[] heads = [dateHead, "구분", "금액", "맞춤"];
        const float headH = 13f;
        using var hf = Font(7.5f, true);
        using var bf = Font(8f);
        using var bb = Font(8f, true);
        using var nf = Font(6.8f);
        using var pen = new Pen(Line, 0.6f);
        using var soft = new Pen(LineSoft, 0.5f);
        if (draw) using (var hb = new SolidBrush(Color.FromArgb(0xF9, 0xFA, 0xFB))) g.FillRectangle(hb, x, y, w, headH);
        float cx = x;
        for (int i = 0; i < 4; i++)
        {
            Text(g, draw, heads[i], hf, Mute, new RectangleF(cx + 3, y + 2, w * cols[i] - 6, 10), right: i == 2, oneLine: true);
            cx += w * cols[i];
        }
        y += headH;
        if (draw) g.DrawLine(pen, x, y, x + w, y);
        if (lines.Count == 0)
        {
            using var ef = Font(8f);
            Text(g, draw, empty, ef, Mute, new RectangleF(x, y + 4, w, 12), oneLine: true);
            y += 20;
            if (draw) g.DrawLine(soft, x, y, x + w, y);
            return y - y0;
        }
        foreach (var l in lines)
        {
            float rowH = l.Note.Length > 0 ? 23f : 14f;
            if (draw && l.Mark == LedgerMark.This)
                using (var fb = new SolidBrush(Color.FromArgb(0xFF, 0xF3, 0xC4))) g.FillRectangle(fb, x, y, w, rowH);
            var color = l.Mark switch { LedgerMark.Check => Red, LedgerMark.Ok => Mute, _ => Ink };
            var font = l.Mark == LedgerMark.Ok ? bf : bb;
            var vals = new[] { DateText(l.Date), l.Kind.ToString(), Won(l.Amount), l.Match };
            cx = x;
            for (int i = 0; i < 4; i++)
            {
                Text(g, draw, vals[i], font, color, new RectangleF(cx + 3, y + 2, w * cols[i] - 6, 11), right: i == 2, oneLine: true);
                cx += w * cols[i];
            }
            if (l.Note.Length > 0)
                Text(g, draw, l.Note, nf, Color.FromArgb(0x8A, 0x53, 0x00), new RectangleF(x + w * 0.38f + 3, y + 13, w * 0.62f - 6, 9), right: true, oneLine: true);
            y += rowH;
            if (draw) g.DrawLine(soft, x, y, x + w, y);
        }
        return y - y0;
    }

    // ---- 글자 ----

    private static Font Font(float size, bool bold = false) => new(FontName, size, bold ? FontStyle.Bold : FontStyle.Regular, GraphicsUnit.Point);

    /// <summary>글을 그리거나 잰다. 높이(measureWidth면 폭)를 돌려준다.</summary>
    private static float Text(Graphics g, bool draw, string text, Font font, Color color, RectangleF r,
                              bool right = false, bool oneLine = false, bool measureWidth = false)
    {
        using var fmt = new StringFormat(StringFormat.GenericTypographic) { Alignment = right ? StringAlignment.Far : StringAlignment.Near, Trimming = StringTrimming.EllipsisCharacter };
        fmt.FormatFlags |= StringFormatFlags.MeasureTrailingSpaces;
        if (oneLine || measureWidth) fmt.FormatFlags |= StringFormatFlags.NoWrap;
        var size = g.MeasureString(text, font, new SizeF(r.Width, oneLine || measureWidth ? font.GetHeight(g) * 1.2f : 10000), fmt);
        if (draw)
        {
            using var b = new SolidBrush(color);
            // 한 줄 글은 칸 높이가 글자 줄 높이보다 낮으면 GDI+가 아예 그리지 않으므로 줄 높이만큼은 둔다
            var box = new RectangleF(r.X, r.Y, r.Width, Math.Max(r.Height, (oneLine || measureWidth ? font.GetHeight(g) : size.Height) + 1));
            g.DrawString(text, font, b, box, fmt);
        }
        return measureWidth ? Math.Min(size.Width, r.Width) : size.Height;
    }

    private static GraphicsPath Round(RectangleF r, float radius)
    {
        var p = new GraphicsPath();
        float d = Math.Min(radius * 2, r.Height);
        p.AddArc(r.X, r.Y, d, d, 180, 90);
        p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        p.CloseFigure();
        return p;
    }

    private static string StatusText(ReconcileStatus s) => s switch
    {
        ReconcileStatus.금액다름 => "금액 불일치",
        ReconcileStatus.세븐에없음 => "세븐 입고 없음",
        ReconcileStatus.판매박사에없음 => "판매박사 전표 없음",
        _ => s.ToDisplay(),
    };

    private static (Color Fore, Color Fill) ChipColors(ReconcileStatus s) => s switch
    {
        ReconcileStatus.금액다름 => (Red, Color.FromArgb(0xFE, 0xE4, 0xE2)),
        ReconcileStatus.세븐에없음 => (Color.FromArgb(0x8A, 0x53, 0x00), Color.FromArgb(0xFE, 0xF3, 0xD7)),
        _ => (Color.FromArgb(0x1D, 0x4E, 0xD8), Color.FromArgb(0xEA, 0xF1, 0xFE)),
    };

    private static string Won(decimal v) => (v < 0 ? "−" : "") + Math.Abs(v).ToString("N0");
    private static string Signed(decimal v, string fmt = "N0") => (v > 0 ? "+" : v < 0 ? "−" : "") + Math.Abs(v).ToString(fmt);
    private static string QtyAmt(decimal? q, decimal? a) =>
        q is not { } x ? "—" : $"{x.ToString("#,0.##")}개 · {(a is { } m ? Won(m) : "원가 없음")}";
    private static string ShortName(string n) => n.StartsWith("스마일)") ? n["스마일)".Length..] : n;

    private static string Dow(DateOnly d) => "일월화수목금토"[(int)d.DayOfWeek].ToString();
    private static string DateText(DateOnly d) => $"{d.Month}/{d.Day} ({Dow(d)})";

    private static string PeriodText(DriverReportData data) =>
        data.From == data.To ? $"{data.From.Month}월 {data.From.Day}일 ({Dow(data.From)})"
        : data.From.Month == data.To.Month ? $"{data.From.Month}월 {data.From.Day}일 ~ {data.To.Day}일"
        : $"{data.From:M월 d일} ~ {data.To:M월 d일}";
}
