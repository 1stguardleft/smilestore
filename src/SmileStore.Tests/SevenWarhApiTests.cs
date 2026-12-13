using SmileStore.Core.Portal;
using Xunit;

namespace SmileStore.Tests;

/// <summary>
/// 세븐 포탈 [입고 및 조정] 조회 API (plan 10-1, analysis 4.7).
/// 캡처 문서(document/파트너포탈/API/세븐일레븐_직납입고조정_API.md)의 요청·응답 모양으로 검증한다.
/// </summary>
public sealed class SevenWarhApiTests
{
    private const char RS = SsvMessage.RS, US = SsvMessage.US, NUL = SsvMessage.NUL;

    private static readonly WarhQuery Q = new("52317", "외대미니점", new DateOnly(2026, 12, 7),
                                              new DateOnly(2026, 12, 1), new DateOnly(2026, 12, 10));

    [Fact]
    public void 조회요청은_캡처한_화면요청과_같다()
    {
        var body = SevenWarhApi.BuildRetrieveRequest("WM123", Q).Serialize();
        var expected =
            $"SSV:utf-8{RS}WMONID=WM123{RS}authSeq=-999{RS}pvdtTreatYn=N{RS}Dataset:dsRetvCnd{RS}" +
            $"_RowType_{US}warhYmd:STRING(256){US}custCd:STRING(256){US}strCd:STRING(256){US}strNm:STRING(256){US}strtDt:STRING(256){US}endDt:STRING(256){RS}" +
            $"N{US}20261207{US}{NUL}{US}52317{US}외대미니점{US}20261201{US}20261210{RS}{RS}";
        Assert.Equal(expected, body);
    }

    [Fact]
    public void 조회기간은_입고일이_속한_달_1일부터_오늘까지_말일을_넘지_않음()
    {
        var a = WarhQuery.ForDate("1", "a", new DateOnly(2026, 12, 7), new DateOnly(2026, 12, 11));
        Assert.Equal((new DateOnly(2026, 12, 1), new DateOnly(2026, 12, 11)), (a.PeriodFrom, a.PeriodTo));
        var b = WarhQuery.ForDate("1", "a", new DateOnly(2026, 11, 30), new DateOnly(2026, 12, 1));
        Assert.Equal((new DateOnly(2026, 11, 1), new DateOnly(2026, 11, 30)), (b.PeriodFrom, b.PeriodTo));
    }

    [Fact]
    public void SSV_읽고_다시_쓰면_타입만_대문자로_바뀜()
    {
        var text = $"SSV:UTF-8{RS}ErrorCode:int=0{RS}Dataset:dsMaster{RS}_RowType_{US}itemCd:string(32){US}warhQty:int(4){RS}" +
                   $"N{US}090664{US}0{RS}N{US}{NUL}{US}{RS}{RS}";
        var m = SsvMessage.Parse(text);
        Assert.Equal("0", m.GetVariable("ErrorCode"));
        var ds = m.FindDataset("dsMaster")!;
        Assert.Equal(["itemCd", "warhQty"], ds.Columns);
        Assert.Null(ds.Rows[1].Values[0]);
        Assert.Equal("", ds.Rows[1].Values[1]);

        var again = new SsvMessage();
        again.Datasets.Add(ds);
        Assert.Contains($"_RowType_{US}itemCd:STRING(32){US}warhQty:INT(4){RS}N{US}090664{US}0{RS}N{US}{NUL}{US}{RS}{RS}", again.Serialize());
    }

    [Fact]
    public void 값에_구분문자가_있으면_보내지_않음()
    {
        var m = new SsvMessage();
        m.SetVariable("x", "a" + US + "b");
        Assert.Throws<InvalidOperationException>(() => m.Serialize());
    }

    // ---- 조회 응답 검증 ----

    private static string Response(string errorVars, params string[] rows)
    {
        var head = $"_RowType_{US}RMsg:string(32){US}itemBarc:string(32){US}itemCd:string(32){US}itemNm:string(32){US}" +
                   $"strCd:string(32){US}warhQty:int(4){US}warhCpm:int(4){US}warhSlem:int(4){US}warhYmd:string(32)";
        return $"SSV:UTF-8{RS}{errorVars}Dataset:dsMaster{RS}{head}{RS}" + string.Concat(rows.Select(r => r + RS)) + RS;
    }

    private static string Row(string? barc, string item, string name, string qty = "0", string str = "52317", string ymd = "20261207") =>
        string.Join(US, "N", NUL.ToString(), barc ?? NUL.ToString(), item, name, str, qty, "2700", "3500", ymd);

    private static readonly string Ok = $"ErrorCode:int=0{RS}";

    [Fact]
    public void 정상_응답을_상품목록으로_읽음()
    {
        var body = Response(Ok, Row("1171360100088", "090664", "스마일)감귤"), Row("8800000000001", "090001", "바나나3입", "2"));
        var list = SevenWarhApi.ParseRetrieveResponse(new SsvHttpResult(200, body), Q);
        Assert.Equal(2, list.Items.Count);
        var a = list.Items[0];
        Assert.Equal(("1171360100088", "090664", "스마일)감귤", 0, 2700, 3500), (a.Barcode, a.ItemCode, a.ItemName, a.WarhQty, a.CostPrice, a.SalePrice));
        Assert.Equal(2, list.Items[1].WarhQty);
    }

