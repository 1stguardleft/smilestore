namespace SmileStore.Core.Reconcile;

/// <summary>
/// 대사 상태. 괄호 안 숫자는 기존 매크로의 정렬 순위(rank)로, 작을수록 위(확인 필요)로 정렬된다.
/// </summary>
public enum ReconcileStatus
{
    금액다름 = 1,
    세븐에없음 = 2,
    판매박사에없음 = 3,
    /// <summary>사람이 다른 날 건과 직접 연결해 확인 완료로 닫은 건 (2026-12-16 사용자 요청).</summary>
    연결함 = 7,
    확인불필요0원 = 8,
    일치 = 9,
}

public static class ReconcileStatusText
{
    public static string ToDisplay(this ReconcileStatus s) => s switch
    {
        ReconcileStatus.금액다름 => "금액 불일치",
        ReconcileStatus.세븐에없음 => "세븐 입고 이력 미존재",
        ReconcileStatus.판매박사에없음 => "판매박사 판매 전표 미존재",
        ReconcileStatus.확인불필요0원 => "확인 불필요(0원)",
        ReconcileStatus.연결함 => "직접 연결(확인 완료)",
        ReconcileStatus.일치 => "일치",
        _ => s.ToString(),
    };

    /// <summary>확인 필요(빨간색 강조) 여부. rank 3 이하.</summary>
    public static bool NeedsCheck(this ReconcileStatus s) => (int)s <= 3;

    /// <summary>맞은 건 : 일치 또는 사람이 직접 연결한 건.</summary>
    public static bool IsOk(this ReconcileStatus s) => s is ReconcileStatus.일치 or ReconcileStatus.연결함;
}

/// <summary>
/// 대사 결과 한 행. 금액 기준 행 매칭(요구사항 5.6)에서는 짝지어진 한 쌍 또는 짝 없는 한 행이다.
/// (기존 하루치 방식에서는 점포코드 × 구분 합계 한 행)
/// </summary>
public sealed record ReconcileRow
{
    public required ReconcileStatus Status { get; init; }
    public required string StoreCode { get; init; }
    public required string StoreName { get; init; }
    public required TradeKind Kind { get; init; }

    /// <summary>판매박사 출고일(판매박사 쪽이 있을 때).</summary>
    public DateOnly? PanDate { get; init; }

    /// <summary>세븐 입고일(세븐 쪽이 있을 때).</summary>
    public DateOnly? SevDate { get; init; }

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

    /// <summary>확인 완료 체크(사용자 입력, 확인 필요 건에만 의미). 같은 건이면 다음 정산에도 이어짐.</summary>
    public bool Confirmed { get; set; }

    /// <summary>내 확인건(2026-12-17) : 기사가 아니라 사무원이 직접 확인할 건. 기사별 보고서에서 "내 확인건" 쪽으로 따로 묶음.</summary>
    public bool Mine { get; set; }

    /// <summary>
    /// 이 결과를 정산한 뒤에 포탈에 입고를 넣은 시각(requirement 5.8, 2026-12-13). 화면 표시용(DB 결과에는 저장 안 함).
    /// 있으면 "포탈에 입고 넣음 (다음 정산 때 확인)"으로 보이고 확인 필요 건수에서 빠진다. 다음 정산 결과에는 붙지 않는다.
    /// </summary>
    public DateTime? PortalInputAt { get; set; }

    /// <summary>포탈에 넣은 뒤 [조회] 탭 합계로 다시 받은 포탈 입고 금액(PortalInputAt과 함께, 못 받았으면 null). 화면 표시용.</summary>
    public long? PortalAmount { get; set; }

    public int Rank => (int)Status;

    // ---- 확인메모·확인 완료를 이어 붙이는 키 (요구사항 5.7) ----
    // 대사 엔진은 판매박사·세븐을 각각 점포 × 구분 × 날짜로 하나씩 묶으므로, 각 쪽은 그 세 가지로 유일하다.
    // 짝(매칭 결과)이나 금액은 다음 정산에서 바뀔 수 있어 키에 넣지 않는다.
    // 예) 세븐 입고 이력 미존재였던 판매박사 건이 다음 날 세븐 입고와 짝이 맞아도 판매박사 쪽 키는 그대로라 메모가 이어진다.

    /// <summary>판매박사 쪽 키 : 점포|구분|P|출고일. 판매박사 쪽이 없으면 null.</summary>
    public string? PanKey => PanDate is { } p ? $"{StoreCode}|{Kind}|P|{p:yyyy-MM-dd}" : null;

    /// <summary>세븐 쪽 키 : 점포|구분|S|입고일. 세븐 쪽이 없으면 null.</summary>
    public string? SevKey => SevDate is { } s ? $"{StoreCode}|{Kind}|S|{s:yyyy-MM-dd}" : null;

    /// <summary>이 행의 키 전부(판매박사 쪽, 세븐 쪽). 메모는 모든 키에 저장하고, 읽을 때는 판매박사 쪽부터 본다.</summary>
    public IReadOnlyList<string> MemoKeys => new[] { PanKey, SevKey }.OfType<string>().ToList();

    /// <summary>결과 저장용 대표 키(판매박사 쪽, 없으면 세븐 쪽).</summary>
    public string MemoKey => PanKey ?? SevKey ?? $"{StoreCode}|{Kind}";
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
    /// <summary>결과 관리 날짜(누적 방식에서는 기준 출고일).</summary>
    public required DateOnly CloseDate { get; init; }

    /// <summary>정산 기간(누적 방식). 기존 하루치 방식이면 null.</summary>
    public ClosePeriod? Period { get; init; }

    public required ReconcileSummary Summary { get; init; }
    public required IReadOnlyList<ReconcileRow> Rows { get; init; }

    /// <summary>
    /// 결과 행이 속하는 날짜 : 출고일(없으면 입고일). 기준 출고일 이후 입고도 그 입고일 날짜로 둔다.
    /// 홈 달력·일정산 조회가 같은 규칙을 쓴다.
    /// </summary>
    public DateOnly DayOf(ReconcileRow row) => row.PanDate ?? row.SevDate ?? CloseDate;

    /// <summary>
    /// 누적 결과를 날짜별 결과로 나눈다(요구사항 5.7 : 일정산 조회는 날짜별).
    /// 행 객체는 그대로 공유하므로 확인메모를 고치면 날짜별 결과에도 반영된다.
    /// </summary>
    public IReadOnlyList<ReconcileResult> SplitByDay() =>
        Rows.GroupBy(DayOf)
            .OrderBy(g => g.Key)
            .Select(g =>
            {
                var rows = g.ToList();
                return new ReconcileResult
                {
                    CloseDate = g.Key,
                    Period = Period,
                    Rows = rows,
                    Summary = new ReconcileSummary
                    {
                        Total = rows.Count,
                        OkCount = rows.Count(r => r.Status.IsOk()),
                        CheckCount = rows.Count(r => r.Status.NeedsCheck()),
                        ZeroCount = rows.Count(r => r.Status == ReconcileStatus.확인불필요0원),
                        PanSum = rows.Sum(r => r.PanAmount ?? 0m),
                        SevSum = rows.Sum(r => r.SevAmount ?? 0m),
                    },
                };
            })
            .ToList();
}

/// <summary>대사 진행을 중단해야 하는 사용자 안내용 예외(쉬운 한글 메시지 포함).</summary>
public sealed class ReconcileException : Exception
{
    public ReconcileException(string message) : base(message) { }
}
