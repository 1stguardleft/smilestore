using FirebirdSql.Data.FirebirdClient;
using SmileStore.Core.Course;
using SmileStore.Core.Logging;

namespace SmileStore.Core.Firebird;

/// <summary>
/// 판매박사 전표 넣기(requirement 8.7)에 필요한 판매박사 자료 읽기 : 상품 단가·분류, 거래처 미수 합계, 그 날짜의 기존 전표, 마지막 번호.
/// 미리 보기는 읽기 전용 트랜잭션으로 연다. 넣기(PanSlipWriter)는 같은 읽기를 쓰기 트랜잭션 안에서 다시 한다(ReadContext).
/// </summary>
public sealed class PanSlipReader
{
    private readonly PanmaeDbOptions _opt;
    private readonly AppLog? _log;

    public PanSlipReader(PanmaeDbOptions options, AppLog? log = null)
    {
        _opt = options;
        _log = log;
    }

    public PanSlipContext Read(DateOnly date, IReadOnlyCollection<long> storeIds, IReadOnlyCollection<long> productIds)
    {
        var src = _opt.Check();
        try
        {
            using var conn = new FbConnection(PanmaeConnection.BuildConnectionString(_opt));
            conn.Open();
            using var tx = PanmaeConnection.BeginReadOnly(conn);
            var ctx = ReadContext(conn, tx, date, storeIds, productIds);
            tx.Commit();
            _log?.Info($"판매박사 전표 미리 보기 자료: {date:yyyy-MM-dd} 거래처 {ctx.Stores.Count}곳, 상품 {ctx.Products.Count}개, 그날 기존 전표 {ctx.Existing.Count}장, 마지막 번호 전표 {ctx.MaxTop} 품목 {ctx.MaxLine}");
            return ctx;
        }
        catch (FbException ex)
        {
            _log?.Error($"판매박사 전표 미리 보기 자료 읽기 실패: {src.FullName}", ex);
            throw new PanmaeReadException(
                "판매박사 DB를 읽지 못했습니다.\n" +
                _opt.OpenFailHint +
                $"({src.FullName})", ex);
        }
    }

    /// <summary>열린 연결·트랜잭션에서 전표 계획 자료를 읽는다(읽기만).</summary>
    internal static PanSlipContext ReadContext(FbConnection conn, FbTransaction tx, DateOnly date,
                                               IReadOnlyCollection<long> storeIds, IReadOnlyCollection<long> productIds)
    {
        var products = new Dictionary<long, PanProductInfo>();
        foreach (var chunk in productIds.Distinct().Chunk(500))
        {
            using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            // 번호는 프로그램 DB에 저장한 판매박사 정수라 그대로 넣어도 안전하다
            cmd.CommandText = $"""
                SELECT JAEPUMCOUNT, CAST(JAEPUMNAME AS VARCHAR(100) CHARACTER SET OCTETS), MAECHULDANGA,
                       CAST(GUGAEK AS VARCHAR(40) CHARACTER SET OCTETS), CAST(JAEGUBUNK1 AS VARCHAR(100) CHARACTER SET OCTETS)
                  FROM JAEPUM WHERE JAEPUMCOUNT IN ({string.Join(",", chunk)})
                """;
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                if (r.IsDBNull(0)) continue;
                var id = Convert.ToInt64(r.GetValue(0));
                products[id] = new PanProductInfo(id, KoreanText.Decode(r.GetValue(1)).Trim(),
                    r.IsDBNull(2) ? 0m : Convert.ToDecimal(r.GetValue(2)),
                    KoreanText.Decode(r.GetValue(3)).Trim(), "Ea",   // 전표 단위는 모두 "Ea"(analysis 5.7)
                    KoreanText.Decode(r.GetValue(4)).Trim());        // 품목 줄 TOPGITAS2 = 상품 분류(2026-12-13 확인)
            }
        }

