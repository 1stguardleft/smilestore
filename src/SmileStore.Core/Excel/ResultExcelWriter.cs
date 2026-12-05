using ClosedXML.Excel;
using SmileStore.Core.Reconcile;

namespace SmileStore.Core.Excel;

/// <summary>
/// 일정산 결과 엑셀을 기존 매크로와 같은 양식으로 만든다(결과 시트 + 원본 시트).
/// 완료\yyyy-MM-dd\일정산결과_yyyy-MM-dd.xlsx
/// </summary>
public static class ResultExcelWriter
{
    private static readonly XLColor HeaderBg = XLColor.FromArgb(68, 84, 106);
    private static readonly XLColor RedBg = XLColor.FromArgb(255, 226, 226);
    private static readonly XLColor GreenBg = XLColor.FromArgb(226, 239, 218);
    private static readonly XLColor MemoBg = XLColor.FromArgb(255, 248, 204);
    private static readonly XLColor GrayText = XLColor.FromArgb(150, 150, 150);

    /// <summary>결과 엑셀을 저장하고 저장 경로를 반환한다.</summary>
    public static string Write(
        string outputPath,
        ReconcileResult result,
        IReadOnlyList<PanRow> panRows,
        IReadOnlyList<SevRow> sevRows,
        DateTime? panmaeDbTime)
    {
        var dir = Path.GetDirectoryName(Path.GetFullPath(outputPath));
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

        using var wb = new XLWorkbook();
        WriteResultSheet(wb, result, panmaeDbTime);
        WritePanSheet(wb, panRows);
        WriteSevSheet(wb, sevRows);
        wb.SaveAs(outputPath);
        return outputPath;
    }

    /// <summary>
    /// 이미 저장된 결과 엑셀의 '결과' 시트 확인메모 열(11열)만 현재 값으로 갱신한다.
    /// 결과 화면에서 메모를 입력·수정한 뒤 원본 시트는 그대로 두고 메모만 반영할 때 쓴다.
    /// </summary>
    public static void UpdateMemos(string outputPath, ReconcileResult result)
    {
        if (!File.Exists(outputPath)) return;
        const int hr = 6;
        using var wb = new XLWorkbook(outputPath);
        if (!wb.Worksheets.TryGetWorksheet("결과", out var ws)) return;
        int row = hr + 1;
        foreach (var d in result.Rows)
        {
            ws.Cell(row, 11).Value = d.Memo;
            row++;
        }
        wb.Save();
    }

