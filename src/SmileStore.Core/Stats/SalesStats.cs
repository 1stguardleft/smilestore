using System.Text.Json;
using FirebirdSql.Data.FirebirdClient;
using SmileStore.Core.Course;
using SmileStore.Core.Firebird;
using SmileStore.Core.Logging;

namespace SmileStore.Core.Stats;

/// <summary>통계용 매장 한 곳 (판매박사 거래처). Address = 거래처 주소1 + 주소2(없으면 null, 지역을 정하는 데만 씀).</summary>
public sealed record StatsStore(long Id, string Name, string Code, string Driver, string Vendor, string? Address);

/// <summary>매장 × 달(그달 1일) × 상품 판매 합계. Sales = 양수 금액 합, Returns = 음수 금액의 크기 합.</summary>
public sealed record StatsLine(long StoreId, DateOnly Month, long ProductId, string ProductName, decimal Sales, decimal Returns);

/// <summary>매장 × 달(그달 1일) 판매 합계 (상품 구분 없음). 매장 순위 화면용.</summary>
public sealed record StoreMonth(long StoreId, DateOnly Month, decimal Sales, decimal Returns);

/// <summary>
/// 매장 순위 화면 자료 (2026-12-16 사용자 요청). FirstMonth ~ LastMonth 전체 기간의 매장 × 달 판매.
/// PartDay·PrevPart = 마지막 달이 덜 찼을 때 작년 같은 달 1일 ~ PartDay일 매장별 판매(같은 날까지 비교용).
/// </summary>
/// <summary>기사·코스 화면 : 매장 한 곳의 하루 판매 (전표 기사별).</summary>
public sealed record StoreDay(long StoreId, DateOnly Date, string Driver, decimal Sales, decimal Returns);

/// <summary>기사·코스 화면 자료 : From ~ To(마지막 전표 날) 매장 × 날짜 판매.</summary>
public sealed record StoreDaySource(IReadOnlyList<StatsStore> Stores, IReadOnlyList<StoreDay> Lines, DateOnly From, DateOnly To, DateOnly? LastSlip);

public sealed record StoreTrendSource(IReadOnlyList<StatsStore> Stores, IReadOnlyList<StoreMonth> Lines,
                                      DateOnly FirstMonth, DateOnly LastMonth, DateOnly? LastSlip,
                                      int PartDay = 0, IReadOnlyList<StoreMonth>? PrevPart = null);

/// <summary>
/// 판매박사에서 읽은 통계 자료. FirstMonth ~ LastMonth(그달 1일) 달이 모두 들어 있음, LastSlip = 마지막 전표 날.
/// 마지막 달이 아직 다 차지 않았으면(마지막 전표가 그달 말일 전) PartDay = 마지막 전표 날짜(일),
/// PrevPartLines = 작년 같은 달 1일 ~ PartDay일 판매(같은 날까지 비교용, 2026-12-16 사용자 요청). 다 찼으면 0 / 빈 목록.
/// </summary>
public sealed record StatsSource(IReadOnlyList<StatsStore> Stores, IReadOnlyList<StatsLine> Lines,
                                 DateOnly FirstMonth, DateOnly LastMonth, DateOnly? LastSlip,
                                 int PartDay = 0, IReadOnlyList<StatsLine>? PrevPartLines = null);

/// <summary>
/// 통계 화면 자료 읽기 (2026-12-16 사용자 요청, 메뉴 "통계 › 종합 대시보드").
/// 판매 전표(PANMAETOP 전표구분 "판 매")의 품목(PANMAE)을 매장 × 달 × 상품으로 합쳐 읽는다. 읽기 전용 트랜잭션으로만 연다.
/// 거래처 표의 계정 칸은 조회하지 않는다.
/// </summary>
public sealed class SalesStatsReader
{
    private readonly PanmaeDbOptions _opt;
    private readonly AppLog? _log;

    public SalesStatsReader(PanmaeDbOptions options, AppLog? log = null)
    {
        _opt = options;
        _log = log;
    }

