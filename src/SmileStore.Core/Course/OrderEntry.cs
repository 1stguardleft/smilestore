using SmileStore.Core.Storage;

namespace SmileStore.Core.Course;

/// <summary>
/// 발주서 작성 화면에서 채우는 한 칸 (배송 날짜 × 코스 기사 × 매장 × 품목, requirement 8.6).
/// 수량이 비어 있으면 null.
/// </summary>
/// <param name="OutAuto">출고를 [출고 채우기]로 자동으로 채운 뒤 사람이 고치지 않았는지</param>
public sealed record OrderEntryCell(int? Stock, int? Out, bool OutAuto, int? Return)
{
    /// <summary>재고를 파트너포탈 재고 현황으로 자동으로 채운 뒤 사람이 고치지 않았는지 (2026-12-11).</summary>
    public bool StockAuto { get; init; }

    public static readonly OrderEntryCell Empty = new(null, null, false, null);
    public bool IsEmpty => Stock is null && Out is null && Return is null;
}

/// <summary>코스 1개 × 날짜의 작성 내용 : (매장, 품목 이름) → 칸, 매장 → 메모.</summary>
public sealed class OrderEntrySheet
{
    public Dictionary<(long StoreId, string Item), OrderEntryCell> Cells { get; } = new();
    public Dictionary<long, string> Memos { get; } = new();

    public OrderEntryCell Get(long storeId, string item) => Cells.GetValueOrDefault((storeId, item), OrderEntryCell.Empty);

    public void Set(long storeId, string item, OrderEntryCell cell)
    {
        if (cell.IsEmpty) Cells.Remove((storeId, item));
        else Cells[(storeId, item)] = cell;
    }

    public string Memo(long storeId) => Memos.GetValueOrDefault(storeId, "");

    /// <summary>재고를 하나라도 적은 매장인지.</summary>
    public bool HasStock(long storeId) => Cells.Any(kv => kv.Key.StoreId == storeId && kv.Value.Stock is not null);

    public bool HasOut(long storeId) => Cells.Any(kv => kv.Key.StoreId == storeId && kv.Value.Out is not null);

    public bool HasReturn(long storeId) => Cells.Any(kv => kv.Key.StoreId == storeId && kv.Value.Return is > 0);
}

/// <summary>긴급 발주로 그 날짜에만 더한 매장 1곳. AfterId = 바로 앞 매장(0 = 맨 앞, null = 맨 뒤). 2026-12-16.</summary>
public sealed record ExtraStore(long StoreId, long? AfterId);

/// <summary>발주서 작성 상태 (발주서 출력 코스 목록, 2026-12-16 사용자 요청).</summary>
public enum OrderFillState
{
    /// <summary>재고·반품·출고 칸에 아무것도 적지 않음.</summary>
    Empty,
    /// <summary>적었지만 출고가 모두 0(또는 빈칸).</summary>
    AllZero,
    /// <summary>출고가 1개 이상 있음.</summary>
    Written,
}

/// <summary>코스 하나의 작성 상태. OutStores = 출고가 있는 매장 수, Stores = 매장 수, Cells = 숫자를 적은 칸 수.</summary>
public sealed record OrderFillProgress(OrderFillState State, int OutStores, int Stores, int Cells)
{
    /// <summary>코스 하나 : 쓰는 품목(items)만, 코스 매장(storeIds)만 본다. entry가 없으면 작성 안 함.</summary>
    public static OrderFillProgress Of(OrderEntrySheet? entry, IReadOnlyList<long> storeIds, IReadOnlyList<string> items)
    {
        int cells = 0, outStores = 0;
        foreach (var id in storeIds)
        {
            bool hasOut = false;
            foreach (var it in items)
            {
                var c = entry?.Get(id, it) ?? OrderEntryCell.Empty;
                if (c.Stock is not null || c.Out is not null || c.Return is not null) cells++;
                if (c.Out is > 0) hasOut = true;
            }
            if (hasOut) outStores++;
        }
        var state = outStores > 0 ? OrderFillState.Written : cells > 0 ? OrderFillState.AllZero : OrderFillState.Empty;
        return new(state, outStores, storeIds.Count, cells);
    }
}

