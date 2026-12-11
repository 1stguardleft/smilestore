using System.Globalization;

namespace SmileStore.Core.Portal;

/// <summary>직납 재고 현황 조회 조건 : 한 점포 × 조회년월. Today = 화면이 strtDt로 보내는 오늘 날짜.</summary>
public sealed record StockQuery(string StoreCode, string StoreName, int Year, int Month, DateOnly Today)
{
    public static StockQuery ForToday(string storeCode, string storeName, DateOnly today) =>
        new(storeCode, storeName, today.Year, today.Month, today);
}

/// <summary>
/// 점포 × 상품 재고 1행 (수량, colDvCd=0). 빈 칸("")은 0.
/// End(기말재고) = 기초 + 매입 − 판매 + 점입 − 점출 − 반품 + 재고조정. 음수도 올 수 있다.
/// </summary>
public sealed record StockItem(string? ItemCode, string? ItemName,
                               decimal Basic, decimal In, decimal Sales, decimal MoveIn, decimal MoveOut,
                               decimal Return, decimal Adjust, decimal End);

public sealed record StockList(StockQuery Query, IReadOnlyList<StockItem> Items);

/// <summary>
/// 직납 재고 현황 조회(PPOD0130) API (analysis.txt 4.8, 문서 document/파트너포탈/API/세븐일레븐_직납재고현황_API.md).
/// 조회 전용(포탈 자료를 바꾸지 않음). 수량(colDvCd=0)으로만 조회한다.
/// </summary>
public sealed class SevenStockApi
{
    public const string RetrievePath = "/pp/pp/od/PPOD0130/retrieveTab1List";

    private static readonly string[] RequiredColumns = ["strCd", "itemCd", "itemNm", "strStokVal"];

    private readonly SsvPost _post;
    private readonly Func<string> _wmonId;

    public SevenStockApi(SsvPost post, Func<string> wmonId)
    {
        _post = post;
        _wmonId = wmonId;
    }

    public async Task<StockList> RetrieveAsync(StockQuery q, CancellationToken ct = default)
    {
        var body = BuildRequest(_wmonId(), q).Serialize();
        var res = await _post(RetrievePath, body, ct);
        return ParseResponse(res, q);
    }

    /// <summary>캡처한 화면 요청과 같은 모양 (colDvCd = 0 수량).</summary>
    public static SsvMessage BuildRequest(string wmonId, StockQuery q)
    {
        var req = new SsvMessage();
        req.SetVariable("WMONID", wmonId);
        req.SetVariable("authSeq", "-999");
        req.SetVariable("pvdtTreatYn", "N");
        var cnd = new SsvDataset("dsRetvCnd");
        foreach (var c in new[] { "strtDt", "endDt", "strCd", "strNm", "itemCd", "itemNm", "colDvCd", "calMM" })
            cnd.AddColumn(c, "STRING(256)");
        cnd.Rows.Add(new SsvRow("N",
        [
            q.Today.ToString("yyyyMMdd", CultureInfo.InvariantCulture), null, q.StoreCode, q.StoreName, null, null, "0",
            $"{q.Year:0000}{q.Month:00}",
        ]));
        req.Datasets.Add(cnd);
        return req;
    }

    /// <summary>응답 검증 : SSV·ErrorCode=0·dsTab1·필요한 칸·모든 행이 요청한 점포. 어긋나면 SevenDataException.</summary>
    public static StockList ParseResponse(SsvHttpResult res, StockQuery q)
    {
        var msg = SevenWarhApi.ParseOk(res);
        var ds = msg.FindDataset("dsTab1")
                 ?? throw new SevenDataException("파트너포탈 응답에 재고 목록(dsTab1)이 없습니다.\n포탈 화면이 바뀌었을 수 있습니다.");
        var missing = RequiredColumns.Where(c => ds.IndexOf(c) < 0).ToList();
        if (missing.Count > 0)
            throw new SevenDataException($"파트너포탈 재고 목록에 필요한 칸이 없습니다. ({string.Join(", ", missing)})\n포탈 화면이 바뀌었을 수 있습니다.");

        int cStr = ds.Col("strCd"), cItem = ds.Col("itemCd"), cName = ds.Col("itemNm");
        var want = SevenWarhApi.NormalizeStore(q.StoreCode);
        decimal V(string?[] v, string col)
        {
            int i = ds.IndexOf(col);
            if (i < 0 || string.IsNullOrWhiteSpace(v[i])) return 0m;
            if (decimal.TryParse(v[i]!.Trim(), NumberStyles.Number, CultureInfo.InvariantCulture, out var d)) return d;
            throw new SevenDataException($"파트너포탈 재고 값을 읽을 수 없습니다. ({col} = {v[i]})");
        }

        var items = new List<StockItem>(ds.Rows.Count);
        foreach (var row in ds.Rows)
        {
            var v = row.Values;
            var str = SevenWarhApi.NormalizeStore(v[cStr]);
            if (str != want)
                throw new SevenDataException($"파트너포탈이 다른 점포 재고를 보냈습니다. (요청 {want}, 받은 행 {str})\n다시 해 주세요.");
            items.Add(new StockItem(
                string.IsNullOrWhiteSpace(v[cItem]) ? null : v[cItem]!.Trim(),
                string.IsNullOrWhiteSpace(v[cName]) ? null : v[cName]!.Trim(),
                V(v, "basVal"), V(v, "inVal"), V(v, "salVal"), V(v, "mobWarhVal"), V(v, "mobRleVal"),
                V(v, "rtVal"), V(v, "etcVal"), V(v, "strStokVal")));
        }
        return new StockList(q, items);
    }
}