    private static void WriteResultSheet(XLWorkbook wb, ReconcileResult result, DateTime? panmaeDbTime)
    {
        var ws = wb.Worksheets.Add("결과");
        var s = result.Summary;

        ws.Cell(1, 1).Value = $"일정산 결과   {DateText(result.CloseDate)}";
        ws.Cell(1, 1).Style.Font.FontSize = 16;
        ws.Cell(1, 1).Style.Font.Bold = true;

        if (panmaeDbTime is { } dbt)
        {
            ws.Cell(2, 1).Value = $"판매박사 DB 기준 시각 : {dbt:yyyy-MM-dd HH:mm}";
            ws.Cell(2, 1).Style.Font.FontColor = XLColor.FromArgb(110, 110, 110);
        }

        // 요약 표 (3~4행)
        string[] sumHead = ["전체", "일치", "확인 필요", "확인 불필요\n(0원)",
                            "판매박사 합계", "세븐 합계", "차이\n(세븐-판매박사)"];
        object[] sumVal = [s.Total, s.OkCount, s.CheckCount, s.ZeroCount, s.PanSum, s.SevSum, s.Diff];
        for (int c = 0; c < sumHead.Length; c++)
        {
            ws.Cell(3, c + 1).Value = sumHead[c];
            SetNumber(ws.Cell(4, c + 1), sumVal[c]);
        }
        StyleHeader(ws.Range(3, 1, 3, 7));
        ws.Row(3).Height = 32;
        var sumRow = ws.Range(4, 1, 4, 7);
        sumRow.Style.Font.Bold = true;
        sumRow.Style.Font.FontSize = 13;
        sumRow.Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;
        sumRow.Style.NumberFormat.Format = "#,##0;[Red]-#,##0";
        sumRow.Style.Fill.BackgroundColor = XLColor.FromArgb(242, 242, 242);
        ws.Cell(4, 2).Style.Fill.BackgroundColor = GreenBg;
        ws.Cell(4, 2).Style.Font.FontColor = XLColor.FromArgb(0, 128, 0);
        if (s.CheckCount > 0)
        {
            ws.Cell(4, 3).Style.Fill.BackgroundColor = RedBg;
            ws.Cell(4, 3).Style.Font.FontColor = XLColor.FromArgb(192, 0, 0);
        }
        ws.Cell(4, 7).Style.Fill.BackgroundColor = Math.Round(s.Diff) != 0 ? RedBg : GreenBg;
        ws.Range(3, 1, 4, 7).Style.Border.OutsideBorder = XLBorderStyleValues.Thin;
        ws.Range(3, 1, 4, 7).Style.Border.InsideBorder = XLBorderStyleValues.Thin;

        // 상세 표 (머리글 6행)
        const int hr = 6;
        string[] head =
        [
            "상태", "점포코드", "점포명", "구분", "판매박사 금액", "세븐 금액",
            "차이(세븐-판매박사)", "세븐 수량", "세븐 조정일자", "참고", "확인메모 (원인/조치)",
        ];
        for (int c = 0; c < head.Length; c++)
            ws.Cell(hr, c + 1).Value = head[c];
        StyleHeader(ws.Range(hr, 1, hr, head.Length));
        ws.Row(hr).Height = 30;

        int row = hr + 1;
        foreach (var d in result.Rows) // 이미 정렬됨(확인 필요 상단)
        {
            ws.Cell(row, 1).Value = d.Status.ToDisplay();
            ws.Cell(row, 2).Value = d.StoreCode;
            ws.Cell(row, 3).Value = d.StoreName;
            ws.Cell(row, 4).Value = d.Kind.ToString();
            if (d.PanAmount is { } p) ws.Cell(row, 5).Value = p;
            if (d.SevAmount is { } sv) ws.Cell(row, 6).Value = sv;
            ws.Cell(row, 7).Value = d.Diff;
            if (d.Quantity is { } q) ws.Cell(row, 8).Value = q;
            if (d.AdjustDate is { } adj) ws.Cell(row, 9).Value = adj.ToDateTime(TimeOnly.MinValue);
            ws.Cell(row, 10).Value = d.Note;
            ws.Cell(row, 11).Value = d.Memo;

            var rowRange = ws.Range(row, 1, row, 11);
            if (d.Status.NeedsCheck())
            {
                rowRange.Style.Fill.BackgroundColor = RedBg;
                ws.Cell(row, 1).Style.Font.Bold = true;
                ws.Cell(row, 1).Style.Font.FontColor = XLColor.FromArgb(192, 0, 0);
                ws.Cell(row, 11).Style.Fill.BackgroundColor = MemoBg;
            }
            else if (d.Status == ReconcileStatus.확인불필요0원)
            {
                rowRange.Style.Font.FontColor = GrayText;
            }
            else
            {
                rowRange.Style.Font.FontColor = XLColor.FromArgb(110, 110, 110);
            }
            row++;
        }
        int lastRow = row - 1;

        if (lastRow >= hr + 1)
        {
            ws.Range(hr + 1, 5, lastRow, 7).Style.NumberFormat.Format = "#,##0;[Red]-#,##0";
            ws.Range(hr + 1, 8, lastRow, 8).Style.NumberFormat.Format = "#,##0";
            ws.Range(hr + 1, 9, lastRow, 9).Style.DateFormat.Format = "yyyy-mm-dd";
            ws.Range(hr + 1, 2, lastRow, 2).Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;
            ws.Range(hr + 1, 4, lastRow, 4).Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;
            ws.Range(hr, 1, lastRow, 11).Style.Border.InsideBorder = XLBorderStyleValues.Thin;
            ws.Range(hr, 1, lastRow, 11).Style.Border.OutsideBorder = XLBorderStyleValues.Thin;
            ws.Range(hr + 1, 10, lastRow, 11).Style.Alignment.WrapText = true;
        }

        double[] widths = [16, 9, 22, 8, 14, 14, 16, 9, 12, 44, 36];
        for (int c = 0; c < widths.Length; c++)
            ws.Column(c + 1).Width = widths[c];

        ws.SheetView.FreezeRows(hr);
        ws.Range(hr, 1, Math.Max(hr, lastRow), 11).SetAutoFilter();
    }

