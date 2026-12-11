using System.Globalization;

namespace SmileStore.Core.Portal;

/// <summary>
/// SSV 본문을 포탈에 POST하고 응답 본문을 돌려주는 통로.
/// 실제로는 App이 로그인한 브라우저 안에서 보낸다(세션 쿠키를 그대로 쓰기 위해). 테스트에서는 가짜로 바꾼다.
/// </summary>
/// <param name="path">예 : /pp/pp/od/PPOD0140/retrieveTab2List</param>
/// <param name="body">SSV 요청 본문</param>
public delegate Task<SsvHttpResult> SsvPost(string path, string body, CancellationToken ct);

/// <summary>포탈 응답 : HTTP 상태 코드와 본문.</summary>
public sealed record SsvHttpResult(int Status, string Body);

/// <summary>[입고 및 조정] 탭 조회 조건 : 한 점포 × 입고일. 조회기간은 화면의 [조회] 탭 기간(그달 1일 ~ 오늘).</summary>
public sealed record WarhQuery(string StoreCode, string StoreName, DateOnly WarhDate, DateOnly PeriodFrom, DateOnly PeriodTo)
{
    /// <summary>입고일이 속한 달 1일 ~ 오늘(그달 말일을 넘지 않음). 화면 기본값과 같은 규칙.</summary>
    public static WarhQuery ForDate(string storeCode, string storeName, DateOnly warhDate, DateOnly today)
    {
        var first = new DateOnly(warhDate.Year, warhDate.Month, 1);
        var last = first.AddMonths(1).AddDays(-1);
        var to = today < last ? today : last;
        if (to < warhDate) to = warhDate;
        return new WarhQuery(storeCode, storeName, warhDate, first, to);
    }
}

/// <summary>포탈 [입고 및 조정] 목록의 상품 한 줄(필요한 칸만). RowIndex = 원본 데이터셋의 행 번호.</summary>
public sealed record WarhItem(int RowIndex, string? Barcode, string? ItemCode, string? ItemName,
                              int WarhQty, int? CostPrice, int? SalePrice)
{
    /// <summary>반품수량(rtQty). 빈 값은 0.</summary>
    public int RtQty { get; init; }

    /// <summary>조정입고수량(djsQty). 빈 값은 0.</summary>
    public int DjsQty { get; init; }

    /// <summary>상태(sttDvCd) : "0" 입고 없음 / "1" 입고수량 저장 / "2" 조정 들어감. 빈 값은 "".</summary>
    public string Status { get; init; } = "";

    /// <summary>
    /// 입고 전표번호(slipNo, 예 I0001). 한 날에 전표가 여러 장이고 반품도 있으면 포탈이 같은 상품 행을
    /// 입고 전표 × 반품 건 수만큼 되풀이해 보낸다(2026-12-11 명동역점 12/2 확인) → 수량은 CountByBarcode로 센다.
    /// </summary>
    public string SlipNo { get; init; } = "";

    /// <summary>
    /// 화면 [최종수량] (2026-12-11 캡처 세븐일레븐_직납입고_상품별조회_API.md) :
    /// (상태 0 또는 (상태 1이고 조정 0)이면 입고수량, 아니면 조정입고수량) − 반품수량. 실제 입고량은 이 값.
    /// </summary>
    public int FinalQty => BaseQty - RtQty;

    /// <summary>반품 빼기 전 입고량(입고수량 또는 조정입고수량). 일정산의 세븐 "입고" 쪽 수량.</summary>
    public int BaseQty => Status == "0" || Status == "" || (Status == "1" && DjsQty == 0) ? WarhQty : DjsQty;

    /// <summary>입고·조정·반품 중 하나라도 들어갔거나 조정 상태인지(입력 전 "이미 들어감" 판단).</summary>
    public bool HasAnyEntry => WarhQty != 0 || DjsQty != 0 || RtQty != 0 || Status == "2";
}

/// <summary>한 점포 × 입고일의 포탈 상품 목록. Raw는 저장 때 행을 그대로 복사하려고 원본을 함께 둔다.</summary>
public sealed record WarhList(WarhQuery Query, IReadOnlyList<WarhItem> Items, SsvDataset Raw);

