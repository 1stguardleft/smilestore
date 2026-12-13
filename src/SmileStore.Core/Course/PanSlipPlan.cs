namespace SmileStore.Core.Course;

// 발주서 → 판매박사 판매 전표 (requirement 8.7, analysis 5.7). 계획(미리 보기)은 여기, 넣기는 Firebird.PanSlipWriter.

/// <summary>판매박사 상품(JAEPUM) 중 전표에 쓰는 값. Price = 출고 단가(MAECHULDANGA), Consumer = GUGAEK(소비자가로 보임), Category = 분류(JAEGUBUNK1).</summary>
public sealed record PanProductInfo(long Id, string Name, decimal Price, string Consumer, string Unit, string Category = "");

/// <summary>판매박사 거래처(GOGAEK) 중 전표에 쓰는 값. Misu = 지금 미수 합계(TOTALMISUPAY).</summary>
public sealed record PanStoreInfo(long Id, string Name, string Driver, string Gubun, decimal Misu);

/// <summary>그 날짜에 이미 있는 판매박사 전표. Memo = 전표 메모(GITANAME2), "자동입력"으로 시작하면 이 프로그램이 넣은 것.</summary>
public sealed record PanExistingSlip(long Id, long StoreId, decimal Pay, string Name, string Memo = "")
{
    public bool IsAuto => Memo.StartsWith(PanSlipPlanner.MemoPrefix, StringComparison.Ordinal);
}

/// <summary>전표 계획에 필요한 판매박사 자료 (조회만 해서 읽음). MaxTop·MaxLine = MAX_TABLE_DB의 마지막 번호.</summary>
public sealed record PanSlipContext(
    IReadOnlyDictionary<long, PanProductInfo> Products,
    IReadOnlyDictionary<long, PanStoreInfo> Stores,
    IReadOnlyList<PanExistingSlip> Existing,
    long MaxTop,
    long MaxLine);

public enum PanSlipKind { 입고, 반품 }

/// <summary>넣을 품목 줄 1개. Qty는 반품이면 음수. ExpectedId = 넣을 때 받을 것으로 보이는 번호(막힌 전표는 0).</summary>
public sealed record PanPlannedLine(int No, long ExpectedId, long ProductId, string ProductName, string OrderItem,
                                    int Qty, decimal Price, string Consumer, string Unit, string Category = "")
{
    public decimal Amount => Qty * Price;
}

/// <summary>
/// 넣을 전표 1장. Blocker가 있으면 넣지 않는 전표(이미 같은 날 같은 종류 전표가 있음 등).
/// BalanceBefore·BalanceAfter = 거래처 미수 잔액(넣기 전·뒤, 같은 매장 앞 전표를 넣은 것으로 보고 이어서 계산).
/// </summary>
public sealed record PanPlannedSlip(long StoreId, string StoreName, string Driver, string Gubun, PanSlipKind Kind, long ExpectedId,
                                   IReadOnlyList<PanPlannedLine> Lines, decimal BalanceBefore, string? Blocker)
{
    public decimal Total => Lines.Sum(l => l.Amount);
    public int TotalQty => Lines.Sum(l => l.Qty);
    public decimal BalanceAfter => BalanceBefore + Total;
    public bool Blocked => Blocker is not null;

    /// <summary>전표 이름 : 첫 품목 이름 (+ " 외 N건").</summary>
    public string Name => Lines.Count == 0 ? "" : Lines[0].ProductName + (Lines.Count > 1 ? $" 외 {Lines.Count - 1}건" : "");

    /// <summary>금액 한글 (예 : "일만이천삼백사십 원정", 반품도 부호 없이).</summary>
    public string HangulAmount => PanSlipPlanner.Hangul(Math.Abs(Total)) + " 원정";
}

/// <summary>계획에서 빠진 것·확인할 것 한 줄.</summary>
public sealed record PanSlipNote(string Store, string Item, string Message);

public sealed record PanSlipPlan(DateOnly Date, IReadOnlyList<PanPlannedSlip> Slips, IReadOnlyList<PanSlipNote> Notes)
{
    public IEnumerable<PanPlannedSlip> ToInsert => Slips.Where(s => !s.Blocked);