    private static void WritePanSheet(XLWorkbook wb, IReadOnlyList<PanRow> rows)
    {
        var ws = wb.Worksheets.Add("판매박사_원본");
        string[] head = ["상호명/고객", "업체구분", "거래날짜", "거래금액"];
        for (int c = 0; c < head.Length; c++) ws.Cell(1, c + 1).Value = head[c];
        ws.Row(1).Style.Font.Bold = true;
        int r = 2;
        foreach (var x in rows)
        {
            ws.Cell(r, 1).Value = x.StoreName;
            ws.Cell(r, 2).Value = x.Vendor ?? "";
            ws.Cell(r, 3).Value = x.Date.ToDateTime(TimeOnly.MinValue);
            ws.Cell(r, 3).Style.DateFormat.Format = "yyyy-mm-dd";
            ws.Cell(r, 4).Value = x.Amount;
            ws.Cell(r, 4).Style.NumberFormat.Format = "#,##0;[Red]-#,##0";
            r++;
        }
        ws.Columns().AdjustToContents();
    }

    private static void WriteSevSheet(XLWorkbook wb, IReadOnlyList<SevRow> rows)
    {
        var ws = wb.Worksheets.Add("세븐_원본");
        string[] head = ["점포코드", "점포명", "입고일자", "매입구분", "수량", "금액", "조정일자"];
        for (int c = 0; c < head.Length; c++) ws.Cell(1, c + 1).Value = head[c];
        ws.Row(1).Style.Font.Bold = true;
        int r = 2;
        foreach (var x in rows)
        {
            ws.Cell(r, 1).Value = x.StoreCode;
            ws.Cell(r, 2).Value = x.StoreName;
            ws.Cell(r, 3).Value = x.Date.ToDateTime(TimeOnly.MinValue);
            ws.Cell(r, 3).Style.DateFormat.Format = "yyyy-mm-dd";
            ws.Cell(r, 4).Value = x.PurchaseKind;
            ws.Cell(r, 5).Value = x.Quantity;
            ws.Cell(r, 6).Value = x.Amount;
            ws.Cell(r, 6).Style.NumberFormat.Format = "#,##0;[Red]-#,##0";
            if (x.AdjustDate is { } adj)
            {
                ws.Cell(r, 7).Value = adj.ToDateTime(TimeOnly.MinValue);
                ws.Cell(r, 7).Style.DateFormat.Format = "yyyy-mm-dd";
            }
            r++;
        }
        ws.Columns().AdjustToContents();
    }

    private static void StyleHeader(IXLRange range)
    {
        range.Style.Font.Bold = true;
        range.Style.Font.FontColor = XLColor.White;
        range.Style.Fill.BackgroundColor = HeaderBg;
        range.Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;
        range.Style.Alignment.Vertical = XLAlignmentVerticalValues.Center;
        range.Style.Alignment.WrapText = true;
    }

    private static void SetNumber(IXLCell cell, object value)
    {
        if (value is decimal d) cell.Value = d;
        else if (value is int i) cell.Value = i;
        else cell.Value = value.ToString();
    }

    private static string DateText(DateOnly d)
    {
        var dow = d.DayOfWeek switch
        {
            DayOfWeek.Monday => "월", DayOfWeek.Tuesday => "화", DayOfWeek.Wednesday => "수",
            DayOfWeek.Thursday => "목", DayOfWeek.Friday => "금", DayOfWeek.Saturday => "토",
            _ => "일",
        };
        return $"{d:yyyy-MM-dd} ({dow})";
    }
}