    /// <summary>마지막 전표가 있는 달까지 최근 months달을 읽는다(전표가 없으면 오늘 달까지).</summary>
    public StatsSource Read(DateOnly today, int months = 24)
    {
        var src = _opt.Check();
        try
        {
            using var conn = new FbConnection(PanmaeConnection.BuildConnectionString(_opt));
            conn.Open();
            using var tx = PanmaeConnection.BeginReadOnly(conn);

            DateOnly? lastSlip = null;
            using (var cmd = conn.CreateCommand())
            {
                cmd.Transaction = tx;
                // 미래 날짜로 잘못 넣은 전표가 끝 달을 밀지 않게 오늘 다음 날까지만 본다
                cmd.CommandText = "SELECT MAX(PANMAEDATE) FROM PANMAETOP WHERE PANMAEDATE < @to";
                cmd.Parameters.Add("@to", FbDbType.TimeStamp).Value = today.AddDays(1).ToDateTime(TimeOnly.MinValue);
                var v = cmd.ExecuteScalar();
                if (v is DateTime dt) lastSlip = DateOnly.FromDateTime(dt);
            }
            var end = lastSlip ?? today;
            var lastMonth = new DateOnly(end.Year, end.Month, 1);
            var firstMonth = lastMonth.AddMonths(-(months - 1));
            _log?.Info($"통계 자료 읽기: {src.FullName}, {firstMonth:yyyy-MM} ~ {lastMonth:yyyy-MM} (마지막 전표 {lastSlip:yyyy-MM-dd})");

            var stores = ReadStores(conn, tx);
            var lines = ReadLines(conn, tx, firstMonth, lastMonth.AddMonths(1));

            // 마지막 달이 덜 찼으면 작년 같은 달도 같은 날까지만 따로 읽는다(12월 16일까지 ↔ 작년 12월 1~16일)
            int partDay = PartDayOf(lastSlip);
            var prevPart = new List<StatsLine>();
            var prevMonth = lastMonth.AddMonths(-12);
            if (partDay > 0 && prevMonth >= firstMonth)
            {
                int day = Math.Min(partDay, DateTime.DaysInMonth(prevMonth.Year, prevMonth.Month));
                prevPart = ReadLines(conn, tx, prevMonth, prevMonth.AddDays(day));
            }
            tx.Commit();
            _log?.Info($"통계 자료: 거래처 {stores.Count}곳, 매장×달×상품 {lines.Count}줄" + (partDay > 0 ? $", 작년 같은 달 {partDay}일까지 {prevPart.Count}줄" : ""));
            return new StatsSource(stores, lines, firstMonth, lastMonth, lastSlip, partDay, prevPart);
        }
        catch (FbException ex)
        {
            _log?.Error($"통계 자료 읽기 실패: {src.FullName}", ex);
            throw new PanmaeReadException("판매박사 자료를 읽지 못했어요.\n" + _opt.OpenFailHint + $"({src.FullName})", ex);
        }
    }