/// <summary>
/// 직납 입고 내역 조정(PPOD0140) › [입고 및 조정] 탭 API (requirement 5.8, analysis.txt 4.7).
/// 10-1단계 : 조회만. 저장(saveTab2)은 10-3단계에서 추가한다.
/// </summary>
public sealed class SevenWarhApi
{
    public const string RetrievePath = "/pp/pp/od/PPOD0140/retrieveTab2List";

    private static readonly string[] RequiredColumns = ["itemBarc", "itemCd", "itemNm", "warhQty", "strCd", "warhYmd"];

    private readonly SsvPost _post;
    private readonly Func<string> _wmonId;

    /// <param name="post">SSV 본문을 보내는 통로</param>
    /// <param name="wmonId">WMONID 쿠키 값(요청 본문 변수로 넣음)</param>
    public SevenWarhApi(SsvPost post, Func<string> wmonId)
    {
        _post = post;
        _wmonId = wmonId;
    }

    /// <summary>한 점포 × 입고일의 상품 목록을 조회하고 검증해서 돌려준다.</summary>
    public async Task<WarhList> RetrieveAsync(WarhQuery q, CancellationToken ct = default)
    {
        var body = BuildRetrieveRequest(_wmonId(), q).Serialize();
        var res = await _post(RetrievePath, body, ct);
        return ParseRetrieveResponse(res, q);
    }

    /// <summary>조회 요청 : 변수 3개 + 조회조건 dsRetvCnd (캡처한 화면 요청과 같은 모양).</summary>
    public static SsvMessage BuildRetrieveRequest(string wmonId, WarhQuery q)
    {
        var req = new SsvMessage();
        req.SetVariable("WMONID", wmonId);
        req.SetVariable("authSeq", "-999");      // 캡처값 그대로(뜻 미확인, analysis 4.7)
        req.SetVariable("pvdtTreatYn", "N");

        var cnd = new SsvDataset("dsRetvCnd");
        foreach (var c in new[] { "warhYmd", "custCd", "strCd", "strNm", "strtDt", "endDt" })
            cnd.AddColumn(c, "STRING(256)");
        cnd.Rows.Add(new SsvRow("N",
        [
            Ymd(q.WarhDate), null, q.StoreCode, q.StoreName, Ymd(q.PeriodFrom), Ymd(q.PeriodTo),
        ]));
        req.Datasets.Add(cnd);
        return req;
    }

    /// <summary>
    /// 조회 응답을 검증한다. 하나라도 어긋나면 SevenDataException(쉬운 말).
    /// - SSV가 아니면 세션 만료로 봄, ErrorCode는 반드시 있고 0이어야 함
    /// - dsMaster와 필요한 칸이 있어야 함, 모든 행이 요청한 점포·입고일이어야 함
    /// </summary>
    public static WarhList ParseRetrieveResponse(SsvHttpResult res, WarhQuery q)
    {
        var msg = ParseOk(res);
        var ds = msg.FindDataset("dsMaster")
                 ?? throw new SevenDataException("파트너포탈 응답에 상품 목록(dsMaster)이 없습니다.\n포탈 화면이 바뀌었을 수 있습니다.");
        return ParseMaster(ds, q);
    }

    /// <summary>
    /// 포탈 응답 공통 검증 : HTTP 200, SSV 형식(아니면 로그인 끊김으로 봄), ErrorCode가 반드시 있고 0.
    /// 어긋나면 SevenDataException(쉬운 말). 재고 조회(SevenStockApi)도 같이 쓴다.
    /// </summary>
    public static SsvMessage ParseOk(SsvHttpResult res)
    {
        if (res.Status != 200)
            throw new SevenDataException($"파트너포탈이 응답하지 않습니다. (HTTP {res.Status})\n잠시 뒤 다시 해 주세요.");

        SsvMessage msg;
        try { msg = SsvMessage.Parse(res.Body); }
        catch (FormatException)
        {
            throw new SevenDataException("파트너포탈 로그인이 끊겼거나 화면이 바뀌었습니다.\n다시 해 주세요. (응답이 SSV 형식이 아님)");
        }

        var code = msg.GetVariable("ErrorCode");
        if (code is null)
            throw new SevenDataException("파트너포탈 응답에 처리 결과(ErrorCode)가 없습니다.\n포탈 화면이 바뀌었을 수 있습니다.");
        if (code != "0")
        {
            var em = msg.GetVariable("ErrorMsg");
            throw new SevenDataException($"파트너포탈이 오류를 알려 왔습니다. (코드 {code})" +
                                         (string.IsNullOrWhiteSpace(em) ? "" : "\n" + em));
        }
        return msg;
    }

