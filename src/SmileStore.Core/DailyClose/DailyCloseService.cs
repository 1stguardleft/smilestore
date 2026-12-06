using SmileStore.Core.Excel;
using SmileStore.Core.IO;
using SmileStore.Core.Logging;
using SmileStore.Core.Reconcile;
using SmileStore.Core.Storage;

namespace SmileStore.Core.DailyClose;

/// <summary>일정산 결과 묶음.</summary>
public sealed record DailyCloseOutput
{
    public required ReconcileResult Result { get; init; }
    public required string ExcelPath { get; init; }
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
    private readonly ReconcileEngine _engine = new();

    public DailyCloseService(SmileDatabase db, string dataRootDir, AppLog? log = null)
    {
        _db = db;
        _dataRootDir = dataRootDir;
        _log = log;
    }

    /// <summary>정산 대상일 기본값: 어제(plan 5.1, 일요일·공휴일 예외는 추후).</summary>
    public static DateOnly DefaultTargetDate()
        => DateOnly.FromDateTime(DateTime.Today.AddDays(-1));

    /// <summary>완료 폴더 안의 대상일 결과 엑셀 경로.</summary>
    public string ResultExcelPath(DateOnly date)
    {
        var dayFolder = Path.Combine(_dataRootDir, "완료", date.ToString("yyyy-MM-dd"));
        return Path.Combine(dayFolder, $"일정산결과_{date:yyyy-MM-dd}.xlsx");
    }

    public DailyCloseOutput Run(
        DateOnly date,
        IReadOnlyList<PanRow> panRows,
        IReadOnlyList<SevRow> sevRows,
        DateTime? panmaeDbTime)
    {
        _log?.Info($"일정산 시작 {date:yyyy-MM-dd} (판매박사 {panRows.Count}행 / 세븐 {sevRows.Count}행)");

        // 결과 엑셀이 열려 있으면 저장 전에 멈춘다(결과 기록도 남기지 않음)
        var outPath = ResultExcelPath(date);
        if (FileGuard.IsLocked(outPath))
        {
            _log?.Warn($"결과 엑셀이 열려 있어 중단: {outPath}");
            throw new ReconcileException(FileGuard.OpenFileMessage(outPath));
        }

        var result = _engine.Run(panRows, sevRows, date);

        var repo = new CloseRepository(_db);
        repo.ApplyMemos(date, result.Rows);     // 기존 확인메모 유지
        var runId = repo.SaveResult(result, panmaeDbTime);

        try
        {
            ResultExcelWriter.Write(outPath, result, panRows, sevRows, panmaeDbTime);
        }
        catch (IOException ex) when (FileGuard.IsLocked(outPath))
        {
            // 확인 직후 사용자가 파일을 연 경우
            _log?.Warn($"결과 엑셀 저장 실패(파일 열림): {ex.Message}");
            throw new ReconcileException(FileGuard.OpenFileMessage(outPath));
        }

        var s = result.Summary;
        _log?.Info($"일정산 완료 {date:yyyy-MM-dd} : 전체 {s.Total}, 일치 {s.OkCount}, 확인 필요 {s.CheckCount}, 0원 {s.ZeroCount} / " +
                   $"판매박사 {s.PanSum:N0}원, 세븐 {s.SevSum:N0}원, 차이 {s.Diff:N0}원 (저장 번호 {runId}) → {outPath}");

        // 확인 필요 건은 어떤 점포가 왜 걸렸는지 바로 보이도록 남긴다(너무 길어지지 않게 최대 30건)
        const int maxDetail = 30;
        var checks = result.Rows.Where(r => r.Status.NeedsCheck()).ToList();
        foreach (var r in checks.Take(maxDetail))
            _log?.Info($"  확인 필요: {r.Status.ToDisplay()} | {r.StoreName}({r.StoreCode}) {r.Kind} | " +
                       $"판매박사 {r.PanAmount?.ToString("N0") ?? "-"} / 세븐 {r.SevAmount?.ToString("N0") ?? "-"} / 차이 {r.Diff:N0}" +
                       (string.IsNullOrEmpty(r.Note) ? "" : $" | 참고: {r.Note}"));
        if (checks.Count > maxDetail)
            _log?.Info($"  확인 필요 나머지 {checks.Count - maxDetail}건은 결과 엑셀 참고");

        return new DailyCloseOutput { Result = result, ExcelPath = outPath, RunId = runId, PanmaeDbTime = panmaeDbTime };
    }
}