    /// <summary>계획을 만들 때 판매박사에 있던 그 날짜·코스 매장의 전표 (두 번 넣기 방지·넣기 기록 맞추기에 씀).</summary>
    public IReadOnlyList<PanExistingSlip> Existing { get; init; } = [];

    /// <summary>
    /// 이 프로그램으로 넣었다고 기록된 전표 번호 중 지금 판매박사에 없는 것 (2026-12-13 사용자 요청).
    /// 판매박사에서 직접 지운 전표 → 기록을 "지워짐"으로 바꾸고, 그 매장은 다시 넣을 수 있다.
    /// </summary>
    public IReadOnlyList<long> Gone(IEnumerable<long> recordedSlipIds) =>
        recordedSlipIds.Where(id => !Existing.Any(e => e.Id == id)).Distinct().ToList();

    /// <summary>
    /// 넣을 내용 요약 글 : 넣기 직전 판매박사를 다시 읽어 만든 계획이 미리 보기와 같은지 비교한다(번호·미수 잔액·품목·수량·단가·막힘).
    /// 다르면 그사이 판매박사 자료가 바뀐 것이라 넣지 않고 다시 미리 보게 한다.
    /// </summary>
    public string Signature() => string.Join("\n", Slips.Select(s =>
        $"{s.StoreId}|{s.Kind}|{s.ExpectedId}|{s.BalanceBefore}|{s.Blocked}|" +
        string.Join(";", s.Lines.Select(l => $"{l.ExpectedId},{l.ProductId},{l.Qty},{l.Price}"))));
}

/// <summary>
/// 발주서 작성 내용 → 판매박사 판매 전표 계획 (requirement 8.7).
/// <list type="bullet">
/// <item>매장마다(코스 순서) 출고가 있으면 입고 전표 1장, 반품이 있으면 반품 전표 1장(수량 음수). 기존 판매박사 방식과 같음(analysis 5.7)</item>
/// <item>품목 = 발주서 품목에 연결한 판매박사 상품, 단가 = 상품 출고 단가</item>
/// <item>같은 날 같은 매장에 이미 입고(금액 &gt; 0)·반품(금액 &lt; 0) 전표가 있으면 그 종류는 넣지 않음(두 번 넣기 방지).
/// 이 프로그램이 넣었든 판매박사에서 직접 넣었든 판매박사 DB에 있는 전표로 판단하므로, 판매박사에서 지우면 다시 넣을 수 있음</item>
/// </list>
/// </summary>
public static class PanSlipPlanner
{
    public static PanSlipPlan Plan(DateOnly date, CourseEntry course, IReadOnlyList<OrderItem> items, OrderEntrySheet entry, PanSlipContext ctx)
    {
        var slips = new List<PanPlannedSlip>();
        var notes = new List<PanSlipNote>();
        long nextTop = ctx.MaxTop, nextLine = ctx.MaxLine;

        foreach (var storeId in course.StoreIds)
        {
            var lines = new Dictionary<PanSlipKind, List<(OrderItem Item, PanProductInfo P, int Qty)>>
            {
                [PanSlipKind.입고] = [], [PanSlipKind.반품] = [],
            };
            ctx.Stores.TryGetValue(storeId, out var store);
            var storeName = store?.Name ?? $"(판매박사에 없는 거래처 {storeId})";
            foreach (var it in items)
            {
                var cell = entry.Get(storeId, it.Name);
                int outQty = cell.Out ?? 0, ret = cell.Return ?? 0;
                if (outQty <= 0 && ret <= 0) continue;
                if (it.PanItemId is not { } pid)
                {
                    notes.Add(new(storeName, it.Name, "판매박사 상품과 연결되지 않아 빠져요 ([품목] 탭에서 연결)"));
                    continue;
                }
                if (!ctx.Products.TryGetValue(pid, out var p))
                {
                    notes.Add(new(storeName, it.Name, $"판매박사 상품 목록에 없는 상품({pid})이라 빠져요"));
                    continue;
                }
                if (p.Price <= 0) notes.Add(new(storeName, it.Name, "판매박사 상품의 출고 단가가 0원이에요"));
                if (outQty > 0) lines[PanSlipKind.입고].Add((it, p, outQty));
                if (ret > 0) lines[PanSlipKind.반품].Add((it, p, -ret));
            }
            if (lines.Values.All(l => l.Count == 0)) continue;
            if (store is null)
            {
                notes.Add(new(storeName, "(전체)", "판매박사 거래처에 없어 넣을 수 없어요"));
                continue;
            }

            decimal balance = store.Misu;
            foreach (var kind in new[] { PanSlipKind.입고, PanSlipKind.반품 })
            {
                var src = lines[kind];
                if (src.Count == 0) continue;
                var already = ctx.Existing.Where(e => e.StoreId == storeId && (kind == PanSlipKind.입고 ? e.Pay > 0 : e.Pay < 0)).ToList();
                string? blocker = already.Count == 0 ? null
                    : $"판매박사에 이 날 {kind} 전표가 이미 있어요 (번호 {string.Join(", ", already.Select(a => a.Id + (a.IsAuto ? " 자동입력" : " 직접 입력")))}, {already.Sum(a => a.Pay):N0}원)";
                long topId = blocker is null ? ++nextTop : 0;
                var planned = src.Select((x, i) => new PanPlannedLine(i + 1, blocker is null ? ++nextLine : 0, x.P.Id, x.P.Name, x.Item.Name,
                                                                      x.Qty, x.P.Price, x.P.Consumer, x.P.Unit, x.P.Category)).ToList();
                var slip = new PanPlannedSlip(storeId, store.Name, store.Driver, store.Gubun, kind, topId, planned, balance, blocker);
                slips.Add(slip);
                if (blocker is null) balance = slip.BalanceAfter;
            }
        }
        var courseStores = course.StoreIds.ToHashSet();
        return new PanSlipPlan(date, slips, notes) { Existing = ctx.Existing.Where(e => courseStores.Contains(e.StoreId)).ToList() };
    }

