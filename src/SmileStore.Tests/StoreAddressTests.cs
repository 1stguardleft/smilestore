using SmileStore.Core;
using SmileStore.Core.Address;
using SmileStore.Core.Firebird;
using Xunit;

namespace SmileStore.Tests;

/// <summary>세븐 매장 주소 넣기 (2026-12-16) : 홈페이지 표 읽기·이름 짝짓기·주소 나누기. 실제 매장·주소가 아닌 예시 값.</summary>
public class StoreAddressTests
{
    public StoreAddressTests() => CoreBootstrap.Initialize();

    private const string Html = """
        <table class="board_list"><tbody>
            <tr>
                <td>1109미)가나푸르지오점</td>
                <td class="alL">경기 가나시 가나동489-32 상가 105 <br/>
                    <strong>도로명주소</strong>
                </td>
                <td><a href="#" class="btn_set btnRe">선택</a> </td>
            </tr>
            <tr>
                <td>다라역점</td>
                <td class="alL">서울특별시 마바구 다라1길 66 1층 <br/>
                    <strong>도로명주소</strong>
                </td>
                <td>선택</td>
            </tr>
            <tr>
                <td>다라역점</td>
                <td class="alL">서울특별시 마바구 다라1길 66 1층 <br/><strong>도로명주소</strong></td>
                <td>선택</td>
            </tr>
            <tr>
                <td>중앙점</td>
                <td class="alL">서울 사아구 중앙로 1 &amp; 2층<br/></td>
                <td>선택</td>
            </tr>
            <tr>
                <td>중앙점</td>
                <td class="alL">부산 자차구 중앙대로 9<br/></td>
                <td>선택</td>
            </tr>
        </tbody></table>
        """;

    [Fact]
    public void 홈페이지_표_읽기_겹침_한번만()
    {
        var list = SevenBranchSite.Parse(Html);
        Assert.Equal(4, list.Count);
        Assert.Equal(new SevenBranch("1109미)가나푸르지오점", "경기 가나시 가나동489-32 상가 105"), list[0]);
        Assert.Equal("서울 사아구 중앙로 1 & 2층", list[2].Address);
    }

    [Theory]
    [InlineData("New Wave 소공점", "소공점")]
    [InlineData("N/W 소공점", "소공점")]
    [InlineData("1109미)가나푸르지오점", "가나푸르지오점")]
    [InlineData("상암 DMC(빌)점", "상암dmc빌점")]
    public void 이름_비교용(string name, string expected) => Assert.Equal(expected, StoreAddressMatcher.NormName(name));

    private static Core.Course.PanStore Store(long id, string full, string addr1 = "", string addr2 = "") =>
        CourseSourceReader.ToStore(id, full, "기사A", "세븐일레븐", "", "", addr1, addr2);

    [Fact]
    public void 짝짓기_상태()
    {
        var branches = SevenBranchSite.Parse(Html);
        var rows = StoreAddressMatcher.Match(new[]
        {
            Store(1, "다라역점 58189"),                                      // 비어 있음 → 새로 넣음
            Store(2, "가나푸르지오점 11111", "가나동 489-32"),                // 같은 동 → 바꿈
            Store(3, "중앙점 22222", "중앙로 1"),                             // 같은 이름 2곳
            Store(4, "없는점 33333"),                                        // 못 찾음
            Store(5, "New Wave 다라역 44444", "엉뚱동 1-1"),                   // '점' 없이도 찾음, 동이 안 겹침 → 확인 필요
            Store(6, "다라역점 55555", "서울특별시 마바구 다라1길 66 1층"),       // 이미 같음
        }, branches);
        Assert.Equal(StoreAddressStatus.Change, rows[0].Status);
        Assert.Equal(StoreAddressStatus.Change, rows[1].Status);
        Assert.Equal(StoreAddressStatus.Many, rows[2].Status);
        Assert.Equal(2, rows[2].Candidates.Count);
        Assert.Equal(StoreAddressStatus.NotFound, rows[3].Status);
        Assert.Equal(StoreAddressStatus.Check, rows[4].Status);
        Assert.Equal(StoreAddressStatus.Same, rows[5].Status);
    }

