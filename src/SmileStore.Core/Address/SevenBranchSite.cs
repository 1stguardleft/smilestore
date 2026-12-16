using System.Net;
using System.Text.RegularExpressions;

namespace SmileStore.Core.Address;

/// <summary>세븐일레븐 홈페이지 지점찾기의 지점 1곳 (이름·주소).</summary>
public sealed record SevenBranch(string Name, string Address);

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