    private static readonly string[] Digits = ["", "일", "이", "삼", "사", "오", "육", "칠", "팔", "구"];
    private static readonly string[] Small = ["", "십", "백", "천"];
    private static readonly string[] Big = ["", "만", "억", "조"];

    /// <summary>
    /// 금액 한글 (판매박사 TITLE_HANGUL_PAY 모양) : 자리마다 숫자를 읽고 1도 "일"로 씀.
    /// 예 : 2190 → "이천일백구십", 10070 → "일만칠십", 305000 → "삼십만오천". 0 → "영".
    /// </summary>
    public static string Hangul(decimal amount)
    {
        var n = (long)Math.Round(Math.Abs(amount), MidpointRounding.AwayFromZero);
        if (n == 0) return "영";
        var sb = new System.Text.StringBuilder();
        var groups = new List<int>();
        while (n > 0) { groups.Add((int)(n % 10000)); n /= 10000; }
        for (int g = groups.Count - 1; g >= 0; g--)
        {
            int v = groups[g];
            if (v == 0) continue;
            for (int d = 3; d >= 0; d--)
            {
                int digit = v / (int)Math.Pow(10, d) % 10;
                if (digit == 0) continue;
                sb.Append(Digits[digit]).Append(Small[d]);
            }
            sb.Append(Big[g]);
        }
        return sb.ToString();
    }

    // ---- 판매박사에 쓸 칸 값 (analysis 5.7, 최근 전표와 같은 규칙). 미리 보기에서 보여 주고, 넣기 단계에서 그대로 씀 ----

    public const string JunpuGubun = "판 매";
    public const string LoginName = "관리자";
    /// <summary>
    /// T32LOGI = 거래명세서(거래인쇄) 인쇄 표시 : 인쇄한 전표는 "Ok", 아직 안 한 전표는 NULL (2026-12-13 사용자 확인).
    /// 전표만 넣고 인쇄는 판매박사에서 하므로 NULL로 넣는다.
    /// </summary>
    public const string? T32Logi = null;
    public const string MessageCheck = "False";      // TOP_MAESAEGE_CHECK : 최근 전표 모두 "False"
    public const string LineKind = "매출";           // PANMAE.GITANAME2 : 최근 품목 줄 모두 "매출"
    public const string VatKind = "면세";            // PANMAE.VAT_GUBUN
    public const string TopVat = "부가세없음";       // PANMAETOP.TOPGITAS3

