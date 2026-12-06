using System.Globalization;
using ClosedXML.Excel;
using SmileStore.Core.Reconcile;

namespace SmileStore.Core.Excel;

/// <summary>저장된 결과 엑셀에서 읽은 내용(일정산 조회 화면용).</summary>
public sealed record ResultExcelContent(ReconcileResult Result, DateTime? PanmaeDbTime, DateTime SavedAt);

/// <summary>
/// ResultExcelWriter가 만든 날짜별 결과 엑셀의 '결과' 시트를 다시 읽는다.
/// 정보 표(정산일·기준 출고일·출고일/입고일 범위·DB 시각)와 상세 표(13열)를 읽고, 요약은 행에서 다시 센다.
/// </summary>
public static class ResultExcelReader
{
    public static ResultExcelContent Read(string path, DateOnly date)
    {
        using var wb = new XLWorkbook(path);
        if (!wb.Worksheets.TryGetWorksheet("결과", out var ws))
            throw new ReconcileException("결과 엑셀에 '결과' 시트가 없습니다. 일정산을 다시 해 주세요.");
        int hr = DetailHeader(ws);

        // 정보 표 : 1열 항목 이름, 2열 내용 (상세 표 머리글 위쪽)
        var info = new Dictionary<string, string>();
        for (int r = 2; r < hr; r++)
        {
            var label = ws.Cell(r, 1).GetString().Trim();
            if (label.Length > 0 && !info.ContainsKey(label)) info[label] = ws.Cell(r, 2).GetString().Trim();
        }

        ClosePeriod? period = null;
        var settle = FirstDate(info.GetValueOrDefault("정산일"));
        var baseDay = FirstDate(info.GetValueOrDefault("기준 출고일"));
        if (settle is { } s && baseDay is { } b && b < s)
        {
            try { period = new ClosePeriod(s, b); } catch { /* 이상한 값이면 기간 없이 보여 준다 */ }
        }
        DateTime? dbTime = DateTime.TryParseExact(info.GetValueOrDefault("판매박사 DB 시각"), "yyyy-MM-dd HH:mm",
            CultureInfo.InvariantCulture, DateTimeStyles.None, out var t) ? t : null;

        var rows = new List<ReconcileRow>();
        var last = ws.LastRowUsed()?.RowNumber() ?? hr;
        for (int r = hr + 1; r <= last; r++)
        {
            var statusText = ws.Cell(r, 1).GetString().Trim();
            if (statusText.Length == 0) continue;
            if (ParseStatus(statusText) is not { } status) continue;
            if (!Enum.TryParse<TradeKind>(ws.Cell(r, 4).GetString().Trim(), out var kind)) continue;
            rows.Add(new ReconcileRow
            {
                Status = status,
                StoreCode = ws.Cell(r, 2).GetString().Trim(),
                StoreName = ws.Cell(r, 3).GetString().Trim(),
                Kind = kind,
                PanDate = CellDate(ws.Cell(r, 5)),
                SevDate = CellDate(ws.Cell(r, 6)),
                PanAmount = CellNumber(ws.Cell(r, 7)),
                SevAmount = CellNumber(ws.Cell(r, 8)),
                Diff = CellNumber(ws.Cell(r, 9)) ?? 0m,
                Quantity = CellNumber(ws.Cell(r, 10)),
                AdjustDate = CellDate(ws.Cell(r, 11)),
                Note = ws.Cell(r, 12).GetString(),
                Memo = ws.Cell(r, 13).GetString(),
            });
        }

        var result = new ReconcileResult
        {
            CloseDate = date,
            Period = period,
            Rows = rows,
            Summary = new ReconcileSummary
            {
                Total = rows.Count,
                OkCount = rows.Count(x => x.Status == ReconcileStatus.일치),
                CheckCount = rows.Count(x => x.Status.NeedsCheck()),
                ZeroCount = rows.Count(x => x.Status == ReconcileStatus.확인불필요0원),
                PanSum = rows.Sum(x => x.PanAmount ?? 0m),
                SevSum = rows.Sum(x => x.SevAmount ?? 0m),
            },
        };
        return new ResultExcelContent(result, dbTime, File.GetLastWriteTime(path));
    }

    private static int DetailHeader(IXLWorksheet ws) =>
        ResultExcelWriter.DetailHeaderRow(ws)
        ?? throw new ReconcileException("결과 엑셀의 표 모양이 달라 읽을 수 없습니다. 일정산을 다시 해 주세요.");

    /// <summary>화면 글자 → 상태. 예전 문구(판매 이력 미존재)도 받아 준다.</summary>
    private static ReconcileStatus? ParseStatus(string text)
    {
        foreach (var s in Enum.GetValues<ReconcileStatus>())
            if (s.ToDisplay() == text) return s;
        return text switch
        {
            "판매박사 판매 이력 미존재" => ReconcileStatus.판매박사에없음,
            _ => null,
        };
    }

    /// <summary>"2026-12-04 (금) ..." 같은 글에서 앞의 날짜만 읽는다.</summary>
    private static DateOnly? FirstDate(string? text)
    {
        if (string.IsNullOrWhiteSpace(text) || text.Length < 10) return null;
        return DateOnly.TryParseExact(text[..10], "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d : null;
    }

    private static DateOnly? CellDate(IXLCell c)
    {
        if (c.IsEmpty()) return null;
        if (c.DataType == XLDataType.DateTime) return DateOnly.FromDateTime(c.GetDateTime());
        if (c.DataType == XLDataType.Number) return DateOnly.FromDateTime(DateTime.FromOADate(c.GetDouble()));
        return DateTime.TryParse(c.GetString(), out var d) ? DateOnly.FromDateTime(d) : null;
    }

    private static decimal? CellNumber(IXLCell c)
    {
        if (c.IsEmpty()) return null;
        if (c.DataType == XLDataType.Number) return (decimal)c.GetDouble();
        var s = c.GetString().Replace(",", "").Trim();
        return decimal.TryParse(s, NumberStyles.Any, CultureInfo.InvariantCulture, out var v) ? v : null;
    }
}
