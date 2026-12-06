using System.Globalization;

namespace SmileStore.Core.Reconcile;

/// <summary>
/// 기존(하루치) 일정산 대사 엔진. modDailyClose.bas의 규칙을 그대로 이식한다.
/// 2026-12-06부터 일정산은 <see cref="MatchReconcileEngine"/>(누적·금액 기준 행 매칭)을 쓰고,
/// 이 클래스는 자료 읽기 규칙(SplitStore·CodeKey·KindOf·IncludeVendor)과 기존 방식 검증 테스트용으로 남긴다.
/// 비교 단위는 점포코드 × 구분(입고/반품)별 합계 금액(반올림 정수).
/// 요구사항 5.1에 따라 "다른 날짜에 같은 금액 있음(입고일자 오입력 의심)" 참고 표시는 제외한다.
/// </summary>
public sealed class ReconcileEngine
{
    /// <summary>
    /// 대사를 수행한다.
    /// </summary>
    /// <param name="panRows">판매박사 전표 행 목록.</param>
    /// <param name="sevRows">세븐일레븐 입고/반품 행 목록(여러 날짜가 섞여 있어도 됨).</param>
    /// <param name="targetDate">
    /// 정산 대상일. null이면 판매박사 행에서 유일한 날짜를 찾아 사용(날짜가 2개 이상이면 중단).
    /// DB 조회처럼 이미 날짜로 걸러진 입력은 대상일을 지정한다.
    /// </param>
    public ReconcileResult Run(
        IReadOnlyList<PanRow> panRows,
        IReadOnlyList<SevRow> sevRows,
        DateOnly? targetDate = null)
    {
        var closeDate = targetDate ?? DeriveCloseDate(panRows);

        // ---- 판매박사 집계 ----
        var panAmt = new Dictionary<string, decimal>();
        var panName = new Dictionary<string, string>();
        foreach (var row in panRows)
        {
            if (string.IsNullOrWhiteSpace(row.StoreName)) continue;
            if (!IncludeVendor(row.Vendor)) continue;
            if (row.Date != closeDate) continue;

            var (code, name) = SplitStore(row.StoreName);
            var kind = row.Amount < 0 ? TradeKind.반품 : TradeKind.입고;
            var key = Key(code, kind);
            panAmt[key] = panAmt.GetValueOrDefault(key) + row.Amount;
            panName.TryAdd(code, name);
        }

        // ---- 세븐일레븐 집계 ----
        var sevAmt = new Dictionary<string, decimal>();
        var sevQty = new Dictionary<string, decimal>();
        var sevCnt = new Dictionary<string, int>();
        var sevAdj = new Dictionary<string, DateOnly?>();
        var sevName = new Dictionary<string, string>();
        var otherDates = new SortedSet<DateOnly>();

        foreach (var row in sevRows)
        {
            var code = CodeKey(row.StoreCode);
            if (string.IsNullOrEmpty(code) || code == "합계") continue;

            if (row.Date == closeDate)
            {
                var kind = KindOf(row.PurchaseKind);
                var key = Key(code, kind);
                sevAmt[key] = sevAmt.GetValueOrDefault(key) + row.Amount;
                sevQty[key] = sevQty.GetValueOrDefault(key) + row.Quantity;
                sevCnt[key] = sevCnt.GetValueOrDefault(key) + 1;
                if (row.AdjustDate is { } adj && (sevAdj.GetValueOrDefault(key) is not { } cur || adj > cur))
                    sevAdj[key] = adj;
                if (!string.IsNullOrWhiteSpace(row.StoreName))
                    sevName.TryAdd(code, row.StoreName.Trim());
            }
            else
            {
                otherDates.Add(row.Date);
            }
        }

        if (sevAmt.Count == 0)
            throw new ReconcileException(BuildNoSevenMessage(closeDate, otherDates));

        // ---- 비교 ----
        var allKeys = new HashSet<string>(panAmt.Keys);
        allKeys.UnionWith(sevAmt.Keys);

        var rows = new List<ReconcileRow>(allKeys.Count);
        int nOk = 0, nChk = 0, nZero = 0;
        decimal sumP = 0, sumS = 0;

        foreach (var key in allKeys)
        {
            var (code, kind) = ParseKey(key);
            bool hasP = panAmt.ContainsKey(key);
            bool hasS = sevAmt.ContainsKey(key);
            decimal p = hasP ? Math.Round(panAmt[key], 0, MidpointRounding.ToEven) : 0m;
            decimal s = hasS ? Math.Round(sevAmt[key], 0, MidpointRounding.ToEven) : 0m;
            sumP += p;
            sumS += s;

            bool sevZero = hasS && s == 0m && sevQty.GetValueOrDefault(key) == 0m;

            ReconcileStatus status;
            string note = "";
            if (hasP && hasS && !sevZero && p == s)
                status = ReconcileStatus.일치;
            else if (hasP && hasS && !sevZero)
                status = ReconcileStatus.금액다름;
            else if (hasP)
                status = ReconcileStatus.세븐에없음;
            else if (sevZero)
                status = ReconcileStatus.확인불필요0원;
            else
            {
                status = ReconcileStatus.판매박사에없음;
                note = AddNote(note, "판매박사 다른 날짜 전표 / 조회 조건 확인");
            }

            if (hasS)
            {
                if (sevAdj.GetValueOrDefault(key) is { } adj)
                    note = AddNote(note, $"점주가 {ShortDate(adj)}에 수정함");
                if (sevCnt.GetValueOrDefault(key) > 1)
                    note = AddNote(note, $"세븐에 {sevCnt[key]}번 나눠 입력됨");
            }

            switch ((int)status)
            {
                case 9: nOk++; break;
                case <= 3: nChk++; break;
                case 8: nZero++; break;
            }

            var name = panName.GetValueOrDefault(code) ?? sevName.GetValueOrDefault(code) ?? "";
            rows.Add(new ReconcileRow
            {
                Status = status,
                StoreCode = code,
                StoreName = name,
                Kind = kind,
                PanAmount = hasP ? p : null,
                SevAmount = hasS ? s : null,
                Diff = s - p,
                Quantity = hasS ? sevQty.GetValueOrDefault(key) : null,
                AdjustDate = hasS ? sevAdj.GetValueOrDefault(key) : null,
                Note = note,
            });
        }

        // 정렬: 확인 필요 건이 위로(rank 오름차순), 그다음 점포명 오름차순.
        var ordered = rows
            .OrderBy(r => r.Rank)
            .ThenBy(r => r.StoreName, StringComparer.CurrentCulture)
            .ToList();

        var summary = new ReconcileSummary
        {
            Total = ordered.Count,
            OkCount = nOk,
            CheckCount = nChk,
            ZeroCount = nZero,
            PanSum = sumP,
            SevSum = sumS,
        };

        return new ReconcileResult { CloseDate = closeDate, Summary = summary, Rows = ordered };
    }

