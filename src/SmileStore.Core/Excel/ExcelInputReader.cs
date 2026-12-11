using System.Globalization;
using ClosedXML.Excel;
using SmileStore.Core.Reconcile;

namespace SmileStore.Core.Excel;

/// <summary>
/// 엑셀 종류.
/// Pan = 판매박사 전표 목록, Sev = 세븐 입고/반품 행 단위(파트너포탈 직납 입고 내역 조정 › 조회 탭과 같은 모양).
/// </summary>
public enum InputKind { Unknown, Pan, Sev }

/// <summary>
/// [넣는곳] 엑셀(판매박사 전표 목록 / 세븐일레븐 입고·반품)을 대사 입력 행으로 읽는다.
/// 머리글로 종류를 자동 판별하고 컬럼을 찾는 방식은 modDailyClose.bas와 동일하다.
/// </summary>
public static class ExcelInputReader
{
    /// <summary>파일의 첫 시트 머리글로 종류를 판별한다.</summary>
    public static InputKind Detect(string path)
    {
        using var wb = new XLWorkbook(path);
        var ws = wb.Worksheet(1);
        return Detect(ws);
    }

    private static InputKind Detect(IXLWorksheet ws)
    {
        if (FindCol(ws, 1, "상호명/고객") > 0 && FindCol(ws, 1, "거래금액") > 0)
            return InputKind.Pan;
        if (FindCol(ws, 1, "점포코드") > 0 && FindCol(ws, 1, "매입구분") > 0)
            return InputKind.Sev;
        return InputKind.Unknown;
    }

    /// <summary>판매박사 전표 엑셀을 읽는다.</summary>
    public static IReadOnlyList<PanRow> ReadPan(string path)
    {
        using var wb = new XLWorkbook(path);
        var ws = wb.Worksheet(1);
        int cName = FindCol(ws, 1, "상호명/고객");
        int cDate = FindCol(ws, 1, "거래날짜");
        int cAmt = FindCol(ws, 1, "거래금액");
        int cVendor = FindCol(ws, 1, "업체구분");

        if (cDate == 0)
            throw new ReconcileException("판매박사 파일에서 [거래날짜] 열을 찾지 못했습니다.");

        var rows = new List<PanRow>();
        int lastRow = LastRow(ws);
        for (int r = 2; r <= lastRow; r++)
        {
            var name = CellText(ws, r, cName);
            if (string.IsNullOrWhiteSpace(name)) continue;
            var date = CellDate(ws, r, cDate);
            if (date is null) continue;
            var amount = CellNum(ws, r, cAmt);
            var vendor = cVendor > 0 ? CellText(ws, r, cVendor) : null;
            rows.Add(new PanRow(name.Trim(), amount, date.Value, vendor));
        }
        return rows;
    }

    /// <summary>세븐일레븐 입고/반품 엑셀을 읽는다.</summary>
    public static IReadOnlyList<SevRow> ReadSev(string path)
    {
        using var wb = new XLWorkbook(path);
        var ws = wb.Worksheet(1);
        int cCode = FindCol(ws, 1, "점포코드");
        int cName = FindCol(ws, 1, "점포명");
        int cDate = FindCol(ws, 1, "입고일자");
        int cKind = FindCol(ws, 1, "매입구분");
        int cQty = FindCol(ws, 1, "수량");
        int cAdj = FindCol(ws, 1, "조정일자");

        if (cDate == 0 || cCode == 0 || cKind == 0)
            throw new ReconcileException("세븐일레븐 파일에서 필요한 열(점포코드/입고일자/매입구분)을 찾지 못했습니다.");

        // 금액 열: 2행의 과세/부가세/면세/영세 합계(머리글이 2줄). 없으면 1행의 입고원가.
        var amtCols = new List<int>();
        foreach (var label in new[] { "과세", "부가세", "면세", "영세" })
        {
            int c = FindCol(ws, 2, label);
            if (c > 0) amtCols.Add(c);
        }
        int firstRow;
        if (amtCols.Count > 0)
        {
            firstRow = 3;
        }
        else
        {
            int c = FindCol(ws, 1, "입고원가");
            if (c > 0) amtCols.Add(c);
            firstRow = 2;
        }

        var rows = new List<SevRow>();
        int lastRow = LastRow(ws);
        for (int r = firstRow; r <= lastRow; r++)
        {
            var codeRaw = CellText(ws, r, cCode);
            if (string.IsNullOrWhiteSpace(codeRaw)) continue;
            if (codeRaw.Replace(" ", "") == "합계") continue;
            var date = CellDate(ws, r, cDate);
            if (date is null) continue;

            decimal amount = 0;
            foreach (var c in amtCols) amount += CellNum(ws, r, c);

            var name = cName > 0 ? CellText(ws, r, cName) : "";
            var kind = cKind > 0 ? CellText(ws, r, cKind) : "";
            var qty = cQty > 0 ? CellNum(ws, r, cQty) : 0m;
            var adj = cAdj > 0 ? CellDate(ws, r, cAdj) : null;

            rows.Add(new SevRow(codeRaw.Trim(), name.Trim(), date.Value, kind, qty, amount, adj));
        }
        return rows;
    }