    [Fact]
    public void 반품_조정_상태_칸을_읽고_최종수량을_계산()
    {
        var head = $"_RowType_{US}itemBarc:string(32){US}itemCd:string(32){US}itemNm:string(32){US}strCd:string(32){US}warhYmd:string(32){US}" +
                   $"warhQty:int(4){US}rtQty:int(4){US}djsQty:int(4){US}sttDvCd:string(32)";
        string R(string qty, string rt, string djs, string st) => string.Join(US, "N", "1", "090671", "a", "52317", "20261207", qty, rt, djs, st);
        var body = $"SSV:UTF-8{RS}ErrorCode:int=0{RS}Dataset:dsMaster{RS}{head}{RS}" +
                   $"{R("3", "", "6", "2")}{RS}{R("0", "2", "", "0")}{RS}{R("10", "1", "", "1")}{RS}{RS}";
        var items = SevenWarhApi.ParseRetrieveResponse(new SsvHttpResult(200, body), Q).Items;
        Assert.Equal([6, -2, 9], items.Select(i => i.FinalQty));
        Assert.Equal(("2", 6, 0), (items[0].Status, items[0].DjsQty, items[0].RtQty));
        Assert.All(items, i => Assert.True(i.HasAnyEntry));
    }

    [Fact]
    public void 점포코드_앞자리_0은_같은_점포로_봄()
    {
        var body = Response(Ok, Row("1", "1", "a", str: "052317"));
        Assert.Single(SevenWarhApi.ParseRetrieveResponse(new SsvHttpResult(200, body), Q).Items);
    }

    [Fact]
    public void ErrorCode가_없으면_성공으로_보지_않음()
    {
        var body = Response("", Row("1", "1", "a"));
        Assert.Throws<SevenDataException>(() => SevenWarhApi.ParseRetrieveResponse(new SsvHttpResult(200, body), Q));
    }

    [Fact]
    public void ErrorCode가_0이_아니면_오류메시지와_함께_실패()
    {
        var body = Response($"ErrorCode:int=-1{RS}ErrorMsg:string=조회 권한 없음{RS}");
        var ex = Assert.Throws<SevenDataException>(() => SevenWarhApi.ParseRetrieveResponse(new SsvHttpResult(200, body), Q));
        Assert.Contains("조회 권한 없음", ex.Message);
    }

    [Fact]
    public void SSV가_아니면_로그인_끊김으로_안내()
    {
        var ex = Assert.Throws<SevenSessionExpiredException>(() =>
            SevenWarhApi.ParseRetrieveResponse(new SsvHttpResult(200, "<html>login</html>"), Q));
        Assert.Contains("로그인", ex.Message);
    }

    [Fact]
    public void HTTP_오류면_실패()
    {
        Assert.Throws<SevenDataException>(() => SevenWarhApi.ParseRetrieveResponse(new SsvHttpResult(500, ""), Q));
    }

    [Theory]
    [InlineData("99999", "20261207")]
    [InlineData("52317", "20261208")]
    public void 다른_점포나_날짜_행이_있으면_실패(string str, string ymd)
    {
        var body = Response(Ok, Row("1", "1", "a"), Row("2", "2", "b", str: str, ymd: ymd));
        Assert.Throws<SevenDataException>(() => SevenWarhApi.ParseRetrieveResponse(new SsvHttpResult(200, body), Q));
    }

    [Fact]
    public void 필요한_칸이_없으면_실패()
    {
        var body = $"SSV:UTF-8{RS}ErrorCode:int=0{RS}Dataset:dsMaster{RS}_RowType_{US}itemCd:string(32){RS}{RS}";
        Assert.Throws<SevenDataException>(() => SevenWarhApi.ParseRetrieveResponse(new SsvHttpResult(200, body), Q));
    }

    [Fact]
    public void 수량이_정수가_아니면_실패()
    {
        var body = Response(Ok, Row("1", "1", "a", qty: "1.5"));
        Assert.Throws<SevenDataException>(() => SevenWarhApi.ParseRetrieveResponse(new SsvHttpResult(200, body), Q));
    }

    [Fact]
    public async Task RetrieveAsync는_조회경로로_요청을_보냄()
    {
        string? path = null, sent = null;
        var api = new SevenWarhApi((p, b, _) =>
        {
            path = p; sent = b;
            return Task.FromResult(new SsvHttpResult(200, Response(Ok, Row("1", "1", "a"))));
        }, () => "WM9");
        var list = await api.RetrieveAsync(Q);
        Assert.Equal(SevenWarhApi.RetrievePath, path);
        Assert.Contains("WMONID=WM9", sent);
        Assert.Single(list.Items);
    }

    // ---- 바코드 점검 ----

    [Fact]
    public void 바코드_빈행과_중복을_찾음()
    {
        var body = Response(Ok,
            Row("1171360100088", "090664", "감귤", qty: "1"),
            Row(null, "090665", "사과"),
            Row("8800000000001", "090666", "바나나3입"),
            Row("8800000000001", "090667", "바나나3입(소)"),
            Row("123", "090668", "배"));
        var list = SevenWarhApi.ParseRetrieveResponse(new SsvHttpResult(200, body), Q);
        var r = WarhListCheck.Check(list);
        Assert.False(r.BarcodeOk);
        Assert.Single(r.NoBarcode);
        Assert.Single(r.DupBarcode);
        Assert.Single(r.OddBarcode);
        Assert.Single(r.NonZeroQty);
        Assert.Contains("바코드 빈 행 1", WarhListCheck.Report(r, list));
    }

    [Fact]
    public void 바코드가_모두_있고_1행씩이면_짝짓기_가능()
    {
        var body = Response(Ok, Row("1171360100088", "090664", "감귤"), Row("8800000000001", "090666", "바나나3입"));
        var list = SevenWarhApi.ParseRetrieveResponse(new SsvHttpResult(200, body), Q);
        Assert.True(WarhListCheck.Check(list).BarcodeOk);
    }
}
