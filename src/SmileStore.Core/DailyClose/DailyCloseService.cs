using SmileStore.Core.Excel;
using SmileStore.Core.IO;
using SmileStore.Core.Logging;
using SmileStore.Core.Reconcile;
using SmileStore.Core.Storage;

namespace SmileStore.Core.DailyClose;

/// <summary>일정산 결과 묶음.</summary>
/// <summary>날짜별 결과 엑셀 1개 : 날짜, 경로, 그 날짜 결과.</summary>
public sealed record DayExcel(DateOnly Date, string Path, ReconcileResult Result);

public sealed record DailyCloseOutput
{
    public required ReconcileResult Result { get; init; }
    /// <summary>기준 출고일의 결과 엑셀 경로.</summary>
    public required string ExcelPath { get; init; }

    /// <summary>이번 정산으로 쓴 날짜별 결과 엑셀(그달 1일 ~ 세븐 조회 끝 날 중 건이 있는 날).</summary>
    public IReadOnlyList<DayExcel> DayExcels { get; init; } = [];

    public required long RunId { get; init; }

    /// <summary>정산에 사용한 판매박사 DB 수정 시각(결과 화면 표시용).</summary>
    public DateTime? PanmaeDbTime { get; init; }

    /// <summary>정산 실행 시각.</summary>
    public DateTime RanAt { get; init; } = DateTime.Now;
}

/// <summary>
/// 일정산 전체 흐름을 묶는다: 대사 → 기존 확인메모 적용 → 결과 저장(SQLite) → 결과 엑셀 저장.
/// 입력(판매박사/세븐 행)은 호출 측(화면)이 DB·엑셀·포탈 중에서 골라 넘긴다.
/// </summary>
public sealed class DailyCloseService
{
    private readonly SmileDatabase _db;
    private readonly string _dataRootDir;
    private readonly AppLog? _log;
    private readonly MatchReconcileEngine _engine = new();

    public DailyCloseService(SmileDatabase db, string dataRootDir, AppLog? log = null)
    {
        _db = db;
        _dataRootDir = dataRootDir;
        _log = log;
    }

    /// <summary>정산 대상일(기준 출고일) 기본값: 어제(요구사항 5.1). 정산일은 실행하는 날(오늘).</summary>
    public static DateOnly DefaultTargetDate()
        => DateOnly.FromDateTime(DateTime.Today).AddDays(-1);

    /// <summary>완료 폴더 안의 결과 엑셀 경로(날짜 = 기준 출고일).</summary>
    /// <summary>이번 정산에서 다시 쓸 수 있는 날짜별 결과 엑셀 경로(그달 1일 ~ 세븐 조회 끝 날. 기준 출고일 이후 입고 건도 그 날짜 엑셀에 둠).</summary>
    public IReadOnlyList<string> ResultExcelPaths(ClosePeriod period)
    {
        var list = new List<string>();
        for (var d = period.PanFrom; d <= period.SevTo; d = d.AddDays(1)) list.Add(ResultExcelPath(d));
        return list;
    }

    public string ResultExcelPath(DateOnly date)
    {
        var dayFolder = Path.Combine(_dataRootDir, "완료", date.ToString("yyyy-MM-dd"));
        return Path.Combine(dayFolder, $"일정산결과_{date:yyyy-MM-dd}.xlsx");
    }