    /// <summary>전표 메모(PANMAETOP.GITANAME2, 40바이트) 앞머리 : 이 프로그램이 넣은 전표 표시 (2026-12-13 사용자 요청).</summary>
    public const string MemoPrefix = "자동입력";

    /// <summary>
    /// 전표 메모 : "자동입력 12/14 09:30 홍길동 월" (넣은 시각·코스). 판매박사 전표 메모 칸은 거래명세서에도 찍히는 칸으로 보이며
    /// 사용자가 찍혀도 된다고 함(2026-12-13). 칸이 40바이트라 넘치면 넣을 때 글자 단위로 자른다.
    /// </summary>
    public static string Memo(DateTime at, string courseName) => $"{MemoPrefix} {at:M/d HH:mm} {courseName}".Trim();

    /// <summary>전표 머리(PANMAETOP)에 넣을 칸과 값.</summary>
    public static IReadOnlyList<(string Column, string Value)> HeaderColumns(PanPlannedSlip s, DateOnly date) =>
    [
        ("JAEPUMPANMAETOPCOUNT", s.ExpectedId == 0 ? "(넣지 않음)" : $"{s.ExpectedId} (예상)"),
        ("T32LOGI", T32Logi ?? "(비움 · 거래명세서 아직 인쇄 안 함)"),
        ("GITANAME2 (전표 메모)", $"{MemoPrefix} (넣는 시각) (코스)"),
        ("TOP_MAESAEGE_CHECK", MessageCheck),
        ("GOGAEKCOUNT", s.StoreId.ToString()),
        ("PANMAEDATE", date.ToString("yyyy-MM-dd")),
        ("PANMAENAME", s.Name),
        ("PANMAEPAY", N(s.Total)),
        ("MISUPAY", N(s.Total)),
        ("IBGUMPAY", "(비움)"),
        ("JUNPU_GUBUN", JunpuGubun),
        ("DC_COUNT", s.TotalQty.ToString()),
        ("HAPPAY_1", "0"),
        ("HAISA", "1"),
        ("GITAPAY1~3", "0"),
        ("GITAPAY4", N(s.Total)),
        ("TOPGITAS3", "부가세없음"),
        ("TOPGITAN1", "0"),
        ("TOPGITAN2", N(s.Total)),
        ("TOPGITAN3 (넣기 전 미수)", N(s.BalanceBefore)),
        ("T28N1 (넣은 뒤 미수)", N(s.BalanceAfter)),
        ("TITLE_HANGUL_PAY", s.HangulAmount),
        ("GOGAEK_NAME", s.StoreName),
        ("DAMDANG_NAME", s.Driver),
        ("GOGUBUN", s.Gubun),
        ("LOGIN_NAME", LoginName),
        ("H_COUNT", "1"),
    ];

    /// <summary>함께 고칠 값 (판매박사 프로그램이 전표를 넣을 때 고치는 것).</summary>
    public static IReadOnlyList<(string Column, string Value)> SideEffects(PanPlannedSlip s, DateOnly today)
    {
        var list = new List<(string, string)>
        {
            ("MAX_TABLE_DB PANMAETOP", "+1"),
            ("MAX_TABLE_DB PANMAE", $"+{s.Lines.Count}"),
            ("GOGAEK.TOTALMISUPAY", $"{N(s.BalanceBefore)} → {N(s.BalanceAfter)}"),
        };
        list.AddRange(s.Lines.Select(l => ($"JAEPUM.HEUNJAEGO ({l.ProductName})", $"{(l.Qty > 0 ? "−" : "+")}{Math.Abs(l.Qty)}")));
        // 마지막 출고일은 출고(입고 전표)만 고침 : 출고일인지 입력일인지 미확인(analysis 5.7), 넣는 날로 씀
        if (s.Kind == PanSlipKind.입고) list.Add(("JAEPUM.JAE_CHULGO_DATE", $"{today:yyyy-MM-dd} (넣는 날, 확인 필요)"));
        return list;
    }

    private static string N(decimal v) => v.ToString("#,0");
}
