namespace SmileStore.Core.Reconcile;

/// <summary>
/// 자료 읽기 규칙. 기존 일정산 매크로(document/일정산/modDailyClose.bas)를 그대로 이식한다.
/// 비교 방식은 <see cref="MatchReconcileEngine"/>(누적·금액 기준 행 매칭, 요구사항 5.6)이 맡는다.
/// </summary>
public static class ReconcileRules
{
    /// <summary>업체구분에 "세븐"이 들어간 건만 대상. 업체구분이 없으면 전부 포함.</summary>
    public static bool IncludeVendor(string? vendor)
    {
        if (string.IsNullOrEmpty(vendor)) return true;
        return vendor.Contains("세븐", StringComparison.Ordinal);
    }

    /// <summary>"계산시장점 18335" → (code=18335, name=계산시장점). 끝이 숫자가 아니면 코드없음 처리.</summary>
    internal static (string code, string name) SplitStore(string full)
    {
        var s = full.Trim();
        int p = s.LastIndexOf(' ');
        if (p > 0)
        {
            var tail = s[(p + 1)..];
            if (tail.Length > 0 && tail.All(char.IsDigit))
                return (CodeKey(tail), s[..p].Trim());
        }
        return ("코드없음:" + s, s);
    }

    /// <summary>앞자리 0을 제거한 점포코드 키(최소 1자리 유지).</summary>
    internal static string CodeKey(string? raw)
    {
        var s = (raw ?? "").Trim();
        while (s.Length > 1 && s[0] == '0')
            s = s[1..];
        return s;
    }

    /// <summary>
    /// 매입구분 → 구분. "반품" 포함이면 반품, 그 외는 입고.
    /// (실제 세븐 자료의 매입구분은 입고/반품뿐이므로 기존 매크로와 동일하게 동작한다.)
    /// </summary>
    internal static TradeKind KindOf(string? purchaseKind)
    {
        var s = (purchaseKind ?? "").Replace(" ", "");
        return s.Contains("반품", StringComparison.Ordinal) ? TradeKind.반품 : TradeKind.입고;
    }
}
