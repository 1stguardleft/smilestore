namespace SmileStore.Core.Reconcile;

/// <summary>
/// 일정산 대사 엔진 - 금액 기준 행 단위 매칭 (요구사항 5.6, 2026-12-06 변경).
///
/// 자료 읽기 규칙(점포코드 분리·세븐 대상 판별·점포코드 앞자리 0 제거·반올림 정수)은
/// 기존 매크로 이식분(<see cref="ReconcileRules"/>)을 그대로 쓰고, 비교 방식만 바꾼다.
///   1) 판매박사 : 점포 × 출고일 × 구분별 합계 1행 / 세븐 : 점포 × 입고일 × 매입구분별 합계 1행
///   2) 같은 점포·구분 안에서 금액이 같은 행끼리 1:1로 짝지음 (출고일과 입고일이 가장 가까운 쌍부터) → 일치
///   3) 남은 판매박사·세븐 행이 출고일 = 입고일이면 묶음 → 금액 불일치
///   4) 남은 판매박사 행 → 세븐 입고 이력 미존재, 남은 세븐 행 → 판매박사 판매 전표 미존재
///   5) 0원 행 → 확인 불필요(0원)
/// 늦은 입력 짝짓기 (2026-12-16) : 2)~4) 전에, 짝 없는 판매박사 행을 기준 출고일 뒤 3일 안(ClosePeriod.SevFetchTo)의 세븐 행과
///   같은 점포·구분·금액일 때만 짝지음 → 일치(입고일 다름). 짝이 안 된 뒤 날짜 세븐 행은 버림(확인 필요로 나오지 않음).
/// 직접 연결 (2026-12-16) : 사람이 연결해 둔 두 건(links)이 둘 다 짝 없이 남으면 "직접 연결(확인 완료)" 한 건으로 묶음.
/// </summary>
public sealed class MatchReconcileEngine
{
    private sealed class PanItem
    {
        public required string Code;
        public required TradeKind Kind;
        public required DateOnly Date;
        public decimal Amount;
        public bool Used;
    }

    private sealed class SevItem
    {
        public required string Code;
        public required TradeKind Kind;
        public required DateOnly Date;
        public decimal Amount;
        public decimal Quantity;
        public int Count;
        public DateOnly? AdjustDate;
        public bool Used;
    }