    // ---- 셀 읽기 유틸 ----

    private static int LastRow(IXLWorksheet ws)
    {
        var used = ws.LastRowUsed();
        return used?.RowNumber() ?? 1;
    }

    private static int LastCol(IXLWorksheet ws)
    {
        var used = ws.LastColumnUsed();
        return used?.ColumnNumber() ?? 1;
    }

    /// <summary>지정한 행(r)에서 정규화된 머리글이 label과 같은 열 번호를 찾는다(없으면 0).</summary>
    private static int FindCol(IXLWorksheet ws, int r, string label)
    {
        int lastCol = LastCol(ws);
        for (int c = 1; c <= lastCol; c++)
        {
            if (Norm(CellText(ws, r, c)) == label)
                return c;
        }
        return 0;
    }

    private static string Norm(string? s)
    {
        if (string.IsNullOrEmpty(s)) return "";
        return s.Replace(" ", "").Replace(" ", "")
                .Replace("\n", "").Replace("\r", "");
    }

    private static string CellText(IXLWorksheet ws, int r, int c)
    {
        if (c <= 0) return "";
        var cell = ws.Cell(r, c);
        var v = cell.Value;
        if (v.IsBlank) return "";
        if (v.IsText) return v.GetText();
        return cell.GetString();
    }

    private static decimal CellNum(IXLWorksheet ws, int r, int c)
    {
        if (c <= 0) return 0m;
        var v = ws.Cell(r, c).Value;
        if (v.IsNumber) return (decimal)v.GetNumber();
        if (v.IsText)
        {
            var t = v.GetText().Replace(",", "").Trim();
            if (decimal.TryParse(t, NumberStyles.Any, CultureInfo.InvariantCulture, out var d)) return d;
            if (decimal.TryParse(t, NumberStyles.Any, CultureInfo.CurrentCulture, out d)) return d;
        }
        return 0m;
    }

    private static DateOnly? CellDate(IXLWorksheet ws, int r, int c)
    {
        if (c <= 0) return null;
        var v = ws.Cell(r, c).Value;
        if (v.IsDateTime) return DateOnly.FromDateTime(v.GetDateTime());
        if (v.IsNumber)
        {
            double serial = v.GetNumber();
            if (serial is > 30000 and < 80000)
                return DateOnly.FromDateTime(DateTime.FromOADate(serial));
            return null;
        }
        if (v.IsText) return ParseDateText(v.GetText());
        return null;
    }

    private static DateOnly? ParseDateText(string raw)
    {
        var s = raw.Trim().Replace('.', '-').Replace('/', '-');
        if (s.Length >= 10 && s[4] == '-' && s[7] == '-'
            && DateOnly.TryParseExact(s[..10], "yyyy-MM-dd", CultureInfo.InvariantCulture,
                DateTimeStyles.None, out var d))
            return d;
        if (s.Length == 8 && s.All(char.IsDigit)
            && DateOnly.TryParseExact(s, "yyyyMMdd", CultureInfo.InvariantCulture,
                DateTimeStyles.None, out d))
            return d;
        if (DateTime.TryParse(raw, CultureInfo.CurrentCulture, DateTimeStyles.None, out var dt))
            return DateOnly.FromDateTime(dt);
        return null;
    }
}
