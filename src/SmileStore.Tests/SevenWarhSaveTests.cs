using SmileStore.Core;
using SmileStore.Core.Portal;
using SmileStore.Core.Storage;
using Xunit;

namespace SmileStore.Tests;

/// <summary>
/// 세븐 포탈 [입고 및 조정] 저장 API와 입력 기록 (plan 10-3, requirement 5.8, analysis 4.7).
/// 저장 요청 = 조회 조건 + 바뀐 행마다 U(새 값) + O(조회 원본) 한 쌍.
/// </summary>
public sealed class SevenWarhSaveTests : IDisposable
{
    private const char RS = SsvMessage.RS, US = SsvMessage.US, NUL = SsvMessage.NUL;

    private static readonly WarhQuery Q = new("52317", "외대미니점", new DateOnly(2026, 12, 7),
                                              new DateOnly(2026, 12, 1), new DateOnly(2026, 12, 10));

    private readonly string _root;

    public SevenWarhSaveTests()
    {
        CoreBootstrap.Initialize();
        _root = Path.Combine(Path.GetTempPath(), "smilewarh_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_root);
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch { }
    }

    private static string Response(string errorVars, params string[] rows)
    {
        var head = $"_RowType_{US}RMsg:string(32){US}itemBarc:string(32){US}itemCd:string(32){US}itemNm:string(32){US}" +
                   $"strCd:string(32){US}warhQty:int(4){US}warhCpm:int(4){US}warhCpmAmt:int(8){US}warhYmd:string(32)";
        return $"SSV:UTF-8{RS}{errorVars}Dataset:dsMaster{RS}{head}{RS}" + string.Concat(rows.Select(r => r + RS)) + RS;
    }

    private static string Row(string barc, string item, string name, string qty = "0") =>
        string.Join(US, "N", NUL.ToString(), barc, item, name, "52317", qty, "2700", "", "20261207");

    private static readonly string Ok = $"resultCount:int=0{RS}ErrorCode:int=0{RS}";

    private const string Gyul = "1171360100088", Banana = "8800000000001";

    private static WarhList Current(string gyulQty = "0", string bananaQty = "0") =>
        SevenWarhApi.ParseRetrieveResponse(new SsvHttpResult(200,
            Response(Ok, Row(Gyul, "090664", "스마일)감귤", gyulQty), Row(Banana, "090001", "스마일)바나나3입", bananaQty))), Q);

    private static WarhChange Change(int row, string barc, int oldQty, int newQty) => new(row, barc, null, null, oldQty, newQty);

    [Fact]
    public void 저장요청은_조회조건과_바뀐행의_U_O_쌍을_보냄()
    {
        var list = Current();
        var body = SevenWarhApi.BuildSaveRequest("WM1", list, [Change(1, Banana, 0, 3)]).Serialize();

        // 변수·조회조건은 조회 요청과 같다
        Assert.StartsWith(SevenWarhApi.BuildRetrieveRequest("WM1", Q).Serialize(), body);

        var m = SsvMessage.Parse(body);
        var ds = m.FindDataset("dsMaster")!;
        Assert.Equal(list.Raw.Columns, ds.Columns);
        Assert.Contains($"_RowType_{US}RMsg:STRING(32){US}itemBarc:STRING(32)", body);   // 요청은 타입 대문자
        Assert.Equal(["U", "O"], ds.Rows.Select(r => r.RowType));
        int q = ds.Col("warhQty");
        Assert.Equal("3", ds.Rows[0].Values[q]);
        Assert.Equal("0", ds.Rows[1].Values[q]);
        // 다른 칸은 조회 원본 그대로 (NULL은 NULL, 빈 숫자는 빈 값, 금액 칸도 그대로)
        var orig = list.Raw.Rows[1].Values;
        for (int i = 0; i < orig.Length; i++)
        {
            Assert.Equal(orig[i], ds.Rows[1].Values[i]);
            if (i != q) Assert.Equal(orig[i], ds.Rows[0].Values[i]);
        }
        Assert.Null(ds.Rows[0].Values[ds.Col("RMsg")]);
        Assert.Equal("", ds.Rows[0].Values[ds.Col("warhCpmAmt")]);
        // 조회 원본은 바뀌지 않는다
        Assert.Equal("0", list.Raw.Rows[1].Values[q]);
    }

    [Fact]
    public void 여러_상품은_U_O_쌍을_이어_붙임()
    {
        var ds = SevenWarhApi.BuildSaveRequest("WM1", Current(), [Change(0, Gyul, 0, 1), Change(1, Banana, 0, 6)]).FindDataset("dsMaster")!;
        Assert.Equal(["U", "O", "U", "O"], ds.Rows.Select(r => r.RowType));
        Assert.Equal(Gyul, ds.Rows[0].Values[ds.Col("itemBarc")]);
        Assert.Equal(Banana, ds.Rows[2].Values[ds.Col("itemBarc")]);
    }

    [Fact]
    public void 계획과_목록이_다르면_보내지_않음()
    {
        // 계획을 세울 때는 0개였는데 지금 목록은 2개 → 다른 사람이 넣은 것
        Assert.Throws<SevenDataException>(() => SevenWarhApi.BuildSaveRequest("WM1", Current(bananaQty: "2"), [Change(1, Banana, 0, 3)]));
        // 행 번호와 바코드가 다름
        Assert.Throws<SevenDataException>(() => SevenWarhApi.BuildSaveRequest("WM1", Current(), [Change(0, Banana, 0, 3)]));
        // 목록에 없는 행
        Assert.Throws<SevenDataException>(() => SevenWarhApi.BuildSaveRequest("WM1", Current(), [Change(5, Banana, 0, 3)]));
        // 같은 행 두 번, 바꿀 것 없음
        Assert.Throws<ArgumentException>(() => SevenWarhApi.BuildSaveRequest("WM1", Current(), [Change(1, Banana, 0, 3), Change(1, Banana, 0, 4)]));
        Assert.Throws<ArgumentException>(() => SevenWarhApi.BuildSaveRequest("WM1", Current(), []));
    }

    [Fact]
    public void 저장응답에서_새_수량이_보이면_성공()
    {
        var res = new SsvHttpResult(200, Response(Ok, Row(Gyul, "090664", "스마일)감귤"), Row(Banana, "090001", "스마일)바나나3입", "3")));
        var list = SevenWarhApi.ParseSaveResponse(res, Q, [Change(1, Banana, 0, 3)]);
        Assert.Equal(3, list.Items[1].WarhQty);
    }

    [Fact]
    public void 저장응답_수량이_새_값이_아니면_실패()
    {
        var res = new SsvHttpResult(200, Response(Ok, Row(Gyul, "090664", "스마일)감귤"), Row(Banana, "090001", "스마일)바나나3입", "0")));
        var ex = Assert.Throws<SevenDataException>(() => SevenWarhApi.ParseSaveResponse(res, Q, [Change(1, Banana, 0, 3)]));
        Assert.Contains("수량이 맞지 않습니다", ex.Message);
    }

    [Fact]
    public void 저장응답에_그_상품이_없거나_목록이_없으면_실패()
    {
        var noItem = new SsvHttpResult(200, Response(Ok, Row(Gyul, "090664", "스마일)감귤")));
        Assert.Throws<SevenDataException>(() => SevenWarhApi.ParseSaveResponse(noItem, Q, [Change(1, Banana, 0, 3)]));
        var noList = new SsvHttpResult(200, $"SSV:UTF-8{RS}ErrorCode:int=0{RS}");
        Assert.Throws<SevenDataException>(() => SevenWarhApi.ParseSaveResponse(noList, Q, [Change(1, Banana, 0, 3)]));
    }

    [Fact]
    public void 저장응답_ErrorCode가_0이_아니면_실패()
    {
        var res = new SsvHttpResult(200, Response($"ErrorCode:int=-1{RS}ErrorMsg:string=마감된 자료{RS}"));
        var ex = Assert.Throws<SevenDataException>(() => SevenWarhApi.ParseSaveResponse(res, Q, [Change(1, Banana, 0, 3)]));
        Assert.Contains("마감된 자료", ex.Message);
    }

    [Fact]
    public async Task SaveAsync는_저장경로로_보내고_갱신목록을_돌려줌()
    {
        string? path = null, sent = null;
        var api = new SevenWarhApi((p, b, _) =>
        {
            path = p; sent = b;
            return Task.FromResult(new SsvHttpResult(200, Response(Ok, Row(Gyul, "090664", "스마일)감귤", "1"), Row(Banana, "090001", "스마일)바나나3입"))));
        }, () => "WM9");
        var list = await api.SaveAsync(Current(), [Change(0, Gyul, 0, 1)]);
        Assert.Equal(SevenWarhApi.SavePath, path);
        Assert.Contains("WMONID=WM9", sent);
        Assert.Equal(1, list.Items[0].WarhQty);
    }

    // ---- 입력 기록 ----

    [Fact]
    public void 입력기록은_성공한_건의_마지막_시각만_참고로_돌려줌()
    {
        var db = new SmileDatabase(Path.Combine(_root, "app.db"));
        db.EnsureCreated();
        var repo = new PortalInputRepository(db);
        var q0 = Q with { StoreCode = "052317" };
        repo.Record(new DateTime(2026, 12, 13, 9, 0, 0), q0, [Change(1, Banana, 0, 3)], success: false, "포탈 오류", devMode: true);
        repo.Record(new DateTime(2026, 12, 13, 9, 5, 0), q0, [Change(0, Gyul, 0, 1), Change(1, Banana, 0, 3)], success: true, null, devMode: true);
        repo.Record(new DateTime(2026, 12, 13, 9, 9, 0), Q with { WarhDate = new DateOnly(2026, 12, 8) }, [Change(0, Gyul, 0, 2)], success: false, "x", devMode: false);

        var map = repo.LastSuccess(new DateOnly(2026, 12, 1), new DateOnly(2026, 12, 31));
        var one = Assert.Single(map);
        Assert.Equal(("52317", new DateOnly(2026, 12, 7)), one.Key);   // 점포코드 앞자리 0은 빼고 둔다
        Assert.Equal(new DateTime(2026, 12, 13, 9, 5, 0), one.Value.At);
        Assert.Null(one.Value.PortalAmount);
        Assert.Equal("포탈에 입고 입력함 (12/13 09:05)", PortalInputRepository.NoteText(one.Value.At, one.Value.PortalAmount));
        Assert.Empty(repo.LastSuccess(new DateOnly(2026, 12, 8), new DateOnly(2026, 12, 31)));

        // 넣은 뒤 다시 받은 포탈 금액은 그 입력 줄들에 적히고, 같은 건을 나중에 또 넣으면 마지막 입력의 금액을 쓴다
        repo.SetPortalAmount(new DateTime(2026, 12, 13, 9, 5, 0), q0, 15330m);
        Assert.Equal(15330, repo.LastSuccess(new DateOnly(2026, 12, 1), new DateOnly(2026, 12, 31)).Single().Value.PortalAmount);
        Assert.Equal("포탈에 입고 입력함 (12/13 09:05 · 포탈 15,330원)", PortalInputRepository.NoteText(new DateTime(2026, 12, 13, 9, 5, 0), 15330));
        repo.Record(new DateTime(2026, 12, 13, 10, 0, 0), q0, [Change(0, Gyul, 1, 2)], success: true, null, devMode: false);
        var last = repo.LastSuccess(new DateOnly(2026, 12, 1), new DateOnly(2026, 12, 31)).Single().Value;
        Assert.Equal((new DateTime(2026, 12, 13, 10, 0, 0), (long?)null), (last.At, last.PortalAmount));
    }

    // ---- [조회] 탭 합계 (넣은 뒤 포탈 금액 다시 받기) ----

    private static string TotalsResponse(params string[] rows)
    {
        var head = $"_RowType_{US}strCd:string(32){US}warhYmd:string(32){US}warhDvCd:string(2){US}warhQty:int(4){US}" +
                   $"txAmt:bigdecimal(16){US}vatAmt:bigdecimal(16){US}dftxAmt:bigdecimal(16){US}zeroAmt:bigdecimal(16)";
        return $"SSV:UTF-8{RS}{Ok}Dataset:dsMaster{RS}{head}{RS}" + string.Concat(rows.Select(r => r + RS)) + RS;
    }

    private static string TRow(string str, string ymd, string dv, string qty, string tx, string vat, string dftx) =>
        string.Join(US, "N", str, ymd, dv, qty, tx, vat, dftx, "");

    [Fact]
    public void 합계응답에서_그_점포_입고일의_입고와_반품_금액을_더함()
    {
        var res = new SsvHttpResult(200, TotalsResponse(
            TRow("52317", "20261207", "01", "6", "0", "0", "13140"),      // 캡처한 외대미니점 입고
            TRow("52317", "20261207", "02", "-2", "0", "0", "-8700"),     // 반품
            TRow("52317", "20261206", "01", "9", "1000", "100", "500"),   // 다른 날짜 → 버림
            TRow("10734", "20261207", "01", "3", "0", "0", "9000")));     // 다른 점포 → 버림
        var t = SevenWarhApi.ParseTotalsResponse(res, Q);
        Assert.Equal((13140m, 6, 1), (t.InAmount, t.InQty, t.InRows));
        Assert.Equal((-8700m, -2, 1), (t.ReturnAmount, t.ReturnQty, t.ReturnRows));
    }

    [Fact]
    public void 합계는_과세_부가세_면세_영세를_모두_더하고_행이_없으면_0()
    {
        var t = SevenWarhApi.ParseTotalsResponse(new SsvHttpResult(200, TotalsResponse(TRow("052317", "20261207", "01", "2", "1000", "100", "500"))), Q);
        Assert.Equal(1600m, t.InAmount);
        var none = SevenWarhApi.ParseTotalsResponse(new SsvHttpResult(200, TotalsResponse()), Q);
        Assert.Equal((0m, 0, 0), (none.InAmount, none.InRows, none.ReturnRows));
    }

    [Fact]
    public async Task RetrieveTotalsAsync는_조회탭_경로로_조회요청과_같은_본문을_보냄()
    {
        string? path = null, sent = null;
        var api = new SevenWarhApi((p, b, _) => { path = p; sent = b; return Task.FromResult(new SsvHttpResult(200, TotalsResponse())); }, () => "WM1");
        await api.RetrieveTotalsAsync(Q);
        Assert.Equal(SevenWarhApi.TotalsPath, path);
        Assert.Equal(SevenWarhApi.BuildRetrieveRequest("WM1", Q).Serialize(), sent);
    }
}