/// <summary>긴급 발주로 그 날짜에만 더한 매장 (requirement 8.6, 2026-12-16).</summary>
public static class OrderExtra
{
    /// <summary>
    /// 코스 매장 사이에 더한 매장을 넣은 코스. 목록 순서대로 바로 앞 매장 뒤에 넣는다
    /// (앞 매장이 코스에서 빠졌으면 맨 뒤). 이미 코스에 있는 매장은 다시 넣지 않는다.
    /// </summary>
    public static CourseEntry Apply(CourseEntry course, IReadOnlyList<ExtraStore>? extras)
    {
        if (extras is null || extras.Count == 0) return course;
        var list = course.StoreIds.ToList();
        foreach (var e in extras)
        {
            if (list.Contains(e.StoreId)) continue;
            int at = e.AfterId switch
            {
                null => list.Count,
                0 => 0,
                long a => list.IndexOf(a) is var i and >= 0 ? i + 1 : list.Count,
            };
            list.Insert(at, e.StoreId);
        }
        return course with { StoreIds = list };
    }

    /// <summary>그 날짜 코스들에 더한 매장을 넣는다 (extras = 기사 직원번호 → 매장들).</summary>
    public static List<CourseEntry> Apply(IEnumerable<CourseEntry> courses, IReadOnlyDictionary<long, List<ExtraStore>> extras) =>
        courses.Select(c => Apply(c, extras.GetValueOrDefault(c.DriverId))).ToList();

    /// <summary>발주서의 지금 순서(full)에서 긴급 매장마다 바로 앞 매장을 다시 정한다(순서대로).</summary>
    public static List<ExtraStore> Positions(IReadOnlyList<long> full, ICollection<long> extraIds) =>
        full.Select((id, i) => (id, i))
            .Where(x => extraIds.Contains(x.id))
            .Select(x => new ExtraStore(x.id, x.i == 0 ? 0 : full[x.i - 1]))
            .ToList();

    /// <summary>매장 하나를 step(−1 = 앞으로, +1 = 뒤로)만큼 옮긴 순서. 끝을 넘으면 그대로.</summary>
    public static List<long> Move(IReadOnlyList<long> full, long storeId, int step)
    {
        var list = full.ToList();
        int i = list.IndexOf(storeId), j = i + step;
        if (i < 0 || j < 0 || j >= list.Count) return list;
        (list[i], list[j]) = (list[j], list[i]);
        return list;
    }
}

/// <summary>발주서 작성 규칙 (requirement 8.6).</summary>
public static class OrderFill
{
    /// <summary>
    /// 출고 자동 채우기의 기준 전표 : 매장마다 배송 날짜(date)보다 앞이면서 같은 요일인 가장 최근 날의 판매 전표들.
    /// 같은 요일 전표가 없는 매장은 빠진다. 결과 : 매장 → 전표 번호들.
    /// </summary>
    public static Dictionary<long, List<long>> LastSameWeekdaySlips(IEnumerable<DeliverySlip> slips, IEnumerable<long> storeIds, DateOnly date)
        => RecentSameWeekdaySlips(slips, storeIds, date, 1).ToDictionary(kv => kv.Key, kv => kv.Value[0].Slips);

    /// <summary>
    /// 매장마다 배송 날짜(date)보다 앞이면서 같은 요일인 배송 날짜를 최근 것부터 count개까지, 그날의 판매 전표들과 함께.
    /// [0] = 지난주(가장 최근), [1] = 전전주. 같은 요일 배송이 없는 매장은 빠진다.
    /// </summary>
    public static Dictionary<long, List<(DateOnly Date, List<long> Slips)>> RecentSameWeekdaySlips(
        IEnumerable<DeliverySlip> slips, IEnumerable<long> storeIds, DateOnly date, int count)
    {
        var want = storeIds.ToHashSet();
        var result = new Dictionary<long, List<(DateOnly, List<long>)>>();
        foreach (var g in slips.Where(s => want.Contains(s.StoreId) && s.Date < date && s.Date.DayOfWeek == date.DayOfWeek)
                               .GroupBy(s => s.StoreId))
        {
            result[g.Key] = g.GroupBy(s => s.Date).OrderByDescending(d => d.Key).Take(count)
                             .Select(d => (d.Key, d.Select(s => s.SlipNo).ToList())).ToList();
        }
        return result;
    }