    /// <summary>
    /// 매장 순위 화면 : 판매 전표가 있는 처음 달부터 마지막 전표 달까지 매장 × 달 판매 합계를 읽는다(상품은 합침).
    /// 마지막 달이 덜 찼으면 작년 같은 달을 같은 날까지 따로 읽는다.
    /// </summary>
    public StoreTrendSource ReadStoreMonths(DateOnly today)
    {
        var src = _opt.Check();
        try
        {
            using var conn = new FbConnection(PanmaeConnection.BuildConnectionString(_opt));
            conn.Open();
            using var tx = PanmaeConnection.BeginReadOnly(conn);
            DateOnly? lastSlip = null, firstSlip = null;
            using (var cmd = conn.CreateCommand())
            {
                cmd.Transaction = tx;
                cmd.CommandText = "SELECT MIN(PANMAEDATE), MAX(PANMAEDATE) FROM PANMAETOP WHERE PANMAEDATE < @to";
                cmd.Parameters.Add("@to", FbDbType.TimeStamp).Value = today.AddDays(1).ToDateTime(TimeOnly.MinValue);
                using var r = cmd.ExecuteReader();
                if (r.Read())
                {
                    if (r.GetValue(0) is DateTime a) firstSlip = DateOnly.FromDateTime(a);
                    if (r.GetValue(1) is DateTime b) lastSlip = DateOnly.FromDateTime(b);
                }
            }
            var end = lastSlip ?? today;
            var lastMonth = new DateOnly(end.Year, end.Month, 1);
            var begin = firstSlip ?? lastMonth;
            var firstMonth = new DateOnly(begin.Year, begin.Month, 1);
            _log?.Info($"매장 순위 자료 읽기: {src.FullName}, {firstMonth:yyyy-MM} ~ {lastMonth:yyyy-MM} (마지막 전표 {lastSlip:yyyy-MM-dd})");

            var stores = ReadStores(conn, tx);
            // 해마다 나눠 읽는다 : 17년치를 한 번에 묶으면 Firebird가 큰 정렬을 임시 폴더에 쓰다가
            // 디스크가 모자라면 "sort error"로 실패한다(2026-12-16 개발 PC C: 가득).
            var lines = new List<StoreMonth>();
            var endEx = lastMonth.AddMonths(1);
            for (var y = firstMonth; y < endEx; y = new DateOnly(y.Year + 1, 1, 1))
            {
                var next = new DateOnly(y.Year + 1, 1, 1);
                lines.AddRange(ReadStoreLines(conn, tx, y, next < endEx ? next : endEx));
            }
            int partDay = PartDayOf(lastSlip);
            var prevPart = new List<StoreMonth>();
            var prevMonth = lastMonth.AddMonths(-12);
            if (partDay > 0 && prevMonth >= firstMonth)
            {
                int day = Math.Min(partDay, DateTime.DaysInMonth(prevMonth.Year, prevMonth.Month));
                prevPart = ReadStoreLines(conn, tx, prevMonth, prevMonth.AddDays(day));
            }
            tx.Commit();
            _log?.Info($"매장 순위 자료: 거래처 {stores.Count}곳, 매장×달 {lines.Count}줄");
            return new StoreTrendSource(stores, lines, firstMonth, lastMonth, lastSlip, partDay, prevPart);
        }
        catch (FbException ex)
        {
            _log?.Error($"매장 순위 자료 읽기 실패: {src.FullName}", ex);
            if (ex.Message.Contains("No free space", StringComparison.OrdinalIgnoreCase))
                throw new PanmaeReadException("판매박사 자료를 읽는 데 필요한 디스크 공간이 모자라요.\nC: 드라이브 빈 공간을 늘린 뒤 다시 해 주세요.", ex);
            throw new PanmaeReadException("판매박사 자료를 읽지 못했어요.\n" + _opt.OpenFailHint + $"({src.FullName})", ex);
        }
    }