    private static DateOnly DeriveCloseDate(IReadOnlyList<PanRow> panRows)
    {
        var dates = new Dictionary<DateOnly, int>();
        foreach (var row in panRows)
        {
            if (string.IsNullOrWhiteSpace(row.StoreName)) continue;
            if (!IncludeVendor(row.Vendor)) continue;
            dates[row.Date] = dates.GetValueOrDefault(row.Date) + 1;
        }

        if (dates.Count == 0)
            throw new ReconcileException("판매박사 자료에 세븐일레븐 전표가 없습니다.");
        if (dates.Count > 1)
        {
            var lines = string.Join("\n", dates.OrderBy(d => d.Key)
                .Select(d => $"  - {DateText(d.Key)} : {d.Value}건"));
            throw new ReconcileException(
                "판매박사 자료에 날짜가 여러 개 섞여 있습니다.\n" + lines +
                "\n\n하루치 전표만 대상으로 다시 받아 주세요.");
        }
        return dates.Keys.First();
    }

    private static string BuildNoSevenMessage(DateOnly closeDate, SortedSet<DateOnly> otherDates)
    {
        var other = otherDates.Count == 0
            ? "  (없음)"
            : string.Concat(otherDates.Select(d => "  " + DateText(d)));
        return $"세븐일레븐 자료에 {DateText(closeDate)} 자료가 없습니다.\n\n" +
               $"판매박사 날짜 : {DateText(closeDate)}\n" +
               $"세븐 자료 날짜 :{other}\n\n" +
               "같은 날짜의 세븐일레븐 자료를 넣어 주세요.";
    }

    // ---- 포팅 유틸 (modDailyClose.bas 대응) ----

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

    private static string Key(string code, TradeKind kind) => code + "|" + kind;

    private static (string code, TradeKind kind) ParseKey(string key)
    {
        int i = key.LastIndexOf('|');
        var code = key[..i];
        var kind = Enum.Parse<TradeKind>(key[(i + 1)..]);
        return (code, kind);
    }

    private static string AddNote(string cur, string add)
        => cur.Length == 0 ? add : cur + " / " + add;

    private static string ShortDate(DateOnly d) => $"{d.Month}/{d.Day}";

    private static string DateText(DateOnly d)
    {
        var dow = d.DayOfWeek switch
        {
            DayOfWeek.Monday => "월", DayOfWeek.Tuesday => "화", DayOfWeek.Wednesday => "수",
            DayOfWeek.Thursday => "목", DayOfWeek.Friday => "금", DayOfWeek.Saturday => "토",
            _ => "일",
        };
        return d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + $" ({dow})";
    }
}
