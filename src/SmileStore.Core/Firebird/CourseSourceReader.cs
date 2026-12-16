using FirebirdSql.Data.FirebirdClient;
using SmileStore.Core.Course;
using SmileStore.Core.Logging;
using SmileStore.Core.Reconcile;

namespace SmileStore.Core.Firebird;

/// <summary>
/// 코스·발주서용 판매박사 자료 읽기 (plan 6.2) : 거래처(GOGAEK), 직원(JIKWON),
/// 최근 판매 전표(PANMAETOP), 최근 판매 품목(PANMAE). 읽기 전용 트랜잭션으로만 연다.
/// 거래처 표의 계정 칸(GO_ID·GO_PASSWORD 등)은 조회하지 않는다.
/// </summary>
public sealed class CourseSourceReader
{
    /// <summary>코스 제안에 쓰는 기간(주). 분석 기준과 같은 최근 8주 (analysis 7.3).</summary>
    public const int DefaultWeeks = 8;

    private readonly PanmaeDbOptions _opt;
    private readonly AppLog? _log;

    public CourseSourceReader(PanmaeDbOptions options, AppLog? log = null)
    {
        _opt = options;
        _log = log;
    }

    /// <summary>오늘(today) 전날까지 최근 weeks주의 자료를 읽는다.</summary>
    public CourseSource Read(DateOnly today, int weeks = DefaultWeeks)
    {
        var src = _opt.Check();

        var to = today.AddDays(-1);
        var from = today.AddDays(-7 * weeks);
        _log?.Info($"코스 자료 읽기: {src.FullName} (수정 {src.LastWriteTime:yyyy-MM-dd HH:mm}), 전표 {from:yyyy-MM-dd} ~ {to:yyyy-MM-dd}");
        try
        {
            using var conn = new FbConnection(PanmaeConnection.BuildConnectionString(_opt));
            conn.Open();
            using var tx = PanmaeConnection.BeginReadOnly(conn);

            var stores = ReadStores(conn, tx);
            var drivers = ReadDrivers(conn, tx);
            var slips = ReadSlips(conn, tx, from, today);
            var items = ReadItems(conn, tx, from, today);
            tx.Commit();

            _log?.Info($"코스 자료: 거래처 {stores.Count}곳(세븐 {stores.Count(s => s.IsSeven)}곳, 개인편의점 {stores.Count(s => s.IsPersonal)}곳), 기사 {drivers.Count}명, " +
                       $"판매 전표 {slips.Count}장, 판매 품목 {items.Count}개");
            return new CourseSource(stores, drivers, slips, items, from, to);
        }
        catch (FbException ex)
        {
            _log?.Error($"코스 자료 읽기 실패: {src.FullName}", ex);
            throw new PanmaeReadException(
                "판매박사 DB를 읽지 못했습니다.\n" +
                _opt.OpenFailHint +
                $"({src.FullName})", ex);
        }
    }

    /// <summary>거래처만 읽는다(전표·품목 없이, 2026-12-16 매장 주소 넣기 미리 보기용). 읽기 전용.</summary>
    public IReadOnlyList<PanStore> ReadStoresOnly()
    {
        var src = _opt.Check();
        try
        {
            using var conn = new FbConnection(PanmaeConnection.BuildConnectionString(_opt));
            conn.Open();
            using var tx = PanmaeConnection.BeginReadOnly(conn);
            var stores = ReadStores(conn, tx);
            tx.Commit();
            _log?.Info($"거래처 읽기: {src.FullName} {stores.Count}곳 (세븐 {stores.Count(s => s.IsSeven)}곳)");
            return stores;
        }
        catch (FbException ex)
        {
            _log?.Error($"거래처 읽기 실패: {src.FullName}", ex);
            throw new PanmaeReadException("판매박사 DB를 읽지 못했습니다.\n" + _opt.OpenFailHint + $"({src.FullName})", ex);
        }
    }

