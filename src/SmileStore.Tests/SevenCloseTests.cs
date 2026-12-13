using SmileStore.Core.Portal;
using Xunit;

namespace SmileStore.Tests;

/// <summary>세븐 포탈 직납 마감 내역(PPOD0160) 조회 — 월정산 1단계 (analysis 4.9).</summary>
public class SevenCloseTests
{
    private const char RS = SsvMessage.RS, US = SsvMessage.US;

    private static SsvHttpResult Res(string body) => new(200, body);

    private static string Response(string total, params string[] rows) =>
        $"SSV:UTF-8{RS}ErrorCode:int=0{RS}Dataset:dsMaster{RS}" +
        $"_RowType_{US}adjsYm:string(32){US}custCd:string(32){US}custNm:string(32){US}crdiBuyDftxAmt:string(32){US}crdiBuyAmt:string(32){US}crdiBuyVatAmt:string(32){US}crdiBuySum:string(32){US}totalAmt:string(32){US}bonsAmt:string(32){US}taxafVrfYmd:string(32){RS}" +
        string.Concat(rows.Select(r => r + RS)) + RS +
        $"Dataset:dsRetvCndVo{RS}_RowType_{US}adjsYm:string(32){US}recordTotalCount:int(4){RS}N{US}202611{US}{total}{RS}{RS}";

    [Fact]
    public void 요청_정산월_쪽번호()
    {
        var body = SevenCloseApi.BuildRequest("W", 2026, 11, 2).Serialize();
        Assert.Contains($"N{US}202611{US}2{US}50{US}", body);
        Assert.Contains("adjsYm:STRING(256)", body);
    }

    [Fact]
    public void 응답_금액은_문자열에서_읽고_빈칸은_0()
    {
        var (rows, total) = SevenCloseApi.ParseResponse(
            Res(Response("1", $"N{US}202611{US}041360{US}스마일상회{US}139649520{US}139649520{US}{US}139649520{US}139649520{US}{US}20261130")),
            2026, 11, CloseTab.General);
        Assert.Equal(1, total);
        var r = Assert.Single(rows);
        Assert.Equal(139649520m, r.FreeAmt);
        Assert.Equal(139649520m, r.BuyAmt);
        Assert.Equal(0m, r.VatAmt);
        Assert.Equal(139649520m, r.SumAmt);
        Assert.Equal(0m, r.Bonus);
        Assert.Equal("20261130", r.EvidenceDate);
    }

    [Fact]
    public void 다른_달이_오면_멈춤()
    {
        Assert.Throws<SevenDataException>(() => SevenCloseApi.ParseResponse(
            Res(Response("1", $"N{US}202610{US}041360{US}스마일상회{US}1{US}1{US}0{US}1{US}1{US}{US}")), 2026, 11, CloseTab.General));
    }

    [Fact]
    public void 내역이_없으면_빈_목록()
    {
        var (rows, total) = SevenCloseApi.ParseResponse(Res(Response("0")), 2026, 12, CloseTab.General);
        Assert.Empty(rows);
        Assert.Equal(0, total);
    }

    [Fact]
    public async Task 여러_쪽이면_모두_받음()
    {
        int calls = 0;
        var api = new SevenCloseApi((path, body, ct) =>
        {
            calls++;
            var page = body.Contains($"202611{US}0{US}") ? 0 : 1;
            var rows = Enumerable.Range(0, page == 0 ? 50 : 10)
                .Select(i => $"N{US}202611{US}041360{US}x{US}0{US}100{US}0{US}100{US}100{US}{US}").ToArray();
            return Task.FromResult(Res(Response("60", rows)));
        }, () => "W");
        var list = await api.RetrieveAllAsync(2026, 11, CloseTab.General);
        Assert.Equal(2, calls);
        Assert.Equal(60, list.Rows.Count);
        Assert.Equal(6000m, list.Rows.Sum(r => r.BuyAmt));
    }
}
