using System.Globalization;

namespace SmileStore.Core.Portal;

/// <summary>직납 마감 내역 탭 : 일반상품(파트너 합계) / 주류·의약품(점포 계약 단위).</summary>
public enum CloseTab { General, Liquor }

/// <summary>
/// 직납 마감 내역 1행 (PPOD0160 dsMaster). 금액은 문자열로 오므로 decimal로 바꾼다(빈 칸 = 0).
/// 합계금액(F)은 일반상품은 crdiBuySum, 주류·의약품은 sumFfAmt.
/// </summary>
public sealed record CloseRow(
    string? CustCode, string? CustName, string? TaxType, string? EvidenceDate, string? AccountUnit, string? PayCondition,
    string? StoreCode, string? StoreName, string? ContractNo, string? ContractType,
    decimal TaxAmt, decimal FreeAmt, decimal ZeroAmt, decimal BuyAmt, decimal VatAmt, decimal SumAmt, decimal TotalAmt,
    decimal BonusAmt, decimal DisplayBonusAmt, decimal SpecialBonusAmt,
    decimal LogisticsAmt, decimal LogisticsVatAmt, decimal LogisticsExtraAmt, decimal SubsAmt,
    string? CloseDate)
{
    /// <summary>장려금 계열 합 (bonsAmt + dispBonsAmt + spcBonsAmt).</summary>
    public decimal Bonus => BonusAmt + DisplayBonusAmt + SpecialBonusAmt;

    /// <summary>물류비 계열 합 (lgismAmt + lgismVatAmt + lgismSppmAmt).</summary>
    public decimal Logistics => LogisticsAmt + LogisticsVatAmt + LogisticsExtraAmt;
}

public sealed record CloseList(int Year, int Month, CloseTab Tab, IReadOnlyList<CloseRow> Rows, int TotalCount);

/// <summary>
/// 직납 마감 내역 조회(PPOD0160) API (analysis.txt 4.9, 문서 document/파트너포탈/API/세븐일레븐_직납마감내역_API.md).
/// 조회 전용. 점포 조건 없이 로그인한 파트너의 정산월 전체가 온다. 여러 쪽이면 pageIndex를 올려 모두 받는다.
/// </summary>
public sealed class SevenCloseApi
{
    public const string GeneralPath = "/pp/pp/od/PPOD0160/retrieveMasterList01Page";
    public const string LiquorPath = "/pp/pp/od/PPOD0160/retrieveMasterList02Page";
    public const int PageSize = 50;
    private const int MaxPages = 40;   // 2,000행 넘게 오면 이상한 것으로 본다

    private static readonly string[] RequiredColumns = ["custCd", "crdiBuyAmt", "crdiBuyVatAmt"];

    private readonly SsvPost _post;
    private readonly Func<string> _wmonId;

    public SevenCloseApi(SsvPost post, Func<string> wmonId)
    {
        _post = post;
        _wmonId = wmonId;
    }

    /// <summary>정산월 한 탭의 모든 쪽을 받는다.</summary>
    public async Task<CloseList> RetrieveAllAsync(int year, int month, CloseTab tab, CancellationToken ct = default)
    {
        var path = tab == CloseTab.General ? GeneralPath : LiquorPath;
        var rows = new List<CloseRow>();
        int total = 0;
        for (int page = 0; page < MaxPages; page++)
        {
            var res = await _post(path, BuildRequest(_wmonId(), year, month, page).Serialize(), ct);
            var (part, t) = ParseResponse(res, year, month, tab);
            total = t;
            rows.AddRange(part);
            if (part.Count == 0 || rows.Count >= total) return new CloseList(year, month, tab, rows, total);
        }
        throw new SevenDataException($"파트너포탈 마감 내역이 너무 많습니다. ({total}건)\n포탈 화면에서 확인해 주세요.");
    }