    private static List<PanStore> ReadStores(FbConnection conn, FbTransaction tx)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        // 한글 칸은 OCTETS로 받아 CP949로 해석 (KoreanText 참고)
        cmd.CommandText = """
            SELECT GOGAEKCOUNT,
                   CAST(GOGAEKNAME  AS VARCHAR(100) CHARACTER SET OCTETS),
                   CAST(DAMDANGNAME AS VARCHAR(50)  CHARACTER SET OCTETS),
                   CAST(GOGUBUN     AS VARCHAR(50)  CHARACTER SET OCTETS),
                   CAST(TEL1        AS VARCHAR(50)  CHARACTER SET OCTETS),
                   CAST(HANDPHON    AS VARCHAR(50)  CHARACTER SET OCTETS),
                   CAST(ADDR1       AS VARCHAR(100) CHARACTER SET OCTETS),
                   CAST(ADDR2       AS VARCHAR(100) CHARACTER SET OCTETS)
              FROM GOGAEK
            """;
        var list = new List<PanStore>();
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            if (r.IsDBNull(0)) continue;
            var full = KoreanText.Decode(r.GetValue(1)).Trim();
            if (full.Length == 0) continue;
            list.Add(ToStore(Convert.ToInt64(r.GetValue(0)), full,
                KoreanText.Decode(r.GetValue(2)), KoreanText.Decode(r.GetValue(3)),
                KoreanText.Decode(r.GetValue(4)), KoreanText.Decode(r.GetValue(5)),
                KoreanText.Decode(r.GetValue(6)), KoreanText.Decode(r.GetValue(7))));
        }
        return list;
    }

    /// <summary>거래처 한 줄을 PanStore로 (점포코드 분리는 일정산과 같은 규칙).</summary>
    public static PanStore ToStore(long id, string fullName, string driver, string vendor, string tel, string mobile,
                                   string addr1 = "", string addr2 = "")
    {
        var full = fullName.Trim();
        var (code, name) = ReconcileRules.SplitStore(full);
        if (code.StartsWith("코드없음:", StringComparison.Ordinal)) code = "";
        return new PanStore(id, full, code, name, driver.Trim(), vendor.Trim(), tel.Trim(), mobile.Trim(), addr1.Trim(), addr2.Trim());
    }

    /// <summary>판매박사 직원(JIKWON) : 직원번호 + 이름. 이름이 빈 직원은 뺀다. 이름 순.</summary>
    private static List<PanDriver> ReadDrivers(FbConnection conn, FbTransaction tx)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "SELECT JIKWON_COUNT, CAST(JIKWONNAME AS VARCHAR(50) CHARACTER SET OCTETS) FROM JIKWON";
        var list = new List<PanDriver>();
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            if (r.IsDBNull(0)) continue;
            var n = KoreanText.Decode(r.GetValue(1)).Trim();
            if (n.Length > 0) list.Add(new PanDriver(Convert.ToInt64(r.GetValue(0)), n));
        }
        return list.OrderBy(d => d.Name, StringComparer.CurrentCulture).ThenBy(d => d.Id).ToList();
    }

    /// <summary>[from, toExclusive) 판매 전표 중 금액이 0보다 큰 것(반품 전표 제외).</summary>
    private static List<DeliverySlip> ReadSlips(FbConnection conn, FbTransaction tx, DateOnly from, DateOnly toExclusive)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            SELECT JAEPUMPANMAETOPCOUNT, GOGAEKCOUNT, PANMAEDATE,
                   CAST(DAMDANG_NAME AS VARCHAR(50) CHARACTER SET OCTETS),
                   CAST(JUNPU_GUBUN  AS VARCHAR(20) CHARACTER SET OCTETS),
                   PANMAEPAY
              FROM PANMAETOP
             WHERE PANMAEDATE >= @from AND PANMAEDATE < @to
            """;
        cmd.Parameters.Add("@from", FbDbType.TimeStamp).Value = from.ToDateTime(TimeOnly.MinValue);
        cmd.Parameters.Add("@to", FbDbType.TimeStamp).Value = toExclusive.ToDateTime(TimeOnly.MinValue);
        var list = new List<DeliverySlip>();
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            if (r.IsDBNull(0) || r.IsDBNull(1) || r.IsDBNull(2)) continue;
            if (!KoreanText.Decode(r.GetValue(4)).Replace(" ", "").Contains("판매")) continue;
            var pay = r.IsDBNull(5) ? 0m : Convert.ToDecimal(r.GetValue(5));
            if (pay <= 0) continue;
            list.Add(new DeliverySlip(Convert.ToInt64(r.GetValue(0)), Convert.ToInt64(r.GetValue(1)),
                DateOnly.FromDateTime(r.GetDateTime(2)), KoreanText.Decode(r.GetValue(3)).Trim()));
        }
        return list;
    }

    /// <summary>기간 안에 판매된 품목과 판매 줄 수 (수량 합이 0보다 큰 것만).</summary>
    private static List<PanItem> ReadItems(FbConnection conn, FbTransaction tx, DateOnly from, DateOnly toExclusive)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            SELECT JAEPUMCOUNT, CAST(JAEPUMNAME AS VARCHAR(100) CHARACTER SET OCTETS), COUNT(*), SUM(SURANG)
              FROM PANMAE
             WHERE PANMAEDATE >= @from AND PANMAEDATE < @to
             GROUP BY 1, 2
            """;
        cmd.Parameters.Add("@from", FbDbType.TimeStamp).Value = from.ToDateTime(TimeOnly.MinValue);
        cmd.Parameters.Add("@to", FbDbType.TimeStamp).Value = toExclusive.ToDateTime(TimeOnly.MinValue);
        var map = new Dictionary<long, (string Name, int Lines, decimal Qty)>();
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            if (r.IsDBNull(0)) continue;
            var id = Convert.ToInt64(r.GetValue(0));
            var name = KoreanText.Decode(r.GetValue(1)).Trim();
            var lines = Convert.ToInt32(r.GetValue(2));
            var qty = r.IsDBNull(3) ? 0m : Convert.ToDecimal(r.GetValue(3));
            // 같은 상품이 이름만 다르게 남은 경우 합친다(이름은 줄이 많은 쪽)
            if (map.TryGetValue(id, out var cur))
                map[id] = (cur.Lines >= lines ? cur.Name : name, cur.Lines + lines, cur.Qty + qty);
            else
                map[id] = (name, lines, qty);
        }
        return map.Where(kv => kv.Value.Qty > 0 && kv.Value.Name.Length > 0)
                  .OrderByDescending(kv => kv.Value.Lines)
                  .Select(kv => new PanItem(kv.Key, kv.Value.Name, kv.Value.Lines))
                  .ToList();
    }

    /// <summary>
    /// 전표들의 품목별 수량 합 (발주서 출고 자동 채우기, requirement 8.6). 결과 : 전표 번호 → (판매박사 상품 번호 → 수량).
    /// 읽기 전용 트랜잭션으로만 연다.
    /// </summary>
    public Dictionary<long, Dictionary<long, decimal>> ReadSlipQuantities(IReadOnlyCollection<long> slipNos)
    {
        var result = new Dictionary<long, Dictionary<long, decimal>>();
        if (slipNos.Count == 0) return result;
        var src = _opt.Check();
        try
        {
            using var conn = new FbConnection(PanmaeConnection.BuildConnectionString(_opt));
            conn.Open();
            using var tx = PanmaeConnection.BeginReadOnly(conn);
            // 전표 번호는 DB에서 읽은 정수라 그대로 넣어도 안전하다. IN 목록이 너무 길지 않게 나눠 읽는다
            foreach (var chunk in slipNos.Distinct().Chunk(500))
            {
                using var cmd = conn.CreateCommand();
                cmd.Transaction = tx;
                cmd.CommandText = $"""
                    SELECT JAEPUMPANMAETOPCOUNT, JAEPUMCOUNT, SUM(SURANG)
                      FROM PANMAE
                     WHERE JAEPUMPANMAETOPCOUNT IN ({string.Join(",", chunk)}) AND JAEPUMCOUNT IS NOT NULL
                     GROUP BY 1, 2
                    """;
                using var r = cmd.ExecuteReader();
                while (r.Read())
                {
                    if (r.IsDBNull(0) || r.IsDBNull(1)) continue;
                    var slip = Convert.ToInt64(r.GetValue(0));
                    if (!result.TryGetValue(slip, out var map)) result[slip] = map = new();
                    map[Convert.ToInt64(r.GetValue(1))] = r.IsDBNull(2) ? 0m : Convert.ToDecimal(r.GetValue(2));
                }
            }
            tx.Commit();
            _log?.Info($"발주서 출고 채우기: 전표 {slipNos.Count}장 품목 수량 읽음");
            return result;
        }
        catch (FbException ex)
        {
            _log?.Error($"전표 품목 수량 읽기 실패: {src.FullName}", ex);
            throw new PanmaeReadException(
                "판매박사 DB를 읽지 못했습니다.\n" +
                _opt.OpenFailHint +
                $"({src.FullName})", ex);
        }
    }
}
