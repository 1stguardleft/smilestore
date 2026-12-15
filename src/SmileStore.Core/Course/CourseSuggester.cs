using System.Text.RegularExpressions;
using SmileStore.Core.Firebird;

namespace SmileStore.Core.Course;

/// <summary>
/// 처음 코스 등록용 자동 제안 (requirement 8.3, plan 6.3). 최근 판매 전표로 배송기사 × 요일별 매장과 순서를 만든다.
/// 제안만 하며 저장은 사용자가 확인한 뒤 화면에서 한다.
/// </summary>
public static class CourseSuggester
{
    /// <summary>이 횟수 이상 배송한 요일은 그 매장의 배송 요일로 본다.</summary>
    public const int MinVisitsPerDay = 2;

    /// <summary>담당 기사가 없는(또는 판매박사 직원 목록에 없는 이름인) 매장을 모을 코스 기사 이름.</summary>
    public static string NoDriver => PanDriver.None.Name;

    /// <summary>
    /// 코스 제안. 대상은 지금 세븐일레븐 구분인 매장, 기사는 지금 판매박사 거래처의 담당 기사.
    /// 기사는 담당 이름을 직원(drivers) 이름으로 직원번호로 바꿔 묶는다. 직원 목록에 없는 이름이면 "(담당 없음)"(번호 0).
    /// <list type="bullet">
    /// <item>배송 요일 : 그 요일에 MinVisitsPerDay번 이상 배송했거나, 그 매장이 가장 많이 배송된 요일</item>
    /// <item>순서 : 날짜마다 전표 번호 순(입력 순서). 기준 날짜와 반대 방향으로 입력된 날은 뒤집어 맞춘 뒤
    ///       상대 순위(0~1)의 평균으로 정렬. 반대 방향 날이 더 많으면 결과를 뒤집는다(다수 방향 = 배송 순서)</item>
    /// </list>
    /// </summary>
    public static IReadOnlyList<CourseEntry> Suggest(IReadOnlyList<PanStore> stores, IReadOnlyList<DeliverySlip> slips,
                                                     IReadOnlyList<PanDriver> drivers)
    {
        var seven = stores.Where(s => s.IsCourseTarget).ToDictionary(s => s.Id);   // 세븐·개인편의점 (2026-12-15)
        var ids = DriverMap.Build(drivers);
        var names = drivers.GroupBy(d => d.Id).ToDictionary(g => g.Key, g => g.First().Name);

        // 매장 × 날짜 = 그날 첫 전표 번호 (같은 날 전표가 여러 장이면 처음 입력한 것)
        var visits = slips.Where(s => seven.ContainsKey(s.StoreId))
                          .GroupBy(s => (s.StoreId, s.Date))
                          .Select(g => (g.Key.StoreId, g.Key.Date, SlipNo: g.Min(x => x.SlipNo),
                                        Driver: g.OrderBy(x => x.SlipNo).First().Driver))
                          .ToList();

        // 매장별 배송 요일
        var courseStores = new Dictionary<(long Driver, DayOfWeek Day), HashSet<long>>();
        foreach (var g in visits.GroupBy(v => v.StoreId))
        {
            var store = seven[g.Key];
            var driverName = store.Driver.Length > 0 ? store.Driver
                : g.Select(v => v.Driver).Where(d => d.Length > 0).GroupBy(d => d)
                   .OrderByDescending(x => x.Count()).Select(x => x.Key).FirstOrDefault() ?? "";
            var driver = ids.TryGetValue(driverName.Trim(), out var did) ? did : PanDriver.None.Id;
            var perDay = g.GroupBy(v => v.Date.DayOfWeek).ToDictionary(x => x.Key, x => x.Count());
            int max = perDay.Values.Max();
            foreach (var (day, cnt) in perDay)
            {
                if (cnt < MinVisitsPerDay && cnt < max) continue;
                var key = (driver, day);
                if (!courseStores.TryGetValue(key, out var set)) courseStores[key] = set = [];
                set.Add(g.Key);
            }
        }

        var visitByDate = visits.ToLookup(v => v.Date);
        var result = new List<CourseEntry>();
        foreach (var ((driver, day), set) in courseStores)
        {
            // 그 요일 날짜마다 코스 매장의 입력 순서
            var sequences = visits.Where(v => v.Date.DayOfWeek == day && set.Contains(v.StoreId))
                                  .Select(v => v.Date).Distinct().OrderBy(d => d)
                                  .Select(d => visitByDate[d].Where(v => set.Contains(v.StoreId))
                                                             .OrderBy(v => v.SlipNo).Select(v => v.StoreId).ToList())
                                  .ToList();
            var order = OrderStores(sequences, id => seven[id].Name);
            result.Add(new CourseEntry(driver, names.GetValueOrDefault(driver, NoDriver), day, order));
        }
        return result.OrderBy(c => c.Driver, StringComparer.CurrentCulture)
                     .ThenBy(c => Array.IndexOf(DayText.Week, c.Day))
                     .ToList();
    }

