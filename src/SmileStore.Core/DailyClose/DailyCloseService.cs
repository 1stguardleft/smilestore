using SmileStore.Core.Logging;
using SmileStore.Core.Reconcile;
using SmileStore.Core.Storage;

namespace SmileStore.Core.DailyClose;

/// <summary>날짜 하나의 결과(누적 결과를 출고일, 없으면 입고일로 나눈 것).</summary>
public sealed record DayResult(DateOnly Date, ReconcileResult Result)
{
    /// <summary>그날 결과를 정산한 시각(조회 화면). 포탈 입고 입력이 정산 뒤인지 가리는 데 쓴다. 없으면 DailyCloseOutput.RanAt.</summary>
    public DateTime? RanAt { get; init; }
}

/// <summary>일정산 결과 묶음.</summary>
public sealed record DailyCloseOutput
{
    public required ReconcileResult Result { get; init; }

    /// <summary>날짜별 결과(조회 화면에서 여러 날짜를 합쳐 볼 때 각 행의 원래 날짜).</summary>
    public IReadOnlyList<DayResult> Days { get; init; } = [];

    public required long RunId { get; init; }

    /// <summary>정산에 사용한 판매박사 DB 수정 시각(결과 화면 표시용).</summary>
    public DateTime? PanmaeDbTime { get; init; }

    /// <summary>판매박사 서버에 접속하지 못해 비상으로 이 PC DB로 정산했는지 (2026-12-15, requirement 5.3).</summary>
    public bool PanmaeEmergency { get; init; }

    /// <summary>정산 실행 시각.</summary>
    public DateTime RanAt { get; init; } = DateTime.Now;
}

/// <summary>
/// 일정산 전체 흐름을 묶는다: 대사 → 기존 확인메모 적용 → 결과 저장(SQLite).
/// 결과 엑셀은 정산 때 만들지 않고, 결과 화면에서 [엑셀로 저장]을 누를 때 DB 결과로 만든다(2026-12-11).
/// 입력(판매박사/세븐 행)은 호출 측(화면)이 DB·엑셀·포탈 중에서 골라 넘긴다.
/// </summary>
public sealed class DailyCloseService
{
    private readonly SmileDatabase _db;
    private readonly AppLog? _log;
    private readonly MatchReconcileEngine _engine = new();

    public DailyCloseService(SmileDatabase db, AppLog? log = null)
    {
        _db = db;
        _log = log;
    }

    /// <summary>정산 대상일(기준 출고일) 기본값: 어제(요구사항 5.1). 정산일은 실행하는 날(오늘).</summary>
    public static DateOnly DefaultTargetDate()
        => DateOnly.FromDateTime(DateTime.Today).AddDays(-1);

    /// <summary>
    /// 누적 대사(요구사항 5장) : 기간 안의 판매박사 전표와 세븐 입고·반품을 금액 기준 행 매칭하고,
    /// 결과는 기준 출고일 단위로 저장한다.
    /// </summary>
    public DailyCloseOutput Run(
        ClosePeriod period,
        IReadOnlyList<PanRow> panRows,
        IReadOnlyList<SevRow> sevRows,
        DateTime? panmaeDbTime,
        bool panmaeEmergency = false)
    {
        var date = period.BaseShipDate;
        _log?.Info($"일정산 시작 ({period.Describe()}) 판매박사 {panRows.Count}행 / 세븐 {sevRows.Count}행");

        var repo = new CloseRepository(_db);
        var result = _engine.Run(panRows, sevRows, period, repo.GetLinks());   // 직접 연결한 건은 다시 묶음

        repo.ApplyMemos(date, result.Rows);     // 기존 확인메모 유지
        var runId = repo.SaveResult(result, panmaeDbTime, panmaeEmergency);

        var s = result.Summary;
        _log?.Info($"일정산 완료 기준 출고일 {date:yyyy-MM-dd} : 전체 {s.Total}, 일치 {s.OkCount}, 확인 필요 {s.CheckCount}, 0원 {s.ZeroCount} / " +
                   $"판매박사 {s.PanSum:N0}원, 세븐 {s.SevSum:N0}원, 차이 {s.Diff:N0}원 (저장 번호 {runId})");

        // 확인 필요 건은 어떤 점포가 왜 걸렸는지 바로 보이도록 남긴다(너무 길어지지 않게 최대 30건)
        const int maxDetail = 30;
        var checks = result.Rows.Where(r => r.Status.NeedsCheck()).ToList();
        foreach (var r in checks.Take(maxDetail))
            _log?.Info($"  확인 필요: {r.Status.ToDisplay()} | {r.StoreName}({r.StoreCode}) {r.Kind} " +
                       $"출고 {r.PanDate?.ToString("M/d") ?? "-"} 입고 {r.SevDate?.ToString("M/d") ?? "-"} | " +
                       $"판매박사 {r.PanAmount?.ToString("N0") ?? "-"} / 세븐 {r.SevAmount?.ToString("N0") ?? "-"} / 차이 {r.Diff:N0}" +
                       (string.IsNullOrEmpty(r.Note) ? "" : $" | 참고: {r.Note}"));
        if (checks.Count > maxDetail)
            _log?.Info($"  확인 필요 나머지 {checks.Count - maxDetail}건은 일정산 조회 화면 참고");

        var days = result.SplitByDay().Select(d => new DayResult(d.CloseDate, d)).ToList();
        return new DailyCloseOutput { Result = result, Days = days, RunId = runId, PanmaeDbTime = panmaeDbTime, PanmaeEmergency = panmaeEmergency };
    }
}