    public ReconcileResult Run(IReadOnlyList<PanRow> panRows, IReadOnlyList<SevRow> sevRows, ClosePeriod period,
                               IReadOnlyCollection<ReconcileLink>? links = null)
    {
        // ---- 판매박사 : 점포 × 출고일 × 구분 합계 ----
        var panMap = new Dictionary<(string, TradeKind, DateOnly), PanItem>();
        var earlyMap = new Dictionary<(string, TradeKind, DateOnly), PanItem>();   // 지난달 마지막 3일 (달 바뀜 짝짓기용)
        var names = new Dictionary<string, string>();
        foreach (var row in panRows)
        {
            if (string.IsNullOrWhiteSpace(row.StoreName)) continue;
            if (!ReconcileRules.IncludeVendor(row.Vendor)) continue;
            bool early = period.InPanEarly(row.Date);
            if (!early && !period.InPan(row.Date)) continue;
            var (code, name) = ReconcileRules.SplitStore(row.StoreName);
            var kind = row.Amount < 0 ? TradeKind.반품 : TradeKind.입고;
            var key = (code, kind, row.Date);
            var pmap = early ? earlyMap : panMap;
            if (!pmap.TryGetValue(key, out var item))
                pmap[key] = item = new PanItem { Code = code, Kind = kind, Date = row.Date };
            item.Amount += row.Amount;
            names.TryAdd(code, name);
        }

        // ---- 세븐 : 점포 × 입고일 × 매입구분 합계 ----
        var sevMap = new Dictionary<(string, TradeKind, DateOnly), SevItem>();
        var lateMap = new Dictionary<(string, TradeKind, DateOnly), SevItem>();   // 기준 출고일 뒤 3일 (늦은 입력 짝짓기용)
        var sevNames = new Dictionary<string, string>();
        foreach (var row in sevRows)
        {
            var code = ReconcileRules.CodeKey(row.StoreCode);
            if (string.IsNullOrEmpty(code) || code == "합계") continue;
            bool late = period.InSevLate(row.Date);
            if (!late && !period.InSev(row.Date)) continue;
            var kind = ReconcileRules.KindOf(row.PurchaseKind);
            var key = (code, kind, row.Date);
            var map = late ? lateMap : sevMap;
            if (!map.TryGetValue(key, out var item))
                map[key] = item = new SevItem { Code = code, Kind = kind, Date = row.Date };
            item.Amount += row.Amount;
            item.Quantity += row.Quantity;
            item.Count++;
            if (row.AdjustDate is { } adj && (item.AdjustDate is not { } cur || adj > cur))
                item.AdjustDate = adj;
            if (!string.IsNullOrWhiteSpace(row.StoreName))
                sevNames.TryAdd(code, row.StoreName.Trim());
        }

        if (sevMap.Count == 0)
            throw new ReconcileException(
                $"세븐일레븐 자료에 {period.SevFrom:M월 d일} ~ {period.SevTo:M월 d일} 입고·반품이 없습니다.\n" +
                "파트너포탈 조회 기간을 확인하거나 다시 실행해 주세요.");

        foreach (var p in panMap.Values) p.Amount = Round(p.Amount);
        foreach (var p in earlyMap.Values) p.Amount = Round(p.Amount);
        foreach (var s in sevMap.Values) s.Amount = Round(s.Amount);
        foreach (var s in lateMap.Values) s.Amount = Round(s.Amount);

        var rows = new List<ReconcileRow>();
        string Name(string code) => names.GetValueOrDefault(code) ?? sevNames.GetValueOrDefault(code) ?? "";

        // ---- 점포 × 구분 그룹별 매칭 ----
        var groups = panMap.Values.Select(p => (p.Code, p.Kind))
            .Union(sevMap.Values.Select(s => (s.Code, s.Kind)));
        foreach (var (code, kind) in groups)
        {
            var ps = panMap.Values.Where(p => p.Code == code && p.Kind == kind).OrderBy(p => p.Date).ToList();
            var ss = sevMap.Values.Where(s => s.Code == code && s.Kind == kind).OrderBy(s => s.Date).ToList();

            // 0원은 짝짓기에서 빼고 확인 불필요로
            foreach (var p in ps.Where(p => p.Amount == 0)) { p.Used = true; rows.Add(Make(ReconcileStatus.확인불필요0원, code, kind, p, null)); }
            foreach (var s in ss.Where(s => s.Amount == 0 && s.Quantity == 0)) { s.Used = true; rows.Add(Make(ReconcileStatus.확인불필요0원, code, kind, null, s)); }

            // 1) 금액이 같은 쌍 : 날짜가 가장 가까운 것부터(같으면 이른 날짜 먼저) 1:1
            var pairs = (from p in ps where !p.Used
                         from s in ss where !s.Used && s.Amount == p.Amount
                         select (p, s))
                        .OrderBy(x => Math.Abs(x.p.Date.DayNumber - x.s.Date.DayNumber))
                        .ThenBy(x => x.p.Date)
                        .ThenBy(x => x.s.Date)
                        .ToList();
            foreach (var (p, s) in pairs)
            {
                if (p.Used || s.Used) continue;
                p.Used = s.Used = true;
                rows.Add(Make(ReconcileStatus.일치, code, kind, p, s));
            }

            // 1-2) 늦은 입력 : 짝 없는 판매박사 행 ↔ 기준 출고일 뒤 3일 안 세븐 행, 같은 금액만 (가까운 날짜부터)
            var late = lateMap.Values.Where(s => s.Code == code && s.Kind == kind && !s.Used && s.Amount != 0).ToList();
            if (late.Count > 0)
            {
                foreach (var p in ps.Where(p => !p.Used && p.Amount != 0).OrderByDescending(p => p.Date))
                {
                    var s = late.Where(s => !s.Used && s.Amount == p.Amount).OrderBy(s => s.Date).FirstOrDefault();
                    if (s is null) continue;
                    p.Used = s.Used = true;
                    rows.Add(Make(ReconcileStatus.일치, code, kind, p, s));
                }
            }

            // 1-3) 달 바뀜 : 짝 없는 이달 초 세븐 행 ↔ 지난달 마지막 3일 판매박사 행, 같은 금액·입고일이 출고일 뒤 3일 안
            var early = earlyMap.Values.Where(p => p.Code == code && p.Kind == kind && !p.Used && p.Amount != 0).ToList();
            if (early.Count > 0)
            {
                foreach (var s in ss.Where(s => !s.Used && s.Amount != 0).OrderBy(s => s.Date))
                {
                    var p = early.Where(p => !p.Used && p.Amount == s.Amount && s.Date > p.Date && s.Date.DayNumber - p.Date.DayNumber <= ClosePeriod.LateDays)
                                 .OrderByDescending(p => p.Date).FirstOrDefault();
                    if (p is null) continue;
                    p.Used = s.Used = true;
                    rows.Add(Make(ReconcileStatus.일치, code, kind, p, s));
                }
            }

            // 2) 같은 날짜에 남은 판매박사·세븐 행 → 금액 불일치
            foreach (var p in ps.Where(p => !p.Used))
            {
                var s = ss.FirstOrDefault(s => !s.Used && s.Date == p.Date);
                if (s is null) continue;
                p.Used = s.Used = true;
                rows.Add(Make(ReconcileStatus.금액다름, code, kind, p, s));
            }

            // 3) 짝 없는 행
            foreach (var p in ps.Where(p => !p.Used)) rows.Add(Make(ReconcileStatus.세븐에없음, code, kind, p, null));
            foreach (var s in ss.Where(s => !s.Used)) rows.Add(Make(ReconcileStatus.판매박사에없음, code, kind, null, s));
        }

        ReconcileRow Make(ReconcileStatus status, string code, TradeKind kind, PanItem? p, SevItem? s)
        {
            var note = "";
            if (p is not null && s is not null && p.Date != s.Date)
                note = AddNote(note, $"출고 {Short(p.Date)} → 입고 {Short(s.Date)}");
            if (s?.AdjustDate is { } adj)
                note = AddNote(note, $"점주가 {Short(adj)}에 수정함");
            if (s is { Count: > 1 })
                note = AddNote(note, $"세븐에 {s.Count}번 나눠 입력됨");
            if (s is not null && s.Date > period.SevTo)
                note = AddNote(note, "늦게 입력된 세븐 건과 짝지음");
            if (p is not null && p.Date < period.PanFrom)
                note = AddNote(note, "지난달 출고가 이달에 입고됨");

            decimal pa = p?.Amount ?? 0m, sa = s?.Amount ?? 0m;
            return new ReconcileRow
            {
                Status = status,
                StoreCode = code,
                StoreName = Name(code),
                Kind = kind,
                PanDate = p?.Date,
                SevDate = s?.Date,
                PanAmount = p?.Amount,
                SevAmount = s?.Amount,
                Diff = sa - pa,
                Quantity = s?.Quantity,
                AdjustDate = s?.AdjustDate,
                Note = note,
            };
        }

        // 사람이 직접 연결해 둔 건 (둘 다 짝 없이 남았을 때만)
        if (links is { Count: > 0 }) rows = ReconcileLinks.Apply(rows, links);

        // 정렬 : 확인 필요 건 위로 → 점포명 → 날짜
        var ordered = rows
            .OrderBy(r => r.Rank)
            .ThenBy(r => r.StoreName, StringComparer.CurrentCulture)
            .ThenBy(r => r.StoreCode, StringComparer.Ordinal)
            .ThenBy(r => r.Kind)
            .ThenBy(r => r.PanDate ?? r.SevDate)
            .ToList();

        var summary = new ReconcileSummary
        {
            Total = ordered.Count,
            OkCount = ordered.Count(r => r.Status.IsOk()),
            CheckCount = ordered.Count(r => r.Status.NeedsCheck()),
            ZeroCount = ordered.Count(r => r.Status == ReconcileStatus.확인불필요0원),
            PanSum = panMap.Values.Sum(p => p.Amount),
            SevSum = sevMap.Values.Sum(s => s.Amount) + lateMap.Values.Where(s => s.Used).Sum(s => s.Amount),
        };

        return new ReconcileResult { CloseDate = period.BaseShipDate, Period = period, Summary = summary, Rows = ordered };
    }

    private static decimal Round(decimal v) => Math.Round(v, 0, MidpointRounding.ToEven);
    private static string Short(DateOnly d) => $"{d.Month}/{d.Day}";
    private static string AddNote(string cur, string add) => cur.Length == 0 ? add : cur + " / " + add;
}
