using System.Globalization;
using ClosedXML.Excel;
using SmileStore.Core.Reconcile;

namespace SmileStore.Core.Excel;

/// <summary>
/// 엑셀 종류.
/// Sev = 세븐 입고/반품 행 단위(매입구분 열이 있는 예전 형식),
/// SevStore = 파트너포탈 "직납 매입 매출 조회 › 점포별" 엑셀(점포 1행에 입고·반품 금액이 열로 나란히).
/// </summary>
public enum InputKind { Unknown, Pan, Sev, SevStore }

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
        if (FindSevStoreHeaderRow(ws) > 0)
            return InputKind.SevStore;
        return InputKind.Unknown;
    }

    /// <summary>세븐 자료 엑셀(두 형식 모두)을 읽는다. 점포별 형식은 날짜 열이 없어 대상일을 넣는다.</summary>
    public static IReadOnlyList<SevRow> ReadSevAny(string path, DateOnly targetDate)
    {
        return Detect(path) switch
        {
            InputKind.Sev => ReadSev(path),
            InputKind.SevStore => ReadSevStore(path, targetDate),
            _ => throw new ReconcileException($"세븐일레븐 자료 형식이 아닙니다.\n{Path.GetFileName(path)}"),
        };
    }

    // 점포별 엑셀의 금액 묶음(2줄 머리글의 윗줄)과 아랫줄 세부 열
    private static readonly string[] SevStoreSubLabels = ["과세", "부가세", "면세", "영세"];

    /// <summary>앞쪽 10행에서 "점포코드"와 "입고금액"·"반품금액"이 함께 있는 머리글 행을 찾는다(없으면 0).</summary>
    private static int FindSevStoreHeaderRow(IXLWorksheet ws)
    {
        int last = Math.Min(LastRow(ws), 10);
        for (int r = 1; r <= last; r++)
        {
            if (FindCol(ws, r, "점포코드") > 0 && FindCol(ws, r, "입고금액") > 0 && FindCol(ws, r, "반품금액") > 0)
                return r;
        }
        return 0;
    }

    /// <summary>
    /// 파트너포탈 "직납 매입 매출 조회 › 점포별" 엑셀을 읽는다.
    /// 점포 1행에 입고금액·반품금액·실입고금액(각각 과세/부가세/면세/영세)이 나란히 있으므로
    /// 점포마다 입고 행(+)과 반품 행(−)으로 나눠 대사 엔진 입력(SevRow)으로 만든다.
    /// 이 화면에는 입고일자·수량·조정일자가 없으므로 날짜는 조회한 대상일, 수량 0, 조정일자 없음.
    /// </summary>
    /// <remarks>
    /// 포탈 그리드의 "입고금액-영세" 칸은 반품 영세 값을 잘못 보여 준다(화면 정의 오류).
    /// 그래서 입고 금액은 가능하면 실입고금액(= 입고 − 반품) + 반품금액으로 다시 계산한다.
    /// 반품금액은 양수로 나오므로(실입고 = 입고 − 반품) 반품 행 금액은 음수로 바꾼다.
    /// </remarks>
    public static IReadOnlyList<SevRow> ReadSevStore(string path, DateOnly targetDate)
    {
        using var wb = new XLWorkbook(path);
        var ws = wb.Worksheet(1);
        int head = FindSevStoreHeaderRow(ws);
        if (head == 0)
            throw new ReconcileException("세븐일레븐 점포별 파일에서 머리글(점포코드/입고금액/반품금액)을 찾지 못했습니다.");

        int sub = head + 1;
        int cCode = FindCol(ws, head, "점포코드");
        int cName = FindCol(ws, head, "점포명");
        var inCols = GroupCols(ws, head, sub, "입고금액");
        var rtCols = GroupCols(ws, head, sub, "반품금액");
        var netCols = GroupCols(ws, head, sub, "실입고금액");
        if (inCols.Count == 0 || rtCols.Count == 0)
            throw new ReconcileException("세븐일레븐 점포별 파일에서 입고금액·반품금액의 과세/부가세/면세/영세 열을 찾지 못했습니다.");

        var rows = new List<SevRow>();
        int lastRow = LastRow(ws);
        for (int r = sub + 1; r <= lastRow; r++)
        {
            var codeRaw = CellText(ws, r, cCode).Trim();
            if (string.IsNullOrWhiteSpace(codeRaw)) continue;
            if (Norm(codeRaw) == "합계") continue;
            if (Norm(CellText(ws, r, 1)) == "합계") continue;

            decimal rt = rtCols.Sum(c => CellNum(ws, r, c));
            decimal inAmt = netCols.Count == rtCols.Count
                ? netCols.Sum(c => CellNum(ws, r, c)) + rt
                : inCols.Sum(c => CellNum(ws, r, c));
            var name = cName > 0 ? CellText(ws, r, cName).Trim() : "";

            if (inAmt != 0)
                rows.Add(new SevRow(codeRaw, name, targetDate, "입고", 0m, inAmt, null));
            if (rt != 0)
                rows.Add(new SevRow(codeRaw, name, targetDate, "반품", 0m, -Math.Abs(rt), null));
        }
        return rows;
    }

    /// <summary>윗줄 묶음 머리글(label) 아래 아랫줄의 과세/부가세/면세/영세 열 번호(묶음 시작 열부터 4칸).</summary>
    private static List<int> GroupCols(IXLWorksheet ws, int head, int sub, string label)
    {
        var cols = new List<int>();
        int start = FindCol(ws, head, label);
        if (start == 0) return cols;
        for (int i = 0; i < SevStoreSubLabels.Length; i++)
        {
            if (Norm(CellText(ws, sub, start + i)) != SevStoreSubLabels[i]) return [];
            cols.Add(start + i);
        }
        return cols;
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
