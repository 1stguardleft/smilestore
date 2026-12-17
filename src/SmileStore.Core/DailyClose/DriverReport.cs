using SmileStore.Core.Course;
using SmileStore.Core.Reconcile;

namespace SmileStore.Core.DailyClose;

/// <summary>매장이 든 코스 1곳 : 기사 × 요일, 그 코스 안 순서(1부터).</summary>
public sealed record CourseSpot(string Driver, DayOfWeek Day, int Order);

/// <summary>보고서에 쓰는 매장 정보 : 판매박사 담당 기사, 발주서 연락처, 든 코스들.</summary>
public sealed record DriverStoreInfo(string Driver, string Contact, IReadOnlyList<CourseSpot> Courses);

/// <summary>앞뒤 날짜 표의 줄 표시 : 이 건 / 다른 확인할 건 / 맞은 건(일치·연결·처리함·0원).</summary>
public enum LedgerMark { This, Check, Ok }

/// <summary>앞뒤 날짜 표 한 줄 (판매박사 전표 쪽 또는 포탈 입고·반품 쪽). Note = 점주 수정·나눠 입력(포탈 쪽만).</summary>
public sealed record LedgerLine(DateOnly Date, TradeKind Kind, decimal Amount, LedgerMark Mark, string Match, string Note);

/// <summary>보고서 한 건 : 확인할 결과 줄 1개와 함께 보여 줄 정보.</summary>
/// <param name="Age">출고일(없으면 입고일)부터 오늘까지 날 수</param>
/// <param name="CourseText">"목요일 코스 7번째" / "월요일 3번째 · 목요일 7번째 코스" / "코스 없음"</param>
/// <param name="Lines">품목 표에 넣을 줄 (금액 불일치는 다른 품목만, 한쪽만 있는 건은 있는 쪽 품목 전부)</param>
/// <param name="SameCount">금액 불일치에서 수량이 같아 뺀 품목 수</param>
/// <param name="ItemCaption">품목 표 아래 한 줄 설명</param>
public sealed record DriverCase(ReconcileRow Row, int Age, string CourseText, string Contact,
                                IReadOnlyList<CloseDetailLine> Lines, int SameCount, string ItemCaption, bool SevItems, bool PanItems)
{
    public decimal Diff => (Row.SevAmount ?? 0) - (Row.PanAmount ?? 0);

    /// <summary>앞뒤 날짜 표 기간 (그 건 날짜 ± <see cref="DriverReport.LedgerDays"/>일).</summary>
    public DateOnly LedgerFrom { get; init; }
    public DateOnly LedgerTo { get; init; }

    /// <summary>그 매장의 기간 안 판매박사 전표(왼쪽 표) · 포탈 입고·반품(오른쪽 표). 입고·반품 모두, 맞은 건 포함.</summary>
    public IReadOnlyList<LedgerLine> PanLedger { get; init; } = [];
    public IReadOnlyList<LedgerLine> SevLedger { get; init; } = [];

    /// <summary>기간 끝이 마지막 정산 뒤면 "M/D 뒤는 아직 정산 전" (아니면 빈 값).</summary>
    public string LedgerNote { get; init; } = "";
}

/// <summary>기사 1명의 쪽.</summary>
/// <param name="Recent">출고한 지 얼마 안 돼 뺀 세븐 입고 없음 건 수</param>
public sealed record DriverPage(string Driver, IReadOnlyList<DriverCase> Cases, int Recent)
{
    public int StoreCount => Cases.Select(c => ReconcileRules.CodeKey(c.Row.StoreCode)).Distinct().Count();
    public decimal PanSum => Cases.Sum(c => c.Row.PanAmount ?? 0);
    public decimal SevSum => Cases.Sum(c => c.Row.SevAmount ?? 0);
    public decimal DiffSum => SevSum - PanSum;
}

/// <summary>기사별 보고서 전체.</summary>
public sealed record DriverReportData(DateOnly From, DateOnly To, DateTime PrintedAt, string? StoreFilter,
                                      IReadOnlyList<DriverPage> Pages, string? Warning)
{
    public int CaseCount => Pages.Sum(p => p.Cases.Count);
}

/// <summary>
/// 기사별 보고서 (2026-12-17 사용자 요청, requirement 5.7) : 일정산 결과·조회 화면에서 보고 있는 기간의
/// 확인할 건(확인 필요 중 처리 전)만 배송 기사별로 묶는다.
/// 기사 = 판매박사 매장 담당 → 없으면 그 요일 코스 기사 → 다른 요일 코스 기사 → '기사 모름'.
/// 출고한 지 RecentDays일이 안 된 세븐 입고 없음 건은 빼고 수만 센다(점주가 아직 입력하지 않았을 때가 많음).
/// </summary>
public static class DriverReport
{
    public const string UnknownDriver = "기사 모름";

