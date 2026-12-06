namespace SmileStore.Core.Reconcile;

/// <summary>
/// 대사 상태. 괄호 안 숫자는 기존 매크로의 정렬 순위(rank)로, 작을수록 위(확인 필요)로 정렬된다.
/// </summary>
public enum ReconcileStatus
{
    금액다름 = 1,
    세븐에없음 = 2,
    판매박사에없음 = 3,
    확인불필요0원 = 8,
    일치 = 9,
}

public static class ReconcileStatusText
{
    public static string ToDisplay(this ReconcileStatus s) => s switch
    {
        ReconcileStatus.금액다름 => "금액 불일치",
        ReconcileStatus.세븐에없음 => "세븐 입고 이력 미존재",
        ReconcileStatus.판매박사에없음 => "판매박사 판매 이력 미존재",
        ReconcileStatus.확인불필요0원 => "확인 불필요(0원)",
        ReconcileStatus.일치 => "일치",
        _ => s.ToString(),
    };

    /// <summary>확인 필요(빨간색 강조) 여부. rank 3 이하.</summary>
    public static bool NeedsCheck(this ReconcileStatus s) => (int)s <= 3;
}

/// <summary>대사 결과 한 행(점포코드 × 구분 단위).</summary>
public sealed record ReconcileRow
{
    public required ReconcileStatus Status { get; init; }
    public required string StoreCode { get; init; }
    public required string StoreName { get; init; }
    public required TradeKind Kind { get; init; }

    /// <summary>판매박사 금액(해당 없으면 null).</summary>
    public decimal? PanAmount { get; init; }

    /// <summary>세븐 금액(해당 없으면 null).</summary>
    public decimal? SevAmount { get; init; }

    /// <summary>차이(세븐 - 판매박사).</summary>
    public decimal Diff { get; init; }

    /// <summary>세븐 수량(세븐에 있을 때).</summary>
    public decimal? Quantity { get; init; }

    /// <summary>점주 조정일자(있을 때).</summary>
    public DateOnly? AdjustDate { get; init; }

    /// <summary>참고(점주 조정, 세븐 분할 입력 등).</summary>
    public string Note { get; init; } = "";

    /// <summary>확인메모(사용자 입력). 재정산 시 기존 값 유지.</summary>
    public string Memo { get; set; } = "";

    public int Rank => (int)Status;
}

/// <summary>대사 요약 수치.</summary>
public sealed record ReconcileSummary
{
    public int Total { get; init; }
    public int OkCount { get; init; }
    public int CheckCount { get; init; }
    public int ZeroCount { get; init; }
    public decimal PanSum { get; init; }
    public decimal SevSum { get; init; }
    public decimal Diff => SevSum - PanSum;
}

/// <summary>대사 전체 결과.</summary>
public sealed record ReconcileResult
{
    public required DateOnly CloseDate { get; init; }
    public required ReconcileSummary Summary { get; init; }
    public required IReadOnlyList<ReconcileRow> Rows { get; init; }
}

/// <summary>대사 진행을 중단해야 하는 사용자 안내용 예외(쉬운 한글 메시지 포함).</summary>
public sealed class ReconcileException : Exception
{
    public ReconcileException(string message) : base(message) { }
}