    private static WarhList ParseMaster(SsvDataset ds, WarhQuery q)
    {
        var missing = RequiredColumns.Where(c => ds.IndexOf(c) < 0).ToList();
        if (missing.Count > 0)
            throw new SevenDataException($"파트너포탈 상품 목록에 필요한 칸이 없습니다. ({string.Join(", ", missing)})\n포탈 화면이 바뀌었을 수 있습니다.");

        int cBarc = ds.Col("itemBarc"), cItem = ds.Col("itemCd"), cName = ds.Col("itemNm"), cQty = ds.Col("warhQty"),
            cStr = ds.Col("strCd"), cYmd = ds.Col("warhYmd"), cCpm = ds.IndexOf("warhCpm"), cSlem = ds.IndexOf("warhSlem");
        var wantStore = NormalizeStore(q.StoreCode);
        var wantYmd = Ymd(q.WarhDate);

        int cRt = ds.IndexOf("rtQty"), cDjs = ds.IndexOf("djsQty"), cStt = ds.IndexOf("sttDvCd"), cSlip = ds.IndexOf("slipNo");
        var items = new List<WarhItem>(ds.Rows.Count);
        for (int i = 0; i < ds.Rows.Count; i++)
        {
            var v = ds.Rows[i].Values;
            var str = NormalizeStore(v[cStr]);
            var ymd = v[cYmd]?.Trim() ?? "";
            // 다른 점포·날짜 자료로 입력하지 않도록 행마다 확인 (requirement 5.8 안전 규칙)
            if (str != wantStore || ymd != wantYmd)
                throw new SevenDataException(
                    $"파트너포탈이 다른 점포·날짜 자료를 보냈습니다. (요청 {wantStore} {wantYmd}, 받은 행 {str} {ymd})\n다시 해 주세요.");

            items.Add(new WarhItem(i,
                Clean(v[cBarc]), Clean(v[cItem]), Clean(v[cName]),
                ParseInt(v[cQty], "입고수량") ?? 0,
                cCpm >= 0 ? ParseInt(v[cCpm], "원가 단가") : null,
                cSlem >= 0 ? ParseInt(v[cSlem], "매가 단가") : null)
            {
                RtQty = cRt >= 0 ? ParseInt(v[cRt], "반품수량") ?? 0 : 0,
                DjsQty = cDjs >= 0 ? ParseInt(v[cDjs], "조정입고수량") ?? 0 : 0,
                Status = cStt >= 0 ? v[cStt]?.Trim() ?? "" : "",
                SlipNo = cSlip >= 0 ? v[cSlip]?.Trim() ?? "" : "",
            });
        }
        return new WarhList(q, items, ds);
    }

    /// <summary>점포코드 비교용 : 앞자리 0 제거(세븐 점포코드 규칙, requirement 5.6).</summary>
    public static string NormalizeStore(string? code)
    {
        var s = (code ?? "").Trim().TrimStart('0');
        return s.Length == 0 && !string.IsNullOrEmpty(code) ? "0" : s;
    }

    private static string Ymd(DateOnly d) => d.ToString("yyyyMMdd", CultureInfo.InvariantCulture);

    private static string? Clean(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();

    // 숫자 칸 : 빈 값은 null, 정수가 아니면 오류(반올림해서 넣지 않음)
    private static int? ParseInt(string? s, string what)
    {
        if (string.IsNullOrWhiteSpace(s)) return null;
        if (decimal.TryParse(s.Trim(), NumberStyles.Number, CultureInfo.InvariantCulture, out var d) && d == decimal.Truncate(d)
            && d >= int.MinValue && d <= int.MaxValue)
            return (int)d;
        throw new SevenDataException($"파트너포탈 {what} 값을 읽을 수 없습니다. ({s})");
    }
}