    /// <summary>
    /// 긴급 매장의 출고 기준 전표 (2026-12-16 사용자 요청) : 긴급 날짜의 요일이 아니라 매장의 원래 코스 요일(homeDays)에서
    /// 배송 날짜(date) 앞 14일 안(= 지난주·지지난주)의 배송 날짜를 최근 것부터 2개까지, 그날의 판매 전표들과 함께.
    /// 어느 코스에도 없는 매장(homeDays에 없음)은 요일과 상관없이 14일 안의 배송으로 본다. 배송이 없는 매장은 빠진다.
    /// </summary>
    public static Dictionary<long, List<(DateOnly Date, List<long> Slips)>> RecentHomeWeekdaySlips(
        IEnumerable<DeliverySlip> slips, IEnumerable<long> storeIds, DateOnly date, IReadOnlyDictionary<long, HashSet<DayOfWeek>> homeDays)
    {
        var want = storeIds.ToHashSet();
        var from = date.AddDays(-14);
        var result = new Dictionary<long, List<(DateOnly, List<long>)>>();
        foreach (var g in slips.Where(s => want.Contains(s.StoreId) && s.Date < date && s.Date >= from).GroupBy(s => s.StoreId))
        {
            var days = homeDays.GetValueOrDefault(g.Key);
            var list = g.Where(s => days is null || days.Count == 0 || days.Contains(s.Date.DayOfWeek))
                        .GroupBy(s => s.Date).OrderByDescending(d => d.Key).Take(2)
                        .Select(d => (d.Key, d.Select(s => s.SlipNo).ToList())).ToList();
            if (list.Count > 0) result[g.Key] = list;
        }
        return result;
    }

    /// <summary>매장마다 원래 코스 요일들 (저장된 코스 전체에서).</summary>
    public static Dictionary<long, HashSet<DayOfWeek>> HomeDays(IEnumerable<CourseEntry> courses)
    {
        var map = new Dictionary<long, HashSet<DayOfWeek>>();
        foreach (var c in courses)
            foreach (var id in c.StoreIds)
                (map.TryGetValue(id, out var set) ? set : map[id] = new HashSet<DayOfWeek>()).Add(c.Day);
        return map;
    }

    /// <summary>
    /// 출고량 산정 : 목표재고 보충 방식 (2026-12-16, 사람이 적은 발주서를 분석해 바꿈. 그 전에는 최근 3주 판매량 평균).
    /// 매장 × 품목마다 매대에 채워 둘 목표재고(Max)를 두고, 오늘 재고와의 차이만큼 출고한다.
    /// <list type="bullet">
    /// <item>지난주 목표재고 = 지난주 재고 + 지난주 출고(판매박사 배송 수량)</item>
    /// <item>남은 양 = 오늘 재고 + 오늘 반품 (반품도 안 팔린 것)</item>
    /// <item>다 팔렸으면(남은 양 0) 목표를 올림 : 지난주 목표 + 지난주 목표 × 올림 %(반올림, 적어도 1개)</item>
    /// <item>남은 양이 지난주 목표의 기준 %를 넘으면 넘은 만큼 목표를 내림</item>
    /// <item>그 밖에는 지난주 목표 그대로. 목표는 최소 목표재고보다 작아지지 않음</item>
    /// <item>출고 = 목표 − 오늘 재고 (0 이하면 비움)</item>
    /// </list>
    /// 재고·반품 빈칸은 0으로 본다(2026-12-15 사용자 결정). 지난 같은 요일 배송이 없거나(지난주 출고 모름),
    /// 지난주 목표가 0이면(재고도 배송도 없음 : 매장이 다루지 않는 품목) 계산하지 않고 비운다.
    /// </summary>
    public static OutEstimate EstimateOut(int? stockNow, int? returnNow, OutHistory h, TargetRule rule)
    {
        if (h.Out1 is not { } out1) return new(null, OutBasis.None, 0);
        int prev = (h.Stock1 ?? 0) + out1;
        if (prev <= 0) return new(null, OutBasis.None, 0);
        int s0 = stockNow ?? 0, left = s0 + (returnNow ?? 0);

        decimal target;
        OutBasis basis;
        decimal limit = prev * rule.LeftPercent / 100m;
        if (left == 0)
        {
            target = prev + Math.Max(1, Math.Round(prev * rule.RaisePercent / 100m, MidpointRounding.AwayFromZero));
            basis = OutBasis.Raise;
        }
        else if (left > limit)
        {
            target = prev - (left - limit);
            basis = OutBasis.Lower;
        }
        else
        {
            target = prev;
            basis = OutBasis.Keep;
        }
        int t = (int)Math.Max(0, Math.Round(target, MidpointRounding.AwayFromZero));
        t = Math.Max(t, rule.MinTarget);
        int q = t - s0;
        return new(q > 0 ? q : null, basis, t);
    }