    /// <summary>"내 확인건"(2026-12-17 사용자 요청) : 사무원이 직접 확인할 건을 모은 쪽. 기사 쪽들 뒤(기사 모름 뒤)에 따로.</summary>
    public const string MyDriver = "내 확인건";
    public const int RecentDays = 2;

    /// <summary>앞뒤 날짜 표 : 그 건 날짜 앞뒤 며칠 (2026-12-17 사용자 결정, 예 : 12/3 건 → 12/1 ~ 12/5).</summary>
    public const int LedgerDays = 2;

    /// <summary>보고서에 넣을 건 : 확인 필요이면서 처리 전(확인 완료·포탈에 넣음이 아님).</summary>
    public static bool IsPending(ReconcileRow r) =>
        r.Status.NeedsCheck() && !r.Confirmed && !(r.PortalInputAt is not null && r.Status == ReconcileStatus.세븐에없음);

    public static DateOnly DayOf(ReconcileRow r, DateOnly fallback) => r.PanDate ?? r.SevDate ?? fallback;

    /// <summary>판매박사 거래처 + 프로그램 코스 + 고친 연락처 → 점포코드(앞자리 0 뺀 키)별 매장 정보.</summary>
    public static Dictionary<string, DriverStoreInfo> StoreMap(IEnumerable<PanStore> stores, IEnumerable<CourseEntry> courses,
                                                               IReadOnlyDictionary<long, string> contacts)
    {
        var spots = new Dictionary<long, List<CourseSpot>>();
        foreach (var c in courses)
            for (int i = 0; i < c.StoreIds.Count; i++)
            {
                if (!spots.TryGetValue(c.StoreIds[i], out var list)) spots[c.StoreIds[i]] = list = [];
                list.Add(new CourseSpot(c.Driver, c.Day, i + 1));
            }
        var map = new Dictionary<string, DriverStoreInfo>();
        foreach (var s in stores)
        {
            var key = ReconcileRules.CodeKey(s.Code);
            if (key.Length == 0) continue;
            var info = new DriverStoreInfo(s.Driver.Trim(), contacts.TryGetValue(s.Id, out var ct) ? ct : s.Contact,
                                           spots.TryGetValue(s.Id, out var sp) ? sp : []);
            // 같은 점포코드 거래처가 여럿이면(거래중지 뒤 새로 등록 등) 코스에 든 쪽을 먼저
            if (!map.TryGetValue(key, out var old) || (old.Courses.Count == 0 && info.Courses.Count > 0)) map[key] = info;
        }
        return map;
    }

    /// <summary>그 줄의 기사.</summary>
    public static string DriverOf(ReconcileRow r, DateOnly day, DriverStoreInfo? info)
    {
        if (info is null) return UnknownDriver;
        if (info.Driver.Length > 0) return info.Driver;
        var spot = info.Courses.FirstOrDefault(c => c.Day == day.DayOfWeek) ?? info.Courses.FirstOrDefault();
        return spot is null || spot.Driver.Trim().Length == 0 ? UnknownDriver : spot.Driver.Trim();
    }

    /// <summary>코스 글 : 그 기사·그 요일 코스가 있으면 그것, 아니면 그 매장의 코스 모두.</summary>
    public static string CourseText(DateOnly day, string driver, DriverStoreInfo? info)
    {
        if (info is null || info.Courses.Count == 0) return "코스 없음";
        var exact = info.Courses.FirstOrDefault(c => c.Day == day.DayOfWeek && c.Driver.Trim() == driver)
                    ?? info.Courses.FirstOrDefault(c => c.Day == day.DayOfWeek);
        if (exact is not null) return $"{DayText.Short(exact.Day)}요일 코스 {exact.Order}번째";
        return string.Join(" · ", OrderedSpots(info, driver).Select(c => $"{DayText.Short(c.Day)}요일 {c.Order}번째")) + " 코스";
    }

    private static IEnumerable<CourseSpot> OrderedSpots(DriverStoreInfo info, string driver) =>
        info.Courses.OrderBy(c => c.Driver.Trim() == driver ? 0 : 1).ThenBy(c => Array.IndexOf(DayText.Week, c.Day)).ThenBy(c => c.Order);

    /// <summary>기사가 도는 순서로 정렬하는 키 : 그 요일 코스(없으면 그 매장 첫 코스)의 요일·순서. 코스 없으면 맨 뒤.</summary>
    private static (int Day, int Order) CourseKey(DateOnly day, string driver, DriverStoreInfo? info)
    {
        if (info is null || info.Courses.Count == 0) return (99, 0);
        var spot = info.Courses.FirstOrDefault(c => c.Day == day.DayOfWeek && c.Driver.Trim() == driver)
                   ?? info.Courses.FirstOrDefault(c => c.Day == day.DayOfWeek)
                   ?? OrderedSpots(info, driver).First();
        return (Array.IndexOf(DayText.Week, spot.Day), spot.Order);
    }

