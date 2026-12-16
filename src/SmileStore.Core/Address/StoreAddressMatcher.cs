using System.Text.RegularExpressions;
using SmileStore.Core.Course;
using SmileStore.Core.Firebird;

namespace SmileStore.Core.Address;

/// <summary>매장 1곳의 짝짓기 결과.</summary>
public enum StoreAddressStatus
{
    /// <summary>홈페이지 주소와 지금 판매박사 주소가 같음 (넣을 것 없음)</summary>
    Same,
    /// <summary>바꿀 주소 있음 (지금 주소가 비었거나 같은 곳으로 보임)</summary>
    Change,
    /// <summary>바꿀 주소가 있지만 지금 주소와 동·도로 이름이 하나도 안 겹침 → 다른 매장과 짝지어졌을 수 있음</summary>
    Check,
    /// <summary>같은 이름의 지점이 여러 곳 → 사용자가 고름</summary>
    Many,
    /// <summary>홈페이지에서 못 찾음</summary>
    NotFound,
}

/// <summary>
/// 매장 1곳 : 판매박사 거래처 + 짝지은 홈페이지 지점(들). Candidates가 1곳이면 Pick = 그 지점.
/// </summary>
public sealed record StoreAddressRow(PanStore Store, StoreAddressStatus Status, IReadOnlyList<SevenBranch> Candidates)
{
    public SevenBranch? Pick => Candidates.Count == 1 ? Candidates[0] : null;
}

/// <summary>
/// 판매박사 세븐 매장 ↔ 세븐 홈페이지 지점을 이름으로 짝짓는다 (2026-12-16, 홈페이지 목록엔 점포코드가 없음).
/// 이름은 점포코드를 뺀 이름(PanStore.Name)에서 "New Wave"·"N/W"·괄호·띄어쓰기를 빼고 비교한다.
/// 2026-12-16 복사본 시험 : 세븐 176곳 중 170곳이 1곳과 짝지어지고, 주소가 있던 곳은 모두 같은 매장이었음.
/// </summary>
public static partial class StoreAddressMatcher
{
    /// <summary>판매박사 주소 칸(ADDR1·ADDR2) 길이(CP949 바이트).</summary>
    public const int AddrBytes = 100;

    public static IReadOnlyList<StoreAddressRow> Match(IEnumerable<PanStore> stores, IReadOnlyList<SevenBranch> branches)
    {
        var index = branches.GroupBy(b => NormName(b.Name)).ToDictionary(g => g.Key, g => (IReadOnlyList<SevenBranch>)g.ToList());
        var rows = new List<StoreAddressRow>();
        foreach (var s in stores)
        {
            var key = NormName(s.Name);
            if (!index.TryGetValue(key, out var c) && !key.EndsWith('점')) index.TryGetValue(key + "점", out c);
            c ??= [];
            // 같은 이름이 여러 곳이면 이름(띄어쓰기만 뺌)이 정확히 같은 지점이 1곳일 때 그 지점으로 (2026-12-16 사용자 요청,
            // 예 : 판매박사 "New Wave 종각점" ↔ 홈페이지 "종각점" / "New Wave 종각점")
            if (c.Count > 1)
            {
                var exact = c.Where(b => Plain(b.Name) == Plain(s.Name)).ToList();
                if (exact.Count == 1) c = exact;
            }
            rows.Add(new StoreAddressRow(s, Status(s, c), c));
        }
        return rows;
    }

    private static string Plain(string name) => SpaceRegex().Replace(name, "").ToLowerInvariant();

    /// <summary>주소 한 줄이 판매박사 두 칸(각 100바이트)에 다 들어가는지.</summary>
    public static bool Fits(string address)
    {
        var a = SpaceRegex().Replace(address, " ").Trim();
        var (a1, a2) = Split(a);
        return $"{a1} {a2}".Trim().Replace(" ", "") == a.Replace(" ", "");
    }

    /// <summary>
    /// 매장 주소를 이 주소로 바꿀 때 넣을 내용 (매장 주소 화면, 2026-12-16). 두 칸으로 나누고, 지금 주소와 같거나 비었으면 null.
    /// </summary>
    public static PanAddressChange? ToChange(PanStore store, string address, string source)
    {
        var a = SpaceRegex().Replace(address, " ").Trim();
        if (a.Length == 0) return null;
        var (a1, a2) = Split(a);
        if (Same(store.Addr1, a1) && Same(store.Addr2, a2)) return null;
        return new PanAddressChange(store.Id, store.FullName, store.Addr1, store.Addr2, a1, a2, source);
    }

