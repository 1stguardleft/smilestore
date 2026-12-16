using System.Net;
using System.Text.RegularExpressions;

namespace SmileStore.Core.Address;

/// <summary>세븐일레븐 홈페이지 지점찾기의 지점 1곳 (이름·주소).</summary>
public sealed record SevenBranch(string Name, string Address);

/// <summary>세븐일레븐 PC 홈페이지 지도 점포찾기의 지점 1곳 (이름·주소·좌표).</summary>
public sealed record SevenMapBranch(string Name, string Address, double Lat, double Lng);

/// <summary>
/// 세븐일레븐 공식 홈페이지 지점찾기(공개 페이지)에서 전국 지점 이름·주소를 받는다 (2026-12-16 사용자 요청, 판매박사 매장 주소 채우기).
/// 검색어 없이 한 번에 전체 목록(약 1만 곳)을 받으므로 우리 매장 이름은 밖으로 보내지 않는다. 짝짓기는 이 PC 안에서 한다.
/// 페이지 모양이 바뀌면 <see cref="Parse"/>가 0곳을 돌려주고, 부르는 쪽이 알린다.
/// </summary>
public static partial class SevenBranchSite
{
    public const string Url = "https://m.7-eleven.co.kr/library/asp/popupschBranch.asp";

    /// <summary>전체 지점 목록을 받는다(한 번 요청, 몇 MB). 실패하면 HttpRequestException 등.</summary>
    public static async Task<IReadOnlyList<SevenBranch>> FetchAllAsync(CancellationToken ct = default)
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(90) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0");
        using var body = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["intPageSize"] = "20000", ["currPage"] = "1", ["seqNo"] = "", ["searchread"] = "", ["searchText"] = "",
        });
        using var res = await http.PostAsync(Url, body, ct).ConfigureAwait(false);
        res.EnsureSuccessStatusCode();
        var html = await res.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        return Parse(html);
    }

    /// <summary>지점찾기 표(지점 | 주소 | 선택)를 읽는다. 같은 이름·주소가 겹치면 하나만.</summary>
    public static IReadOnlyList<SevenBranch> Parse(string html)
    {
        var list = new List<SevenBranch>();
        var seen = new HashSet<(string, string)>();
        foreach (Match m in RowRegex().Matches(html))
        {
            var name = Clean(m.Groups[1].Value);
            var addr = Clean(BrRegex().Split(m.Groups[2].Value)[0]);   // "<br/> 도로명주소" 앞까지
            if (name.Length == 0 || addr.Length == 0) continue;
            if (seen.Add((name, addr))) list.Add(new SevenBranch(name, addr));
        }
        return list;
    }

    // ---- PC 홈페이지 지도 점포찾기 : 좌표 (2026-12-16 사용자 요청) ----

    public const string MapUrl = "https://www.7-eleven.co.kr/util/storeLayerPop.asp";
    public const string GugunUrl = "https://www.7-eleven.co.kr/library/asp/StoreGetGugun.asp";

    /// <summary>좌표를 받을 시·도 (홈페이지 시·도 칸의 값). 납품 지역 서울·인천·경기만.</summary>
    public static readonly string[] CapitalSido = ["서울", "인천", "경기도"];

    /// <summary>시·도의 구·군 목록 (예 : "종로구", "고양시 덕양구").</summary>
    public static async Task<IReadOnlyList<string>> FetchGugunAsync(HttpClient http, string sido, CancellationToken ct = default)
    {
        using var body = new FormUrlEncodedContent(new Dictionary<string, string> { ["Sido"] = sido, ["selName"] = "storeLayGu" });
        using var res = await http.PostAsync(GugunUrl, body, ct).ConfigureAwait(false);
        res.EnsureSuccessStatusCode();
        var html = await res.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        return ParseGugun(html);
    }

    /// <summary>
    /// 서울·인천·경기 모든 구·군의 점포 좌표를 차례로 받는다(약 80번 요청, 요청 사이 0.3초 쉼). 지역마다 한 번 더 해 보고,
    /// 그래도 안 된 지역은 Failed에 남긴다. 구·군 목록을 하나도 못 받으면 예외.
    /// </summary>
    public static async Task<(IReadOnlyList<SevenMapBranch> Branches, IReadOnlyList<string> Failed, int Regions)> FetchCapitalMapAsync(
        IProgress<string>? progress = null, CancellationToken ct = default)
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0");
        var regions = new List<(string Sido, string Gu)>();
        foreach (var sido in CapitalSido)
        {
            progress?.Report($"{sido} 구·시 목록 받는 중");
            var gus = await Retry(() => FetchGugunAsync(http, sido, ct), ct).ConfigureAwait(false);
            regions.AddRange(gus.Select(g => (sido, g)));
        }
        if (regions.Count == 0) throw new InvalidOperationException("세븐일레븐 홈페이지에서 구·시 목록을 받지 못했어요. 홈페이지 모양이 바뀌었을 수 있어요.");

        var all = new List<SevenMapBranch>();
        var seen = new HashSet<(string, string)>();
        var failed = new List<string>();
        for (int i = 0; i < regions.Count; i++)
        {
            var (sido, gu) = regions[i];
            progress?.Report($"{i + 1}/{regions.Count} {sido} {gu}");
            try
            {
                var list = await Retry(() => FetchRegionAsync(http, sido, gu, ct), ct).ConfigureAwait(false);
                foreach (var b in list) if (seen.Add((b.Name, b.Address))) all.Add(b);
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested)
            {
                failed.Add($"{sido} {gu}");
            }
            await Task.Delay(300, ct).ConfigureAwait(false);
        }
        return (all, failed, regions.Count);
    }

    private static async Task<T> Retry<T>(Func<Task<T>> f, CancellationToken ct)
    {
        try { return await f().ConfigureAwait(false); }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested)
        {
            await Task.Delay(1500, ct).ConfigureAwait(false);
            return await f().ConfigureAwait(false);
        }
    }

    public static IReadOnlyList<string> ParseGugun(string html) =>
        OptionRegex().Matches(html).Select(m => WebUtility.HtmlDecode(m.Groups[1].Value).Trim()).Where(v => v.Length > 0).Distinct().ToList();

    /// <summary>시·도 + 구·군의 점포 (이름·주소·좌표). 검색어(우리 매장 이름)는 보내지 않는다.</summary>
    public static async Task<IReadOnlyList<SevenMapBranch>> FetchRegionAsync(HttpClient http, string sido, string gugun, CancellationToken ct = default)
    {
        using var body = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["storeLaySido"] = sido, ["storeLayGu"] = gugun, ["hiddentext"] = "none",
        });
        using var res = await http.PostAsync(MapUrl, body, ct).ConfigureAwait(false);
        res.EnsureSuccessStatusCode();
        var html = await res.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        return ParseMap(html);
    }

    /// <summary>
    /// 지도 점포찾기 목록을 읽는다 : markerClick(번호, 위도, 경도) 다음의 첫 칸 = 지점 이름(아이콘·주석 빼고), 둘째 칸 = 주소.
    /// 한국 밖 좌표는 버린다. 같은 이름·주소가 겹치면 하나만.
    /// </summary>
    public static IReadOnlyList<SevenMapBranch> ParseMap(string html)
    {
        var list = new List<SevenMapBranch>();
        var seen = new HashSet<(string, string)>();
        var inv = System.Globalization.CultureInfo.InvariantCulture;
        foreach (Match m in MapRowRegex().Matches(html))
        {
            if (!double.TryParse(m.Groups[1].Value, System.Globalization.NumberStyles.Float, inv, out var lat) ||
                !double.TryParse(m.Groups[2].Value, System.Globalization.NumberStyles.Float, inv, out var lng))
                continue;
            if (lat is < 33 or > 39 || lng is < 124 or > 132) continue;
            var name = Clean(CommentRegex().Replace(m.Groups[3].Value, " "));
            var addr = Clean(CommentRegex().Replace(m.Groups[4].Value, " "));
            if (name.Length == 0) continue;
            if (seen.Add((name, addr))) list.Add(new SevenMapBranch(name, addr, lat, lng));
        }
        return list;
    }

    [GeneratedRegex(@"markerClick\(\s*\d+\s*,\s*([0-9.]+)\s*,\s*([0-9.]+)\s*\)[^>]*>\s*<span>(.*?)</span>\s*<span>(.*?)</span>", RegexOptions.Singleline)]
    private static partial Regex MapRowRegex();

    [GeneratedRegex(@"<!--.*?-->", RegexOptions.Singleline)]
    private static partial Regex CommentRegex();

    [GeneratedRegex(@"<option\s+value=""([^""]*)""")]
    private static partial Regex OptionRegex();

    private static string Clean(string s) => SpaceRegex().Replace(WebUtility.HtmlDecode(TagRegex().Replace(s, " ")), " ").Trim();

    [GeneratedRegex(@"<tr>\s*<td>(.*?)</td>\s*<td class=""alL"">(.*?)</td>", RegexOptions.Singleline)]
    private static partial Regex RowRegex();

    [GeneratedRegex(@"<br\s*/?>", RegexOptions.IgnoreCase)]
    private static partial Regex BrRegex();

    [GeneratedRegex(@"<[^>]+>")]
    private static partial Regex TagRegex();

    [GeneratedRegex(@"\s+")]
    private static partial Regex SpaceRegex();
}