    /// <summary>품목 표 줄과 설명.</summary>
    public static (IReadOnlyList<CloseDetailLine> Lines, int Same, string Caption, bool Pan, bool Sev) Items(ReconcileRow r, CloseDetailView? v)
    {
        if (v is null) return ([], 0, "품목 자료가 없어요", false, false);
        bool sevOk = v.Sev is { Ok: true }, panOk = v.Pan is not null;
        if (r.PanAmount is null)   // 판매박사 전표 없음 : 세븐 품목 전부
        {
            var l = v.Lines.Where(x => (x.SevQty ?? 0) != 0).ToList();
            return (l, 0, !sevOk ? "세븐 품목을 받지 못했어요" : "판매박사 전표가 없어 세븐 품목만", false, sevOk);
        }
        if (r.SevAmount is null)   // 세븐 입고 없음 : 판매박사 품목 전부
        {
            var l = v.Lines.Where(x => x.PanQty is not null).ToList();
            return (l, 0, !panOk ? "판매박사 품목을 저장하지 않은 건이에요" : "세븐 입고가 없어 판매박사 품목만", panOk, false);
        }
        if (!sevOk || !panOk)
        {
            var l = v.Lines.Where(x => panOk ? x.PanQty is not null : (x.SevQty ?? 0) != 0).ToList();
            return (l, 0, !panOk ? "판매박사 품목이 없어 세븐 품목만" : "세븐 품목을 받지 못해 판매박사 품목만", panOk, sevOk);
        }
        var diff = v.Lines.Where(x => x.Differs).ToList();
        int same = v.Lines.Count - diff.Count;
        var cap = diff.Count == 0 ? "품목 수량은 모두 같아요 (원가·단가 차이일 수 있어요)"
                : $"수량이 다른 품목 {diff.Count}개" + (same > 0 ? $" · 같은 품목 {same}개는 뺐어요" : "");
        return (diff, same, cap, true, true);
    }

    /// <summary>
    /// 보고서를 만든다. rows = 보고 있는 기간의 결과 줄(메모·처리 반영된 것), stores = 점포코드 키별 매장 정보,
    /// detail = 그 줄의 품목 비교(없으면 null).
    /// </summary>
    public static DriverReportData Build(IEnumerable<ReconcileRow> rows, DateOnly from, DateOnly to, DateTime now, string? storeFilter,
                                         IReadOnlyDictionary<string, DriverStoreInfo> stores, Func<ReconcileRow, CloseDetailView?> detail,
                                         string? warning = null, int recentDays = RecentDays,
                                         IEnumerable<ReconcileRow>? context = null, DateOnly? lastClosed = null)
    {
        var today = DateOnly.FromDateTime(now);
        var groups = new Dictionary<string, (List<(DriverCase Case, (int, int) Key, DateOnly Day)> Cases, int Recent)>();
        foreach (var r in rows.Where(IsPending))
        {
            var day = DayOf(r, to);
            int age = Math.Max(0, today.DayNumber - day.DayNumber);
            stores.TryGetValue(ReconcileRules.CodeKey(r.StoreCode), out var info);
            var driver = DriverOf(r, day, info);
            // 내 확인건은 기사 쪽이 아니라 "내 확인건" 쪽으로. 직접 고른 건이라 최근 세븐 입고 없음이어도 넣음
            var page = r.Mine ? MyDriver : driver;
            if (!groups.TryGetValue(page, out var g)) g = ([], 0);
            if (!r.Mine && r.Status == ReconcileStatus.세븐에없음 && age < recentDays)
            {
                groups[page] = (g.Cases, g.Recent + 1);
                continue;
            }
            var (lines, same, cap, pan, sev) = Items(r, detail(r));
            var course = CourseText(day, driver, info);
            if (r.Mine) course = $"{driver} · {course}";   // 내 확인건 쪽에서도 담당 기사가 보이게
            var c = new DriverCase(r, age, course, info?.Contact ?? "", lines, same, cap, sev, pan);
            g.Cases.Add((c, CourseKey(day, driver, info), day));
            groups[page] = g;
        }
        var pages = groups
            .OrderBy(g => g.Key == MyDriver ? 2 : g.Key == UnknownDriver ? 1 : 0).ThenBy(g => g.Key, StringComparer.CurrentCulture)
            .Select(g => new DriverPage(g.Key,
                g.Value.Cases.OrderBy(x => x.Key).ThenBy(x => x.Day).ThenBy(x => x.Case.Row.StoreName, StringComparer.CurrentCulture)
                             .ThenBy(x => x.Case.Row.Kind).Select(x => x.Case).ToList(),
                g.Value.Recent))
            .ToList();
        if (context is not null) pages = AddLedgers(pages, context, lastClosed);
        return new DriverReportData(from, to, now, string.IsNullOrWhiteSpace(storeFilter) ? null : storeFilter.Trim(), pages, warning);
    }

