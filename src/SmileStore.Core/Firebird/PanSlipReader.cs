using FirebirdSql.Data.FirebirdClient;
using SmileStore.Core.Course;
using SmileStore.Core.Logging;

namespace SmileStore.Core.Firebird;

/// <summary>
/// 판매박사 전표 넣기(requirement 8.7)에 필요한 판매박사 자료 읽기 : 상품 단가, 거래처 미수 합계, 그 날짜의 기존 전표, 마지막 번호.
/// 읽기 전용 트랜잭션으로만 연다. 쓰기는 하지 않는다(2026-12-13 1단계 : 미리 보기만).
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
        var src = new FileInfo(_opt.SourceDbPath);
        if (!src.Exists)
            throw new PanmaeReadException($"판매박사 DB 파일을 찾을 수 없습니다.\n{_opt.SourceDbPath}");
        try
        {
            using var conn = new FbConnection(PanmaeConnection.BuildConnectionString(src.FullName, _opt.ClientLibrary));
            conn.Open();
            using var tx = PanmaeConnection.BeginReadOnly(conn);

            var products = new Dictionary<long, PanProductInfo>();
            foreach (var chunk in productIds.Distinct().Chunk(500))
            {
                using var cmd = conn.CreateCommand();
                cmd.Transaction = tx;
                // 번호는 프로그램 DB에 저장한 판매박사 정수라 그대로 넣어도 안전하다
                cmd.CommandText = $"""
                    SELECT JAEPUMCOUNT, CAST(JAEPUMNAME AS VARCHAR(100) CHARACTER SET OCTETS), MAECHULDANGA,
                           CAST(GUGAEK AS VARCHAR(40) CHARACTER SET OCTETS)
                      FROM JAEPUM WHERE JAEPUMCOUNT IN ({string.Join(",", chunk)})
                    """;
                using var r = cmd.ExecuteReader();
                while (r.Read())
                {
                    if (r.IsDBNull(0)) continue;
                    var id = Convert.ToInt64(r.GetValue(0));
                    products[id] = new PanProductInfo(id, KoreanText.Decode(r.GetValue(1)).Trim(),
                        r.IsDBNull(2) ? 0m : Convert.ToDecimal(r.GetValue(2)),
                        KoreanText.Decode(r.GetValue(3)).Trim(), "Ea");   // 전표 단위는 모두 "Ea"(analysis 5.7)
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
                        SELECT JAEPUMPANMAETOPCOUNT, GOGAEKCOUNT, PANMAEPAY, CAST(PANMAENAME AS VARCHAR(100) CHARACTER SET OCTETS)
                          FROM PANMAETOP WHERE PANMAEDATE = @d AND GOGAEKCOUNT IN ({ids})
                        """;
                    cmd.Parameters.Add("@d", FbDbType.TimeStamp).Value = date.ToDateTime(TimeOnly.MinValue);
                    using var r = cmd.ExecuteReader();
                    while (r.Read())
                    {
                        if (r.IsDBNull(0) || r.IsDBNull(1)) continue;
                        existing.Add(new PanExistingSlip(Convert.ToInt64(r.GetValue(0)), Convert.ToInt64(r.GetValue(1)),
                            r.IsDBNull(2) ? 0m : Convert.ToDecimal(r.GetValue(2)), KoreanText.Decode(r.GetValue(3)).Trim()));
                    }
                }
            }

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
            tx.Commit();
            _log?.Info($"판매박사 전표 미리 보기 자료: {date:yyyy-MM-dd} 거래처 {stores.Count}곳, 상품 {products.Count}개, 그날 기존 전표 {existing.Count}장, 마지막 번호 전표 {maxTop} 품목 {maxLine}");
            return new PanSlipContext(products, stores, existing, maxTop, maxLine);
        }
        catch (FbException ex)
        {
            _log?.Error($"판매박사 전표 미리 보기 자료 읽기 실패: {src.FullName}", ex);
            throw new PanmaeReadException(
                "판매박사 DB를 읽지 못했습니다.\n" +
                "이 PC에서 판매박사가 켜져 있으면 닫은 뒤 다시 실행해 주세요.\n" +
                $"({src.FullName})", ex);
        }
    }
}