    /// <summary>
    /// 기사·코스 화면 (2026-12-16 사용자 요청) : 마지막 전표 날까지 최근 weeks주 매장 × 날짜 × 전표 기사(DAMDANG_NAME) 판매 합계.
    /// 판매 전표만(견적서·메모 제외). 상품은 합친다.
    /// </summary>
    public StoreDaySource ReadStoreDays(DateOnly today, int weeks = 12)
    {
        var src = _opt.Check();
        try
        {
            using var conn = new FbConnection(PanmaeConnection.BuildConnectionString(_opt));
            conn.Open();
            using var tx = PanmaeConnection.BeginReadOnly(conn);
            DateOnly? lastSlip = null;
            using (var cmd = conn.CreateCommand())
            {
                cmd.Transaction = tx;
                cmd.CommandText = "SELECT MAX(PANMAEDATE) FROM PANMAETOP WHERE PANMAEDATE < @to";
                cmd.Parameters.Add("@to", FbDbType.TimeStamp).Value = today.AddDays(1).ToDateTime(TimeOnly.MinValue);
                if (cmd.ExecuteScalar() is DateTime dt) lastSlip = DateOnly.FromDateTime(dt);
            }
            var end = lastSlip ?? today;
            var from = end.AddDays(-(weeks * 7 - 1));
            _log?.Info($"기사·코스 자료 읽기: {src.FullName}, {from:yyyy-MM-dd} ~ {end:yyyy-MM-dd}");
            var stores = ReadStores(conn, tx);
            var lines = new List<StoreDay>();
            using (var cmd = conn.CreateCommand())
            {
                cmd.Transaction = tx;
                cmd.CommandText = """
                    SELECT T.GOGAEKCOUNT, P.PANMAEDATE,
                           CAST(T.DAMDANG_NAME AS VARCHAR(50) CHARACTER SET OCTETS),
                           CAST(T.JUNPU_GUBUN AS VARCHAR(20) CHARACTER SET OCTETS),
                           SUM(CASE WHEN P.PANMAEPAY > 0 THEN P.PANMAEPAY ELSE 0 END),
                           SUM(CASE WHEN P.PANMAEPAY < 0 THEN -P.PANMAEPAY ELSE 0 END)
                      FROM PANMAE P
                      JOIN PANMAETOP T ON T.JAEPUMPANMAETOPCOUNT = P.JAEPUMPANMAETOPCOUNT
                     WHERE P.PANMAEDATE >= @from AND P.PANMAEDATE < @to
                     GROUP BY 1, 2, 3, 4
                    """;
                cmd.Parameters.Add("@from", FbDbType.TimeStamp).Value = from.ToDateTime(TimeOnly.MinValue);
                cmd.Parameters.Add("@to", FbDbType.TimeStamp).Value = end.AddDays(1).ToDateTime(TimeOnly.MinValue);
                var map = new Dictionary<(long, DateOnly, string), StoreDay>();
                using var r = cmd.ExecuteReader();
                while (r.Read())
                {
                    if (r.IsDBNull(0) || r.IsDBNull(1)) continue;
                    if (!KoreanText.Decode(r.GetValue(3)).Replace(" ", "").Contains("판매")) continue;   // 견적서·메모 전표 제외
                    var sales = r.IsDBNull(4) ? 0m : Convert.ToDecimal(r.GetValue(4));
                    var ret = r.IsDBNull(5) ? 0m : Convert.ToDecimal(r.GetValue(5));
                    if (sales == 0 && ret == 0) continue;
                    var key = (Convert.ToInt64(r.GetValue(0)), DateOnly.FromDateTime((DateTime)r.GetValue(1)), KoreanText.Decode(r.GetValue(2)).Trim());
                    map[key] = map.TryGetValue(key, out var cur)
                        ? cur with { Sales = cur.Sales + sales, Returns = cur.Returns + ret }
                        : new StoreDay(key.Item1, key.Item2, key.Item3, sales, ret);
                }
                lines = map.Values.ToList();
            }
            tx.Commit();
            _log?.Info($"기사·코스 자료: 거래처 {stores.Count}곳, 매장×날짜 {lines.Count}줄");
            return new StoreDaySource(stores, lines, from, end, lastSlip);
        }
        catch (FbException ex)
        {
            _log?.Error($"기사·코스 자료 읽기 실패: {src.FullName}", ex);
            throw new PanmaeReadException("판매박사 자료를 읽지 못했어요.\n" + _opt.OpenFailHint + $"({src.FullName})", ex);
        }
    }