    /// <summary>
    /// 누적 대사(요구사항 5장) : 기간 안의 판매박사 전표와 세븐 입고·반품을 금액 기준 행 매칭하고,
    /// 결과는 기준 출고일 단위로 저장한다.
    /// </summary>
    public DailyCloseOutput Run(
        ClosePeriod period,
        IReadOnlyList<PanRow> panRows,
        IReadOnlyList<SevRow> sevRows,
        DateTime? panmaeDbTime)
    {
        var date = period.BaseShipDate;
        _log?.Info($"일정산 시작 ({period.Describe()}) 판매박사 {panRows.Count}행 / 세븐 {sevRows.Count}행");

        // 다시 쓸 날짜별 결과 엑셀(그달 1일 ~ 세븐 조회 끝 날) 중 열려 있는 것이 있으면 저장 전에 멈춘다(결과 기록도 남기지 않음)
        var outPath = ResultExcelPath(date);
        foreach (var p in ResultExcelPaths(period))
        {
            if (!FileGuard.IsLocked(p)) continue;
            _log?.Warn($"결과 엑셀이 열려 있어 중단: {p}");
            throw new ReconcileException(FileGuard.OpenFileMessage(p));
        }

        var result = _engine.Run(panRows, sevRows, period);

        var repo = new CloseRepository(_db);
        repo.ApplyMemos(date, result.Rows);     // 기존 확인메모 유지
        var runId = repo.SaveResult(result, panmaeDbTime);

        // 결과 엑셀은 날짜별로 나눠 저장 : 완료\yyyy-MM-dd\일정산결과_yyyy-MM-dd.xlsx (그 날짜 건과 그 날짜 원본만)
        var days = result.SplitByDay().ToDictionary(r => r.CloseDate);
        var dayExcels = new List<DayExcel>();
        for (var d = period.PanFrom; d <= period.SevTo; d = d.AddDays(1))
        {
            var path = ResultExcelPath(d);
            // 이 날짜 건이 없으면 엑셀을 만들지 않는다. 다만 예전에 만든 파일이 있으면 지금 기준(0건)으로 덮어쓴다.
            if (!days.TryGetValue(d, out var dayResult))
            {
                if (!File.Exists(path)) continue;
                dayResult = new ReconcileResult { CloseDate = d, Period = period, Rows = [], Summary = new ReconcileSummary() };
            }
            var day = d;
            var dayPan = panRows.Where(r => r.Date == day).ToList();
            var daySev = sevRows.Where(r => r.Date == day).ToList();
            try
            {
                ResultExcelWriter.Write(path, dayResult, dayPan, daySev, panmaeDbTime);
            }
            catch (IOException ex) when (FileGuard.IsLocked(path))
            {
                // 확인 직후 사용자가 파일을 연 경우
                _log?.Warn($"결과 엑셀 저장 실패(파일 열림): {ex.Message}");
                throw new ReconcileException(FileGuard.OpenFileMessage(path));
            }
            dayExcels.Add(new DayExcel(d, path, dayResult));
            _log?.Info($"  날짜별 결과 엑셀 {d:M/d} : {dayResult.Summary.Total}건 (확인 필요 {dayResult.Summary.CheckCount}) → {path}");
        }
        if (!dayExcels.Any(x => x.Date == date))
        {
            // 기준 출고일 엑셀은 결과 화면의 '결과 엑셀 열기'용으로 항상 만든다
            var empty = new ReconcileResult { CloseDate = date, Period = period, Rows = [], Summary = new ReconcileSummary() };
            ResultExcelWriter.Write(outPath, empty, [], [], panmaeDbTime);
            dayExcels.Add(new DayExcel(date, outPath, empty));
        }

        var s = result.Summary;
        _log?.Info($"일정산 완료 기준 출고일 {date:yyyy-MM-dd} : 전체 {s.Total}, 일치 {s.OkCount}, 확인 필요 {s.CheckCount}, 0원 {s.ZeroCount} / " +
                   $"판매박사 {s.PanSum:N0}원, 세븐 {s.SevSum:N0}원, 차이 {s.Diff:N0}원 (저장 번호 {runId}) → {outPath}");

        // 확인 필요 건은 어떤 점포가 왜 걸렸는지 바로 보이도록 남긴다(너무 길어지지 않게 최대 30건)
        const int maxDetail = 30;
        var checks = result.Rows.Where(r => r.Status.NeedsCheck()).ToList();
        foreach (var r in checks.Take(maxDetail))
            _log?.Info($"  확인 필요: {r.Status.ToDisplay()} | {r.StoreName}({r.StoreCode}) {r.Kind} " +
                       $"출고 {r.PanDate?.ToString("M/d") ?? "-"} 입고 {r.SevDate?.ToString("M/d") ?? "-"} | " +
                       $"판매박사 {r.PanAmount?.ToString("N0") ?? "-"} / 세븐 {r.SevAmount?.ToString("N0") ?? "-"} / 차이 {r.Diff:N0}" +
                       (string.IsNullOrEmpty(r.Note) ? "" : $" | 참고: {r.Note}"));
        if (checks.Count > maxDetail)
            _log?.Info($"  확인 필요 나머지 {checks.Count - maxDetail}건은 결과 엑셀 참고");

        return new DailyCloseOutput { Result = result, ExcelPath = outPath, DayExcels = dayExcels, RunId = runId, PanmaeDbTime = panmaeDbTime };
    }
}