    /// <summary>
    /// 건마다 앞뒤 날짜 두 표를 붙인다. context = 보고 있는 기간 앞뒤까지의 결과 줄(일치 포함, 프로그램 DB에 저장된 일정산 결과).
    /// 줄은 판매박사 쪽(점포·구분·출고일)·세븐 쪽(점포·구분·입고일) 키로 알아보므로 다른 객체여도 된다.
    /// </summary>
    public static List<DriverPage> AddLedgers(IReadOnlyList<DriverPage> pages, IEnumerable<ReconcileRow> context, DateOnly? lastClosed)
    {
        var byStore = context.GroupBy(r => ReconcileRules.CodeKey(r.StoreCode)).ToDictionary(g => g.Key, g => g.ToList());
        var result = new List<DriverPage>();
        foreach (var page in pages)
        {
            // 같은 기사 쪽의 확인할 건 번호 (판매박사 쪽 키·세븐 쪽 키 → 번호)
            var nums = new Dictionary<string, int>();
            for (int i = 0; i < page.Cases.Count; i++)
                foreach (var k in page.Cases[i].Row.MemoKeys) nums.TryAdd(k, i + 1);
            var cases = page.Cases.Select(c =>
            {
                var day = DayOf(c.Row, c.Row.PanDate ?? c.Row.SevDate ?? default);
                DateOnly from = day.AddDays(-LedgerDays), to = day.AddDays(LedgerDays);
                var rows = byStore.TryGetValue(ReconcileRules.CodeKey(c.Row.StoreCode), out var l) ? l : [];
                var pan = rows.Where(r => r.PanDate is { } d && d >= from && d <= to && r.PanAmount is not null)
                              .Select(r => Line(r, side: true, c.Row, nums))
                              .OrderBy(x => x.Date).ThenBy(x => x.Kind).ToList();
                var sev = rows.Where(r => r.SevDate is { } d && d >= from && d <= to && r.SevAmount is not null)
                              .Select(r => Line(r, side: false, c.Row, nums))
                              .OrderBy(x => x.Date).ThenBy(x => x.Kind).ToList();
                var note = lastClosed is { } lc && to > lc ? $"{lc.Month}/{lc.Day} 뒤는 아직 정산 전" : "";
                return c with { LedgerFrom = from, LedgerTo = to, PanLedger = pan, SevLedger = sev, LedgerNote = note };
            }).ToList();
            result.Add(page with { Cases = cases });
        }
        return result;
    }

    private static string Md(DateOnly d) => $"{d.Month}/{d.Day}";

    /// <summary>표 한 줄 : side = true면 판매박사 쪽.</summary>
    private static LedgerLine Line(ReconcileRow r, bool side, ReconcileRow me, IReadOnlyDictionary<string, int> nums)
    {
        var key = side ? r.PanKey! : r.SevKey!;
        var date = side ? r.PanDate!.Value : r.SevDate!.Value;
        var amount = side ? r.PanAmount!.Value : r.SevAmount!.Value;
        var other = side ? "세븐" : "판매박사";
        DateOnly? otherDate = side ? r.SevDate : r.PanDate;
        LedgerMark mark;
        string match;
        if (key == (side ? me.PanKey : me.SevKey)) { mark = LedgerMark.This; match = "이 건"; }
        else if (r.Status.NeedsCheck() && !r.Confirmed)
        {
            mark = LedgerMark.Check;
            match = nums.TryGetValue(key, out var n) ? $"확인할 건 {n}" : "확인할 건";
        }
        else
        {
            mark = LedgerMark.Ok;
            match = r.Status switch
            {
                ReconcileStatus.일치 => otherDate is { } od ? $"{other} {Md(od)}과 일치" : "일치",
                ReconcileStatus.연결함 => otherDate is { } od ? $"{other} {Md(od)}과 연결함" : "직접 연결함",
                ReconcileStatus.확인불필요0원 => "0원",
                _ => "처리함",
            };
        }
        // 금액 불일치는 상대 쪽도 같은 날이라 따로 적지 않음. 포탈 쪽만 점주 수정·나눠 입력
        var note = side ? "" : string.Join(" · ", r.Note.Split(" / ").Where(x => x.Contains("수정함") || x.Contains("나눠")));
        return new LedgerLine(date, r.Kind, amount, mark, match, note);
    }
}