    private static List<StoreMonth> ReadStoreLines(FbConnection conn, FbTransaction tx, DateOnly from, DateOnly toExclusive)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            SELECT T.GOGAEKCOUNT, EXTRACT(YEAR FROM P.PANMAEDATE), EXTRACT(MONTH FROM P.PANMAEDATE),
                   CAST(T.JUNPU_GUBUN AS VARCHAR(20) CHARACTER SET OCTETS),
                   SUM(CASE WHEN P.PANMAEPAY > 0 THEN P.PANMAEPAY ELSE 0 END),
                   SUM(CASE WHEN P.PANMAEPAY < 0 THEN -P.PANMAEPAY ELSE 0 END)
              FROM PANMAE P
              JOIN PANMAETOP T ON T.JAEPUMPANMAETOPCOUNT = P.JAEPUMPANMAETOPCOUNT
             WHERE P.PANMAEDATE >= @from AND P.PANMAEDATE < @to
             GROUP BY 1, 2, 3, 4
            """;
        cmd.Parameters.Add("@from", FbDbType.TimeStamp).Value = from.ToDateTime(TimeOnly.MinValue);
        cmd.Parameters.Add("@to", FbDbType.TimeStamp).Value = toExclusive.ToDateTime(TimeOnly.MinValue);
        var map = new Dictionary<(long, DateOnly), StoreMonth>();
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            if (r.IsDBNull(0) || r.IsDBNull(1) || r.IsDBNull(2)) continue;
            if (!KoreanText.Decode(r.GetValue(3)).Replace(" ", "").Contains("판매")) continue;   // 견적서·메모 전표 제외
            var month = new DateOnly(Convert.ToInt32(r.GetValue(1)), Convert.ToInt32(r.GetValue(2)), 1);
            var sales = r.IsDBNull(4) ? 0m : Convert.ToDecimal(r.GetValue(4));
            var ret = r.IsDBNull(5) ? 0m : Convert.ToDecimal(r.GetValue(5));
            if (sales == 0 && ret == 0) continue;
            var key = (Convert.ToInt64(r.GetValue(0)), month);
            map[key] = map.TryGetValue(key, out var cur)
                ? cur with { Sales = cur.Sales + sales, Returns = cur.Returns + ret }
                : new StoreMonth(key.Item1, month, sales, ret);
        }
        return map.Values.ToList();
    }

    /// <summary>마지막 전표 날이 그달 말일 전이면 그 날짜(일), 말일이거나 전표가 없으면 0.</summary>
    public static int PartDayOf(DateOnly? lastSlip) =>
        lastSlip is { } d && d.Day < DateTime.DaysInMonth(d.Year, d.Month) ? d.Day : 0;

    private static List<StatsStore> ReadStores(FbConnection conn, FbTransaction tx)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        // 주소 = 판매박사 거래처 주소1 + 주소2 (2026-12-16 주소 현행화로 세븐 홈페이지 주소를 넣음, 발주서 매장과 같은 칸)
        cmd.CommandText = """
            SELECT GOGAEKCOUNT,
                   CAST(GOGAEKNAME  AS VARCHAR(100) CHARACTER SET OCTETS),
                   CAST(DAMDANGNAME AS VARCHAR(50)  CHARACTER SET OCTETS),
                   CAST(GOGUBUN     AS VARCHAR(50)  CHARACTER SET OCTETS),
                   CAST(ADDR1       AS VARCHAR(100) CHARACTER SET OCTETS),
                   CAST(ADDR2       AS VARCHAR(100) CHARACTER SET OCTETS)
              FROM GOGAEK
            """;
        var list = new List<StatsStore>();
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            if (r.IsDBNull(0)) continue;
            var full = KoreanText.Decode(r.GetValue(1)).Trim();
            if (full.Length == 0) continue;
            var s = CourseSourceReader.ToStore(Convert.ToInt64(r.GetValue(0)), full, KoreanText.Decode(r.GetValue(2)), KoreanText.Decode(r.GetValue(3)), "", "",
                KoreanText.Decode(r.GetValue(4)), KoreanText.Decode(r.GetValue(5)));
            list.Add(new StatsStore(s.Id, s.Name, s.Code, s.Driver, s.Vendor, s.Address.Length > 0 ? s.Address : null));
        }
        return list;
    }

    private static List<StatsLine> ReadLines(FbConnection conn, FbTransaction tx, DateOnly from, DateOnly toExclusive)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            SELECT T.GOGAEKCOUNT, EXTRACT(YEAR FROM P.PANMAEDATE), EXTRACT(MONTH FROM P.PANMAEDATE), P.JAEPUMCOUNT,
                   CAST(P.JAEPUMNAME AS VARCHAR(100) CHARACTER SET OCTETS),
                   CAST(T.JUNPU_GUBUN AS VARCHAR(20) CHARACTER SET OCTETS),
                   SUM(CASE WHEN P.PANMAEPAY > 0 THEN P.PANMAEPAY ELSE 0 END),
                   SUM(CASE WHEN P.PANMAEPAY < 0 THEN -P.PANMAEPAY ELSE 0 END)
              FROM PANMAE P
              JOIN PANMAETOP T ON T.JAEPUMPANMAETOPCOUNT = P.JAEPUMPANMAETOPCOUNT
             WHERE P.PANMAEDATE >= @from AND P.PANMAEDATE < @to
             GROUP BY 1, 2, 3, 4, 5, 6
            """;
        cmd.Parameters.Add("@from", FbDbType.TimeStamp).Value = from.ToDateTime(TimeOnly.MinValue);
        cmd.Parameters.Add("@to", FbDbType.TimeStamp).Value = toExclusive.ToDateTime(TimeOnly.MinValue);
        // 같은 상품이 이름만 다르게 남은 줄은 합친다
        var map = new Dictionary<(long, DateOnly, long), StatsLine>();
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            if (r.IsDBNull(0) || r.IsDBNull(1) || r.IsDBNull(2)) continue;
            if (!KoreanText.Decode(r.GetValue(5)).Replace(" ", "").Contains("판매")) continue;   // 견적서·메모 전표 제외
            var month = new DateOnly(Convert.ToInt32(r.GetValue(1)), Convert.ToInt32(r.GetValue(2)), 1);
            long pid = r.IsDBNull(3) ? 0 : Convert.ToInt64(r.GetValue(3));
            var name = KoreanText.Decode(r.GetValue(4)).Trim();
            var sales = r.IsDBNull(6) ? 0m : Convert.ToDecimal(r.GetValue(6));
            var ret = r.IsDBNull(7) ? 0m : Convert.ToDecimal(r.GetValue(7));
            if (sales == 0 && ret == 0) continue;
            var key = (Convert.ToInt64(r.GetValue(0)), month, pid);
            map[key] = map.TryGetValue(key, out var cur)
                ? cur with { Sales = cur.Sales + sales, Returns = cur.Returns + ret, ProductName = cur.ProductName.Length > 0 ? cur.ProductName : name }
                : new StatsLine(key.Item1, month, pid, name, sales, ret);
        }
        return map.Values.ToList();
    }
}

