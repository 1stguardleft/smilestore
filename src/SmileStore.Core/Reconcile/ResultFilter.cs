namespace SmileStore.Core.Reconcile;

/// <summary>
/// 일정산 조회의 점포 거르기 (2026-12-15 사용자 요청) : 점포명 또는 점포코드에 적은 글이 들어 있는 줄만 남긴다.
/// 띄어쓰기·대소문자는 보지 않는다(예 : "경복 궁" → 경복궁점, "54330" → 경복궁점(54330)).
/// </summary>
public static class ResultFilter
{
    /// <summary>비교용 : 띄어쓰기를 빼고 대문자로.</summary>
    public static string Normalize(string? text) => string.Concat((text ?? "").Where(c => !char.IsWhiteSpace(c))).ToUpperInvariant();

    /// <summary>점포 거르기 글이 맞는 줄인지. 글이 비어 있으면 모두 맞음.</summary>
    public static bool MatchesStore(ReconcileRow row, string? query)
    {
        var q = Normalize(query);
        if (q.Length == 0) return true;
        return Normalize(row.StoreName).Contains(q, StringComparison.Ordinal)
            || Normalize(row.StoreCode).Contains(q, StringComparison.Ordinal);
    }

    /// <summary>줄들의 요약 수치(건수·합계)를 다시 센다.</summary>
    public static ReconcileSummary Summarize(IReadOnlyCollection<ReconcileRow> rows) => new()
    {
        Total = rows.Count,
        OkCount = rows.Count(r => r.Status == ReconcileStatus.일치),
        CheckCount = rows.Count(r => r.Status.NeedsCheck()),
        ZeroCount = rows.Count(r => r.Status == ReconcileStatus.확인불필요0원),
        PanSum = rows.Sum(r => r.PanAmount ?? 0m),
        SevSum = rows.Sum(r => r.SevAmount ?? 0m),
    };

    /// <summary>점포로 거른 결과(같은 줄 객체를 그대로 써서 메모·확인 완료 저장이 원래 결과에 이어진다). 글이 비면 그대로.</summary>
    public static ReconcileResult ByStore(ReconcileResult result, string? query)
    {
        if (Normalize(query).Length == 0) return result;
        var rows = result.Rows.Where(r => MatchesStore(r, query)).ToList();
        return result with { Rows = rows, Summary = Summarize(rows) };
    }
}