    [Fact]
    public void 같은_이름_여러_곳이면_이름이_정확히_같은_지점()
    {
        var branches = new[] { new SevenBranch("종각점", "서울 종로구 가길 1"), new SevenBranch("New Wave 종각점", "서울 종로구 나대로 2") };
        var rows = StoreAddressMatcher.Match(new[] { Store(1, "New Wave 종각점 64305"), Store(2, "종각점 11111"), Store(3, "N/W 종각점 22222") }, branches);
        Assert.Equal("서울 종로구 나대로 2", rows[0].Pick?.Address);
        Assert.Equal("서울 종로구 가길 1", rows[1].Pick?.Address);
        Assert.Equal(StoreAddressStatus.Many, rows[2].Status);   // 정확히 같은 이름이 없으면 그대로 고르게 둠
    }

    [Theory]
    [InlineData("남현동 1061-2", "서울특별시 관악구 남현1길 661층", false)]
    [InlineData("종로삼청로22", "서울 종로구 삼청로 221,2층 사간동", false)]
    [InlineData("서울시 충정로3가72-1", "서울특별시 서대문구 경기대로 26-26(충정로3가)", false)]
    [InlineData("우리금융센타 근린공원", "서울 마포구 월드컵북로 60길13", false)]   // 지금 주소에 동·도로 이름 없음 → 판단 안 함
    [InlineData("", "서울 마포구 월드컵북로 60길13", false)]
    [InlineData("강남구 역삼동 1-1", "부산 해운대구 우동 3-3", true)]
    public void 지금_주소와_많이_다른지(string oldAddr, string newAddr, bool expected) =>
        Assert.Equal(expected, StoreAddressMatcher.LooksDifferent(oldAddr, newAddr));

    [Fact]
    public void 주소_나누기_100바이트()
    {
        Assert.Equal(("서울 마포구 월드컵북로 60길 13", ""), StoreAddressMatcher.Split("서울  마포구 월드컵북로 60길 13 "));
        var longAddr = "서울특별시 서대문구 경기대로 26-26, 지하1층 102호(B1-2-3)(충정로3가, 어바니엘) 가나다라마바사 아자차카타파하 상가 전면 오른쪽";
        Assert.True(KoreanText.ByteCount(longAddr) > 100);
        var (a1, a2) = StoreAddressMatcher.Split(longAddr);
        Assert.True(KoreanText.ByteCount(a1) <= 100);
        Assert.True(KoreanText.ByteCount(a2) <= 100);
        Assert.Equal(longAddr, $"{a1} {a2}");
    }

    [Fact]
    public void 화면에서_직접_고치기()
    {
        // 바꿀 내용 : 같은 주소면 없음, 다르면 두 칸으로 나눠 원래 주소와 함께
        var s = Store(7, "다라역점 58189", "서울특별시 마바구 다라1길 66 1층");
        Assert.Null(StoreAddressMatcher.ToChange(s, "서울특별시  마바구 다라1길 66 1층 ", "직접 입력"));
        Assert.Null(StoreAddressMatcher.ToChange(s, "  ", "직접 입력"));
        var c = StoreAddressMatcher.ToChange(s, "서울특별시 마바구 다라2길 3", "다라역점");
        Assert.NotNull(c);
        Assert.Equal(("서울특별시 마바구 다라2길 3", "", "서울특별시 마바구 다라1길 66 1층", "다라역점"), (c!.NewAddr1, c.NewAddr2, c.OldAddr1, c.Source));
        Assert.True(StoreAddressMatcher.Fits("서울특별시 마바구 다라2길 3"));
        Assert.False(StoreAddressMatcher.Fits(string.Concat(Enumerable.Repeat("가나다라마바사아자차카", 12))));

        // 지점 찾기 : 이름으로 시작 → 이름에 들어 있음 → 주소에 들어 있음
        var branches = StoreAddressMatcher.Search(SevenBranchSite.Parse(Html), "");
        Assert.Empty(branches);
        var all = SevenBranchSite.Parse(Html);
        var r = StoreAddressMatcher.Search(all, "다라");
        Assert.Equal("다라역점", r[0].Name);
        var byAddr = StoreAddressMatcher.Search(all, "중앙로 1");
        Assert.Contains(byAddr, b => b.Name == "중앙점");
    }
}