/// <summary>
/// 주소 → 지도 지역 이름 ("서울 강남구", "경기 수원시", "인천 미추홀구"). 서울·경기·인천만, 모르면 null.
/// 경기의 일반구(수원시 장안구 등)는 시로 합친다(지도도 시 단위). 인천 남구는 미추홀구(2018년 이름 바뀜).
/// </summary>
public static class RegionKey
{
    public static string? FromAddress(string? address)
    {
        if (string.IsNullOrWhiteSpace(address)) return null;
        var t = address.Replace(",", " ").Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (t.Length < 2) return null;
        string? sido = t[0] switch
        {
            var s when s.StartsWith("서울", StringComparison.Ordinal) => "서울",
            var s when s.StartsWith("인천", StringComparison.Ordinal) => "인천",
            var s when s.StartsWith("경기", StringComparison.Ordinal) => "경기",
            _ => null,
        };
        if (sido is null) return null;
        var g = t[1];
        if (!(g.EndsWith('시') || g.EndsWith('군') || g.EndsWith('구'))) return null;
        if (sido == "인천" && g == "남구") g = "미추홀구";
        if (sido == "경기" && g.EndsWith('구')) return null;   // 경기에는 시·군 다음에 구가 옴
        return $"{sido} {g}";
    }
}

/// <summary>
/// 대시보드 화면(웹 화면)에 넘길 자료를 만든다. 상품은 판매가 많은 TopProducts개 + "그 밖의 상품"으로 묶는다(색·막대가 너무 많지 않게).
/// 매장은 기간 안에 판매가 있는 곳만. 지역은 regionOf(매장)로 정한다(기본 = 거래처 주소에서 시·도와 시·군·구, 모르면 null).
/// </summary>
public static class DashboardPayload
{
    public const int TopProducts = 12;