    /// <summary>설정에서 목표재고 조정 규칙을 읽는다 (없거나 잘못된 값이면 기본값).</summary>
    public static TargetRule ReadTargetRule(SettingsRepository s) => new(
        Math.Clamp(s.GetInt(SettingsRepository.KeyOrderRaisePct, 10), 0, 100),
        Math.Clamp(s.GetInt(SettingsRepository.KeyOrderLeftPct, 30), 0, 100),
        Math.Clamp(s.GetInt(SettingsRepository.KeyOrderSafetyStock, 0), 0, 999));

    /// <summary>
    /// 종이 메모 칸에 찍을 글 : 반품이 있으면 "반품 : 바나나 2, 방울 1"을 앞에, 매장 메모를 뒤에.
    /// </summary>
    public static string PrintMemo(IEnumerable<(string Item, int Qty)> returns, string memo)
    {
        var r = returns.Where(x => x.Qty > 0).Select(x => $"{x.Item} {x.Qty}").ToList();
        var parts = new List<string>();
        if (r.Count > 0) parts.Add("반품 : " + string.Join(", ", r));
        if (!string.IsNullOrWhiteSpace(memo)) parts.Add(memo.Trim());
        return string.Join(" / ", parts);
    }

    /// <summary>입력칸 글자 → 수량. 비우면 null(성공), 숫자가 아니거나 0~9999 밖이면 false.</summary>
    public static bool TryParseQty(string? text, out int? qty)
    {
        qty = null;
        var t = (text ?? "").Trim();
        if (t.Length == 0) return true;
        if (int.TryParse(t, out var n) && n >= 0 && n <= 9999) { qty = n; return true; }
        return false;
    }
}

/// <summary>
/// 출고량 산정에 쓰는 지난주(지난 같은 요일 배송일) 기록 (한 매장 × 품목). 모르면 null.
/// Out1 = 그날 판매박사 배송 수량(배송 전표가 없으면 null), Stock1 = 그날 발주서에 적은 재고.
/// </summary>
public sealed record OutHistory(int? Out1, int? Stock1);

/// <summary>
/// 목표재고 조정 규칙 (설정 '발주서', 2026-12-16). 기본값은 사람이 적은 3주치 발주서에 가장 잘 맞은 값.
/// RaisePercent = 다 팔렸을 때 목표를 올리는 %, LeftPercent = 많이 남았다고 보는 기준 %, MinTarget = 최소 목표재고.
/// </summary>
public sealed record TargetRule(int RaisePercent = 10, int LeftPercent = 30, int MinTarget = 0);

/// <summary>목표재고를 어떻게 정했는지.</summary>
public enum OutBasis
{
    /// <summary>지난 같은 요일 배송이 없거나 지난주 목표가 0이라 계산하지 않음.</summary>
    None,
    /// <summary>다 팔려서 목표를 올림.</summary>
    Raise,
    /// <summary>지난주 목표 그대로.</summary>
    Keep,
    /// <summary>많이 남아서 목표를 내림.</summary>
    Lower,
}

/// <summary>출고 계산 결과. Qty = 출고(0 이하면 null), Target = 이번 목표재고.</summary>
public sealed record OutEstimate(int? Qty, OutBasis Basis, int Target);