    /// <summary>날짜별 방문 순서 여러 개를 하나의 순서로 합친다 (방향 맞추기 + 상대 순위 평균).</summary>
    public static IReadOnlyList<long> OrderStores(IReadOnlyList<IReadOnlyList<long>> sequences, Func<long, string> nameOf)
    {
        var all = sequences.SelectMany(s => s).Distinct().ToList();
        if (sequences.Count == 0) return all;

        // 기준 = 매장이 가장 많은 날 (같으면 최근 날)
        var reference = sequences.Select((s, i) => (s, i)).OrderByDescending(x => x.s.Count).ThenByDescending(x => x.i).First().s;
        var refPos = reference.Select((id, i) => (id, i)).ToDictionary(x => x.id, x => x.i);

        var sum = new Dictionary<long, double>();
        var cnt = new Dictionary<long, int>();
        int agree = 0, disagree = 0;
        foreach (var seq in sequences)
        {
            if (seq.Count == 0) continue;
            var s = seq;
            int dir = Direction(s, refPos);
            if (dir < 0) { s = s.Reverse().ToList(); disagree++; }
            else if (dir > 0) agree++;
            for (int i = 0; i < s.Count; i++)
            {
                double rank = s.Count == 1 ? 0.5 : (double)i / (s.Count - 1);
                sum[s[i]] = sum.GetValueOrDefault(s[i]) + rank;
                cnt[s[i]] = cnt.GetValueOrDefault(s[i]) + 1;
            }
        }

        var ordered = all.OrderBy(id => sum[id] / cnt[id]).ThenBy(nameOf, StringComparer.CurrentCulture).ToList();
        // 기준 날이 소수 방향(끝 매장부터 입력한 주)이면 전체를 다수 방향으로 되돌린다
        if (disagree > agree) ordered.Reverse();
        return ordered;
    }

    /// <summary>기준 순서와 같은 방향이면 +, 반대면 -, 판단 못 하면 0 (공통 매장 쌍의 순서 일치 수 차이).</summary>
    private static int Direction(IReadOnlyList<long> seq, Dictionary<long, int> refPos)
    {
        var pos = seq.Where(refPos.ContainsKey).Select(id => refPos[id]).ToList();
        int score = 0;
        for (int i = 0; i < pos.Count; i++)
            for (int j = i + 1; j < pos.Count; j++)
                score += Math.Sign(pos[j] - pos[i]);
        return Math.Sign(score);
    }

    // ---- 품목 ----

    private static readonly Regex Wrapped = new(@"^.*_\s*\d+\s*\((?<n>.+)\)\s*$", RegexOptions.Compiled);

    /// <summary>판매박사 품목명을 발주서용 짧은 이름으로 (예 : "야채/과일_10(방울토마토)" → "방울토마토").</summary>
    public static string ShortItemName(string panName)
    {
        var s = panName.Trim();
        var m = Wrapped.Match(s);
        return m.Success ? m.Groups["n"].Value.Trim() : s;
    }

    /// <summary>
    /// 품목 제안 : 최근 판매 품목을 판매 줄 수 많은 순으로. 짧은 이름이 같으면 줄 수 많은 쪽 하나만.
    /// 판매 줄 수가 가장 많은 품목의 1% 미만인 품목은 "사용 안 함"으로 둔다.
    /// </summary>
    public static IReadOnlyList<OrderItem> SuggestItems(IReadOnlyList<PanItem> items)
    {
        if (items.Count == 0) return [];
        int max = items.Max(i => i.LineCount);
        return items.OrderByDescending(i => i.LineCount)
                    .GroupBy(i => ShortItemName(i.Name))
                    .Select(g => g.First())
                    .Select(i => new OrderItem(ShortItemName(i.Name), i.LineCount * 100 >= max, i.Id))
                    .ToList();
    }

    /// <summary>
    /// 판매박사 상품 목록(JAEPUM)으로 품목 만들기 (2026-12-13 사용자 요청).
    /// 후보 = 상품 목록에 있는 상품 중 최근 판매가 있거나 품목코드(세븐 바코드)가 있는 것. 최근 판매 줄 수 많은 순, 같으면 이름 순.
    /// 짧은 이름이 같으면 앞의 것 하나만. '쓰기'는 최근 판매가 가장 많은 상품의 1% 이상 팔린 것만 켬(나머지는 꺼 둔 채 목록에 남김).
    /// </summary>
    public static IReadOnlyList<OrderItem> SuggestItemsFromProducts(IReadOnlyList<PanProduct> products)
    {
        var cand = products.Where(p => p.InMaster && p.Name.Trim().Length > 0 && (p.RecentLines > 0 || p.Barcode is not null)).ToList();
        if (cand.Count == 0) return [];
        int max = Math.Max(1, cand.Max(p => p.RecentLines));
        return cand.OrderByDescending(p => p.RecentLines).ThenBy(p => p.Name, StringComparer.CurrentCulture)
                   .GroupBy(p => ShortItemName(p.Name))
                   .Select(g => g.First())
                   .Select(p => new OrderItem(ShortItemName(p.Name), p.RecentLines > 0 && p.RecentLines * 100 >= max, p.Id))
                   .ToList();
    }
}