    public static string Build(StatsSource src, string sourceText, Func<StatsStore, string?>? regionOf = null)
    {
        regionOf ??= s => RegionKey.FromAddress(s.Address);
        int nMonths = (src.LastMonth.Year - src.FirstMonth.Year) * 12 + src.LastMonth.Month - src.FirstMonth.Month + 1;
        var months = Enumerable.Range(0, nMonths).Select(i => src.FirstMonth.AddMonths(i)).ToList();

        // 상품 : 짧은 이름으로 묶어 판매 많은 순, 위 TopProducts개만 따로, 나머지는 "그 밖의 상품"
        var byShort = src.Lines.GroupBy(l => ShortName(l.ProductName))
                                .Select(g => (Name: g.Key, Sales: g.Sum(x => x.Sales)))
                                .OrderByDescending(x => x.Sales).ThenBy(x => x.Name, StringComparer.Ordinal).ToList();
        var top = byShort.Take(TopProducts).Select(x => x.Name).ToList();
        bool hasOther = byShort.Count > TopProducts;
        var products = hasOther ? top.Append("그 밖의 상품").ToList() : top;
        var pIndex = top.Select((n, i) => (n, i)).ToDictionary(x => x.n, x => x.i);
        int otherIdx = top.Count;

        var storeById = src.Stores.ToDictionary(s => s.Id);
        var activeIds = src.Lines.Select(l => l.StoreId).Distinct().Where(storeById.ContainsKey).ToList();
        var stores = activeIds.Select(id => storeById[id])
                              .OrderBy(s => s.Name, StringComparer.CurrentCulture).ThenBy(s => s.Id).ToList();
        var sIndex = stores.Select((s, i) => (s.Id, i)).ToDictionary(x => x.Id, x => x.i);
        var drivers = stores.Select(s => DriverName(s)).Distinct().OrderBy(d => d == "담당 없음" ? 1 : 0).ThenBy(d => d, StringComparer.CurrentCulture).ToList();
        var vendors = stores.Select(s => VendorName(s)).Distinct().OrderBy(v => v.Contains("세븐") ? 0 : 1).ThenBy(v => v, StringComparer.CurrentCulture).ToList();

        // 행 : [매장, 달, 상품, 판매, 반품] (같은 칸은 합침, 원 단위 정수)
        var rows = new Dictionary<(int, int, int), (decimal S, decimal R)>();
        foreach (var l in src.Lines)
        {
            if (!sIndex.TryGetValue(l.StoreId, out var si)) continue;
            int mi = (l.Month.Year - src.FirstMonth.Year) * 12 + l.Month.Month - src.FirstMonth.Month;
            if (mi < 0 || mi >= nMonths) continue;
            int pi = pIndex.TryGetValue(ShortName(l.ProductName), out var p) ? p : otherIdx;
            var k = (si, mi, pi);
            rows[k] = rows.TryGetValue(k, out var c) ? (c.S + l.Sales, c.R + l.Returns) : (l.Sales, l.Returns);
        }

        // 작년 같은 달 같은 날까지 : [매장, 상품, 판매, 반품]
        var part = new Dictionary<(int, int), (decimal S, decimal R)>();
        foreach (var l in src.PrevPartLines ?? [])
        {
            if (!sIndex.TryGetValue(l.StoreId, out var si)) continue;
            int pi = pIndex.TryGetValue(ShortName(l.ProductName), out var p) ? p : otherIdx;
            var k = (si, pi);
            part[k] = part.TryGetValue(k, out var c) ? (c.S + l.Sales, c.R + l.Returns) : (l.Sales, l.Returns);
        }
        static long Won(decimal v) => (long)Math.Round(v, MidpointRounding.AwayFromZero);

        var payload = new
        {
            source = sourceText,
            lastSlip = src.LastSlip?.ToString("yyyy-MM-dd"),
            months = months.Select(m => m.ToString("yyyy-MM")).ToList(),
            drivers,
            vendors,
            products,
            stores = stores.Select(s => new
            {
                n = s.Name,
                c = s.Code,
                d = drivers.IndexOf(DriverName(s)),
                v = vendors.IndexOf(VendorName(s)),
                r = regionOf(s),
            }).ToList(),
            rows = rows.OrderBy(kv => kv.Key).Select(kv => new long[]
            {
                kv.Key.Item1, kv.Key.Item2, kv.Key.Item3,
                Won(kv.Value.S), Won(kv.Value.R),
            }).ToList(),
            // 마지막 달이 덜 찼을 때만 : 작년 같은 달을 같은 날까지 비교 (day = 마지막 전표 일)
            part = src.PartDay > 0 && src.PrevPartLines is not null
                ? new
                {
                    day = src.PartDay,
                    rows = part.OrderBy(kv => kv.Key).Select(kv => new long[] { kv.Key.Item1, kv.Key.Item2, Won(kv.Value.S), Won(kv.Value.R) }).ToList(),
                }
                : null,
        };
        return JsonSerializer.Serialize(payload);
    }

    internal static long Won(decimal v) => (long)Math.Round(v, MidpointRounding.AwayFromZero);

