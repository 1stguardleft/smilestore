using SmileStore.Core;
using SmileStore.Core.Address;
using SmileStore.Core.Firebird;
using SmileStore.Core.Storage;
using Xunit;

namespace SmileStore.Tests;

/// <summary>매장 좌표 받기 (2026-12-16) : 홈페이지 지도 점포찾기 읽기·짝짓기·저장. 실제 매장·주소가 아닌 예시 값.</summary>
public sealed class StoreCoordTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "smilestore_coord_" + Guid.NewGuid().ToString("N"));

    public StoreCoordTests()
    {
        CoreBootstrap.Initialize();
        Directory.CreateDirectory(_root);
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch { }
    }

    // 홈페이지 목록과 같은 모양 (아이콘·주석·&nbsp; 포함)
    private const string MapHtml = """
        <ul>
            <li>
                <a href="javascript: document.mapifrmAction.markerClick(0,37.5779192690523,126.97986720283923);">
                <span>가나궁점 <img src="/front/img/util/new/ico_parcel.png" alt="무인택배접수" border="0"><img src='/x.png' alt="FedEx" border="0">
                <!--  <img src='/y.png' alt='포켓스탑'> -->
                 <!-- img src='/z.png' alt='핫푸드' -->
                </span>
                <span>서울 마바구 삼청로 22&nbsp;1,2층 사간동</span>
                <span></span>
            </a>
            </li>
            <li>
                <a href="javascript: document.mapifrmAction.markerClick(1,37.472891002,126.864545);">
                <span>1109미)다라푸르지오점 </span>
                <span>경기 사아시 다라동489-32 상가 105</span>
            </a></li>
            <li><a href="javascript: document.mapifrmAction.markerClick(2,37.1,127.1);"><span>중앙점</span><span>서울 자차구 중앙로 1 1층</span></a></li>
            <li><a href="javascript: document.mapifrmAction.markerClick(3,37.2,127.2);"><span>중앙점</span><span>경기 카타시 중앙로 9</span></a></li>
            <li><a href="javascript: document.mapifrmAction.markerClick(4,0,0);"><span>이상한점</span><span>어딘가</span></a></li>
        </ul>
        """;

    private static Core.Course.PanStore Store(long id, string full, string addr1 = "", string addr2 = "") =>
        CourseSourceReader.ToStore(id, full, "기사A", "세븐일레븐", "", "", addr1, addr2);

    [Fact]
    public void 지도_목록_읽기()
    {
        var list = SevenBranchSite.ParseMap(MapHtml);
        Assert.Equal(4, list.Count);   // 좌표 0,0은 버림
        Assert.Equal(("가나궁점", "서울 마바구 삼청로 22 1,2층 사간동"), (list[0].Name, list[0].Address));
        Assert.Equal(37.5779192690523, list[0].Lat, 10);
        Assert.Equal(126.97986720283923, list[0].Lng, 10);
        Assert.Equal("1109미)다라푸르지오점", list[1].Name);

        var gu = SevenBranchSite.ParseGugun("""<select><option value="">구/군</option><option value="가나구">가나구</option><option value="사아시 다라구">x</option></select>""");
        Assert.Equal(["가나구", "사아시 다라구"], gu);
    }

    [Fact]
    public void 좌표_짝짓기()
    {
        var branches = SevenBranchSite.ParseMap(MapHtml);
        var rows = StoreCoordMatcher.Match(
        [
            Store(1, "가나궁점 11111"),                                   // 이름 1곳
            Store(2, "다라푸르지오점 22222"),                              // 앞머리 "1109미)" 빼고 같음
            Store(3, "중앙점 33333", "경기 카타시 중앙로 9"),               // 같은 이름 2곳 → 주소로
            Store(4, "중앙점 44444"),                                      // 같은 이름 2곳, 주소 없음 → 못 함
            Store(5, "새이름점 55555", "서울특별시 마바구 삼청로 22 1,2층 사간동"),   // 이름 없음 → 주소로
            Store(6, "없는점 66666"),
        ], branches);
        Assert.Equal("가나궁점", rows[0].Pick?.Name);
        Assert.Equal("1109미)다라푸르지오점", rows[1].Pick?.Name);
        Assert.Equal(127.2, rows[2].Pick!.Lng, 6);
        Assert.Equal("이름·주소", rows[2].How);
        Assert.Null(rows[3].Pick);
        Assert.Equal("같은 이름 2곳", rows[3].How);
        Assert.Equal("가나궁점", rows[4].Pick?.Name);
        Assert.Equal("주소", rows[4].How);
        Assert.Null(rows[5].Pick);

        Assert.True(StoreCoordMatcher.SameAddress("서울특별시 마바구 삼청로 22", "서울 마바구 삼청로 22 1,2층"));
        Assert.False(StoreCoordMatcher.SameAddress("서울 마바구", "서울 마바구 삼청로 22"));   // 너무 짧으면 같다고 안 봄
    }

    [Fact]
    public void 좌표_저장_다시_받으면_덮어씀()
    {
        var db = new SmileDatabase(Path.Combine(_root, "app.db"));
        db.EnsureCreated();
        var repo = new StoreCoordRepository(db);
        var s = Store(1, "가나궁점 11111");
        repo.Save(new DateTime(2026, 12, 16, 10, 0, 0), [new StoreCoordRow(s, new SevenMapBranch("가나궁점", "주소1", 37.1, 127.1), 1), new StoreCoordRow(Store(2, "없는점 2"), null, 0)]);
        repo.Save(new DateTime(2026, 12, 17, 10, 0, 0), [new StoreCoordRow(s, new SevenMapBranch("가나궁점", "주소2", 37.2, 127.2), 1)]);
        var all = repo.GetAll();
        var c = Assert.Single(all).Value;
        Assert.Equal((37.2, 127.2, "주소2", 17), (c.Lat, c.Lng, c.BranchAddress, c.FetchedAt.Day));
    }
}