    /// <summary>문서 1절 모양 : adjsYm · pageIndex · recordCountPerPage · recordTotalCount(빈 값).</summary>
    public static SsvMessage BuildRequest(string wmonId, int year, int month, int pageIndex)
    {
        var req = new SsvMessage();
        req.SetVariable("WMONID", wmonId);
        req.SetVariable("authSeq", "-999");
        req.SetVariable("pvdtTreatYn", "N");
        var cnd = new SsvDataset("dsRetvCnd");
        foreach (var c in new[] { "adjsYm", "pageIndex", "recordCountPerPage", "recordTotalCount" })
            cnd.AddColumn(c, "STRING(256)");
        cnd.Rows.Add(new SsvRow("N",
        [
            $"{year:0000}{month:00}", pageIndex.ToString(CultureInfo.InvariantCulture),
            PageSize.ToString(CultureInfo.InvariantCulture), null,
        ]));
        req.Datasets.Add(cnd);
        return req;
    }

    /// <summary>응답 검증 : SSV·ErrorCode=0·dsMaster·필요한 칸. 전체 건수는 dsRetvCndVo.recordTotalCount(없으면 받은 행 수).</summary>
    public static (List<CloseRow> Rows, int TotalCount) ParseResponse(SsvHttpResult res, int year, int month, CloseTab tab)
    {
        var msg = SevenWarhApi.ParseOk(res);
        var ds = msg.FindDataset("dsMaster")
                 ?? throw new SevenDataException("파트너포탈 응답에 마감 내역(dsMaster)이 없습니다.\n포탈 화면이 바뀌었을 수 있습니다.");
        var rows = new List<CloseRow>(ds.Rows.Count);
        if (ds.Rows.Count > 0)
        {
            var missing = RequiredColumns.Where(c => ds.IndexOf(c) < 0).ToList();
            if (missing.Count > 0)
                throw new SevenDataException($"파트너포탈 마감 내역에 필요한 칸이 없습니다. ({string.Join(", ", missing)})\n포탈 화면이 바뀌었을 수 있습니다.");
        }
        var want = $"{year:0000}{month:00}";
        foreach (var row in ds.Rows)
        {
            var v = row.Values;
            string? S(string col) { int i = ds.IndexOf(col); return i < 0 || string.IsNullOrWhiteSpace(v[i]) ? null : v[i]!.Trim(); }
            decimal D(string col)
            {
                var s = S(col);
                if (s is null) return 0m;
                if (decimal.TryParse(s, NumberStyles.Number, CultureInfo.InvariantCulture, out var d)) return d;
                throw new SevenDataException($"파트너포탈 마감 금액을 읽을 수 없습니다. ({col} = {s})");
            }
            var ym = S("adjsYm");
            if (ym is not null && ym != want)
                throw new SevenDataException($"파트너포탈이 다른 달 마감 내역을 보냈습니다. (요청 {want}, 받은 행 {ym})\n다시 해 주세요.");
            rows.Add(new CloseRow(
                S("custCd"), S("custNm"), S("sapTxTyCd"), S("taxafVrfYmd"), S("accnUnitNm"), S("custProvCndDvCd"),
                S("strCd"), S("strNm"), S("frCnrNo"), S("frTyNm"),
                D("crdiBuyTxAmt"), D("crdiBuyDftxAmt"), D("crdiBuyTx0Amt"), D("crdiBuyAmt"), D("crdiBuyVatAmt"),
                tab == CloseTab.General ? D("crdiBuySum") : D("sumFfAmt"), D("totalAmt"),
                D("bonsAmt"), D("dispBonsAmt"), D("spcBonsAmt"),
                D("lgismAmt"), D("lgismVatAmt"), D("lgismSppmAmt"), D("subsAmt"),
                S("closeYmd")));
        }

        int total = rows.Count;
        var vo = msg.FindDataset("dsRetvCndVo");
        if (vo is { Rows.Count: > 0 } && vo.IndexOf("recordTotalCount") is var ti && ti >= 0
            && int.TryParse(vo.Rows[0].Values[ti], NumberStyles.Integer, CultureInfo.InvariantCulture, out var t))
            total = t;
        return (rows, total);
    }
}