    private static string ShortName(string panName)
    {
        var n = CourseSuggester.ShortItemName(panName);
        return n.Length > 0 ? n : "이름 없는 상품";
    }

    internal static string DriverName(StatsStore s) => s.Driver.Length > 0 ? s.Driver : "담당 없음";
    internal static string VendorName(StatsStore s) => s.Vendor.Length > 0 ? s.Vendor : "구분 없음";
}

/// <summary>
/// 매장 순위 화면(store-rank.html)에 넘길 자료 : 달 목록, 매장(판매가 한 번이라도 있는 곳), [매장, 달, 판매, 반품] 행,
/// 마지막 달이 덜 찼으면 part = { day, rows: [매장, 판매, 반품] } (작년 같은 달 같은 날까지).
/// </summary>
public static class StoreTrendPayload
{
    public static string Build(StoreTrendSource src, string sourceText, Func<StatsStore, string?>? regionOf = null)
    {
        regionOf ??= s => RegionKey.FromAddress(s.Address);
        int nMonths = (src.LastMonth.Year - src.FirstMonth.Year) * 12 + src.LastMonth.Month - src.FirstMonth.Month + 1;
        var storeById = src.Stores.ToDictionary(s => s.Id);
        var stores = src.Lines.Where(l => l.Sales > 0).Select(l => l.StoreId).Distinct().Where(storeById.ContainsKey)
                              .Select(id => storeById[id])
                              .OrderBy(s => s.Name, StringComparer.CurrentCulture).ThenBy(s => s.Id).ToList();
        var sIndex = stores.Select((s, i) => (s.Id, i)).ToDictionary(x => x.Id, x => x.i);
        var drivers = stores.Select(DashboardPayload.DriverName).Distinct().OrderBy(d => d == "담당 없음" ? 1 : 0).ThenBy(d => d, StringComparer.CurrentCulture).ToList();
        var vendors = stores.Select(DashboardPayload.VendorName).Distinct().OrderBy(v => v.Contains("세븐") ? 0 : 1).ThenBy(v => v, StringComparer.CurrentCulture).ToList();

        var rows = new SortedDictionary<(int, int), (decimal S, decimal R)>();
        foreach (var l in src.Lines)
        {
            if (!sIndex.TryGetValue(l.StoreId, out var si)) continue;
            int mi = (l.Month.Year - src.FirstMonth.Year) * 12 + l.Month.Month - src.FirstMonth.Month;
            if (mi < 0 || mi >= nMonths) continue;
            rows[(si, mi)] = rows.TryGetValue((si, mi), out var c) ? (c.S + l.Sales, c.R + l.Returns) : (l.Sales, l.Returns);
        }
        var part = new SortedDictionary<int, (decimal S, decimal R)>();
        foreach (var l in src.PrevPart ?? [])
            if (sIndex.TryGetValue(l.StoreId, out var si))
                part[si] = part.TryGetValue(si, out var c) ? (c.S + l.Sales, c.R + l.Returns) : (l.Sales, l.Returns);

        var payload = new
        {
            source = sourceText,
            lastSlip = src.LastSlip?.ToString("yyyy-MM-dd"),
            months = Enumerable.Range(0, nMonths).Select(i => src.FirstMonth.AddMonths(i).ToString("yyyy-MM")).ToList(),
            drivers,
            vendors,
            stores = stores.Select(s => new
            {
                n = s.Name,
                c = s.Code,
                d = drivers.IndexOf(DashboardPayload.DriverName(s)),
                v = vendors.IndexOf(DashboardPayload.VendorName(s)),
                r = regionOf(s),
            }).ToList(),
            rows = rows.Select(kv => new long[] { kv.Key.Item1, kv.Key.Item2, DashboardPayload.Won(kv.Value.S), DashboardPayload.Won(kv.Value.R) }).ToList(),
            part = src.PartDay > 0 && src.PrevPart is not null
                ? new { day = src.PartDay, rows = part.Select(kv => new long[] { kv.Key, DashboardPayload.Won(kv.Value.S), DashboardPayload.Won(kv.Value.R) }).ToList() }
                : null,
        };
        return JsonSerializer.Serialize(payload);
    }
}