        var stores = new Dictionary<long, PanStoreInfo>();
        var existing = new List<PanExistingSlip>();
        foreach (var chunk in storeIds.Distinct().Chunk(500))
        {
            var ids = string.Join(",", chunk);
            using (var cmd = conn.CreateCommand())
            {
                cmd.Transaction = tx;
                cmd.CommandText = $"""
                    SELECT GOGAEKCOUNT, CAST(GOGAEKNAME AS VARCHAR(100) CHARACTER SET OCTETS),
                           CAST(DAMDANGNAME AS VARCHAR(50) CHARACTER SET OCTETS), CAST(GOGUBUN AS VARCHAR(50) CHARACTER SET OCTETS),
                           TOTALMISUPAY
                      FROM GOGAEK WHERE GOGAEKCOUNT IN ({ids})
                    """;
                using var r = cmd.ExecuteReader();
                while (r.Read())
                {
                    if (r.IsDBNull(0)) continue;
                    var id = Convert.ToInt64(r.GetValue(0));
                    stores[id] = new PanStoreInfo(id, KoreanText.Decode(r.GetValue(1)).Trim(), KoreanText.Decode(r.GetValue(2)).Trim(),
                        KoreanText.Decode(r.GetValue(3)).Trim(), r.IsDBNull(4) ? 0m : Convert.ToDecimal(r.GetValue(4)));
                }
            }
            using (var cmd = conn.CreateCommand())
            {
                cmd.Transaction = tx;
                cmd.CommandText = $"""
                    SELECT JAEPUMPANMAETOPCOUNT, GOGAEKCOUNT, PANMAEPAY, CAST(PANMAENAME AS VARCHAR(100) CHARACTER SET OCTETS),
                           CAST(GITANAME2 AS VARCHAR(100) CHARACTER SET OCTETS)
                      FROM PANMAETOP WHERE PANMAEDATE = @d AND GOGAEKCOUNT IN ({ids})
                    """;
                cmd.Parameters.Add("@d", FbDbType.TimeStamp).Value = date.ToDateTime(TimeOnly.MinValue);
                using var r = cmd.ExecuteReader();
                while (r.Read())
                {
                    if (r.IsDBNull(0) || r.IsDBNull(1)) continue;
                    existing.Add(new PanExistingSlip(Convert.ToInt64(r.GetValue(0)), Convert.ToInt64(r.GetValue(1)),
                        r.IsDBNull(2) ? 0m : Convert.ToDecimal(r.GetValue(2)), KoreanText.Decode(r.GetValue(3)).Trim(),
                        r.IsDBNull(4) ? "" : KoreanText.Decode(r.GetValue(4)).Trim()));
                }
            }
        }

        var (maxTop, maxLine) = ReadMaxIds(conn, tx);
        return new PanSlipContext(products, stores, existing, maxTop, maxLine);
    }

    /// <summary>
    /// 마지막 번호 : MAX_TABLE_DB 값과 표의 실제 최대 번호 중 큰 것(둘이 어긋나 있어도 번호가 겹치지 않게).
    /// </summary>
    internal static (long Top, long Line) ReadMaxIds(FbConnection conn, FbTransaction tx)
    {
        long maxTop = 0, maxLine = 0;
        using (var cmd = conn.CreateCommand())
        {
            cmd.Transaction = tx;
            cmd.CommandText = "SELECT TRIM(TABLE_NAME), MAX_COUNT FROM MAX_TABLE_DB WHERE TRIM(TABLE_NAME) IN ('PANMAETOP', 'PANMAE')";
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                var name = Convert.ToString(r.GetValue(0))?.Trim();
                var v = r.IsDBNull(1) ? 0 : Convert.ToInt64(r.GetValue(1));
                if (name == "PANMAETOP") maxTop = v; else if (name == "PANMAE") maxLine = v;
            }
        }
        using (var cmd = conn.CreateCommand())
        {
            cmd.Transaction = tx;
            cmd.CommandText = "SELECT (SELECT MAX(JAEPUMPANMAETOPCOUNT) FROM PANMAETOP), (SELECT MAX(JAEPUMPANMAECOUNT) FROM PANMAE) FROM RDB$DATABASE";
            using var r = cmd.ExecuteReader();
            if (r.Read())
            {
                if (!r.IsDBNull(0)) maxTop = Math.Max(maxTop, Convert.ToInt64(r.GetValue(0)));
                if (!r.IsDBNull(1)) maxLine = Math.Max(maxLine, Convert.ToInt64(r.GetValue(1)));
            }
        }
        return (maxTop, maxLine);
    }
}