    /// <summary>
    /// 홈페이지 지점 찾기 (매장 주소 화면의 직접 고치기 창) : 이름(NormName)이나 주소(띄어쓰기 뺌)에 찾는 말이 들어 있는 지점.
    /// 이름이 찾는 말로 시작하는 곳 → 이름에 들어 있는 곳 → 주소에 들어 있는 곳 순, 많아도 max곳.
    /// </summary>
    public static IReadOnlyList<SevenBranch> Search(IReadOnlyList<SevenBranch> branches, string query, int max = 300)
    {
        var q = NormName(query);
        var qa = query.Replace(" ", "");
        if (q.Length == 0 && qa.Length == 0) return [];
        return branches
            .Select(b => (b, n: NormName(b.Name)))
            .Select(x => (x.b, rank: q.Length > 0 && x.n.StartsWith(q, StringComparison.Ordinal) ? 0
                                   : q.Length > 0 && x.n.Contains(q, StringComparison.Ordinal) ? 1
                                   : qa.Length > 0 && x.b.Address.Replace(" ", "").Contains(qa, StringComparison.OrdinalIgnoreCase) ? 2 : 3))
            .Where(x => x.rank < 3)
            .OrderBy(x => x.rank).ThenBy(x => x.b.Name, StringComparer.CurrentCulture)
            .Take(max).Select(x => x.b).ToList();
    }

    /// <summary>후보를 하나 고른 뒤의 상태 (여러 곳 중 사용자가 고를 때).</summary>
    public static StoreAddressStatus StatusFor(PanStore store, SevenBranch pick) => Status(store, [pick]);

    private static StoreAddressStatus Status(PanStore s, IReadOnlyList<SevenBranch> c)
    {
        if (c.Count == 0) return StoreAddressStatus.NotFound;
        if (c.Count > 1) return StoreAddressStatus.Many;
        var (a1, a2) = Split(c[0].Address);
        if (Same(s.Addr1, a1) && Same(s.Addr2, a2)) return StoreAddressStatus.Same;
        return LooksDifferent(s.Address, c[0].Address) ? StoreAddressStatus.Check : StoreAddressStatus.Change;
    }

    private static bool Same(string a, string b) => SpaceRegex().Replace(a, " ").Trim() == SpaceRegex().Replace(b, " ").Trim();

    /// <summary>
    /// 지금 주소가 있고, 지금 주소와 새 주소의 동·도로·구 이름(숫자 뺀 앞부분)이 서로 하나도 안 들어 있으면 true.
    /// 예 : "남현동 1061-2" ↔ "관악구 남현1길 66" → "남현"이 겹쳐 false. 지금 주소에 동·도로 이름이 없으면(건물 이름만 등) false.
    /// </summary>
    public static bool LooksDifferent(string oldAddress, string newAddress)
    {
        var o = oldAddress.Replace(" ", "");
        var n = newAddress.Replace(" ", "");
        if (o.Length == 0) return false;
        var os = Stems(oldAddress);   // 이름 찾기는 띄어쓰기가 있는 채로, 들어 있는지는 띄어쓰기 없이
        if (os.Count == 0) return false;
        var ns = Stems(newAddress);
        return !os.Any(n.Contains) && !ns.Any(o.Contains);
    }

    private static List<string> Stems(string s) =>
        StemRegex().Matches(s).Select(m => m.Groups[1].Value).Where(x => x.Length >= 2).Distinct().ToList();

    /// <summary>비교용 이름 : 소문자, "New Wave"·"N/W"·"세븐일레븐"·앞머리 "1109미)" 빼고, 기호·띄어쓰기 뺌.</summary>
    public static string NormName(string name)
    {
        var s = name.ToLowerInvariant();
        s = BrandRegex().Replace(s, "");
        s = PrefixRegex().Replace(s, "");
        s = SymbolRegex().Replace(s, "");
        return s;
    }

    /// <summary>
    /// 홈페이지 주소를 판매박사 두 칸(각 100바이트)에 나눈다. 100바이트 안이면 주소1에 다 넣고 주소2는 비움.
    /// 넘으면 100바이트 안의 마지막 띄어쓰기에서 나눠 나머지를 주소2에 넣는다(홈페이지 주소 중 넘는 곳은 1만여 곳 중 5곳).
    /// </summary>
    public static (string Addr1, string Addr2) Split(string address)
    {
        var a = SpaceRegex().Replace(address, " ").Trim();
        if (KoreanText.ByteCount(a) <= AddrBytes) return (a, "");
        int cut = -1;
        for (int i = 0; i < a.Length; i++)
        {
            if (a[i] != ' ') continue;
            if (KoreanText.ByteCount(a[..i]) > AddrBytes) break;
            cut = i;
        }
        if (cut <= 0)
        {
            var head = FitBytes(a, AddrBytes);
            return (head, FitBytes(a[head.Length..].Trim(), AddrBytes));
        }
        return (a[..cut].Trim(), FitBytes(a[(cut + 1)..].Trim(), AddrBytes));
    }

    private static string FitBytes(string s, int max)
    {
        int n = s.Length;
        while (n > 0 && KoreanText.ByteCount(s[..n]) > max) n--;
        return s[..n];
    }

    [GeneratedRegex(@"new\s*wave|n/w|세븐일레븐|7-?eleven|7-11")]
    private static partial Regex BrandRegex();

    [GeneratedRegex(@"^\s*\d+[가-힣]?\)")]
    private static partial Regex PrefixRegex();

    [GeneratedRegex(@"[\s\(\)\[\]\-_.·/,&']")]
    private static partial Regex SymbolRegex();

    [GeneratedRegex(@"([가-힣]+?)\d*(?:동|로|길|구|가)(?![가-힣])")]
    private static partial Regex StemRegex();

    [GeneratedRegex(@"\s+")]
    private static partial Regex SpaceRegex();
}
