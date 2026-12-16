using System.Text.RegularExpressions;
using SmileStore.Core.Course;

namespace SmileStore.Core.Address;

/// <summary>매장 1곳의 좌표 짝짓기 결과. Pick = 짝지은 지점(없으면 null), Candidates = 이름이 같은 지점 수.</summary>
public sealed record StoreCoordRow(PanStore Store, SevenMapBranch? Pick, int Candidates)
{
    /// <summary>어떻게 짝지었는지 / 왜 못 했는지 (화면·기록용).</summary>
    public string How { get; init; } = "";
}

/// <summary>
/// 판매박사 세븐 매장 ↔ 세븐 PC 홈페이지 지도 점포찾기 지점(좌표)을 짝짓는다 (2026-12-16 사용자 요청).
/// 1) 이름(StoreAddressMatcher.NormName)이 같은 지점 → 2) 여럿이면 이름이 띄어쓰기만 빼고 똑같은 곳 → 3) 그래도 여럿이면
/// 판매박사 주소와 같은 주소인 곳 → 4) 이름으로 못 찾으면 판매박사 주소와 주소가 같은 지점이 딱 1곳일 때 그곳.
/// </summary>
public static partial class StoreCoordMatcher
{
    public static IReadOnlyList<StoreCoordRow> Match(IEnumerable<PanStore> stores, IReadOnlyList<SevenMapBranch> branches)
    {
        var byName = branches.GroupBy(b => StoreAddressMatcher.NormName(b.Name)).ToDictionary(g => g.Key, g => g.ToList());
        var byAddr = branches.Where(b => NormAddr(b.Address).Length >= 6).GroupBy(b => NormAddr(b.Address)).ToDictionary(g => g.Key, g => g.ToList());
        var rows = new List<StoreCoordRow>();
        foreach (var s in stores)
        {
            var key = StoreAddressMatcher.NormName(s.Name);
            if (!byName.TryGetValue(key, out var c) && !key.EndsWith('점')) byName.TryGetValue(key + "점", out c);
            c ??= [];
            int n = c.Count;
            if (c.Count > 1)
            {
                var exact = c.Where(b => Plain(b.Name) == Plain(s.Name)).ToList();
                if (exact.Count >= 1) c = exact;
            }
            if (c.Count > 1 && s.Address.Length > 0)
            {
                var sameAddr = c.Where(b => SameAddress(b.Address, s.Address)).ToList();
                if (sameAddr.Count == 1) { rows.Add(new StoreCoordRow(s, sameAddr[0], n) { How = "이름·주소" }); continue; }
            }
            if (c.Count == 1) { rows.Add(new StoreCoordRow(s, c[0], n) { How = "이름" }); continue; }
            if (c.Count > 1) { rows.Add(new StoreCoordRow(s, null, n) { How = $"같은 이름 {c.Count}곳" }); continue; }

            // 이름으로 못 찾음 : 주소가 같은 지점이 딱 1곳이면 그곳
            if (s.Address.Length > 0)
            {
                var na = NormAddr(s.Address);
                var hit = byAddr.TryGetValue(na, out var exactAddr) ? exactAddr
                        : na.Length >= 10 ? branches.Where(b => SameAddress(b.Address, s.Address)).ToList() : [];
                if (hit.Count == 1) { rows.Add(new StoreCoordRow(s, hit[0], 0) { How = "주소" }); continue; }
            }
            rows.Add(new StoreCoordRow(s, null, 0) { How = "홈페이지에 없음" });
        }
        return rows;
    }

    /// <summary>
    /// 주소가 같은 곳인지 : 시·도 이름(서울특별시/서울, 경기도/경기 …)·띄어쓰기·쉼표를 맞춘 뒤 같거나,
    /// 한쪽이 다른 쪽으로 시작(뒤에 층·호만 더 붙음)하고 짧은 쪽이 10자 이상.
    /// </summary>
    public static bool SameAddress(string a, string b)
    {
        var x = NormAddr(a);
        var y = NormAddr(b);
        if (x.Length == 0 || y.Length == 0) return false;
        if (x == y) return true;
        var (s, l) = x.Length <= y.Length ? (x, y) : (y, x);
        return s.Length >= 10 && l.StartsWith(s, StringComparison.Ordinal);
    }

    public static string NormAddr(string address)
    {
        var a = address.Trim();
        a = SidoRegex().Replace(a, m => m.Groups[1].Value switch
        {
            "서울특별시" or "서울시" => "서울",
            "인천광역시" or "인천시" => "인천",
            "경기도" => "경기",
            var v => v,
        });
        return NoiseRegex().Replace(a, "");
    }

    private static string Plain(string name) => NoiseRegex().Replace(name, "").ToLowerInvariant();

    [GeneratedRegex(@"^(서울특별시|서울시|인천광역시|인천시|경기도)")]
    private static partial Regex SidoRegex();

    [GeneratedRegex(@"[\s,]")]
    private static partial Regex NoiseRegex();
}
