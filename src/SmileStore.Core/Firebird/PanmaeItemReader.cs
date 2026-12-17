using FirebirdSql.Data.FirebirdClient;
using SmileStore.Core.Logging;
using SmileStore.Core.Reconcile;
using SmileStore.Core.Storage;

namespace SmileStore.Core.Firebird;

/// <summary>
/// 판매박사 상품(JAEPUM) 하나와 최근 판매 줄 수(바코드 화면 정렬용).
/// Barcode = 판매박사 품목코드(JAEPUMCODE, 사용자가 세븐 바코드를 넣는 칸, 2026-12-12). 공백·하이픈은 뺀 값, 비어 있으면 null.
/// InMaster = 판매박사 상품 목록에 있는 상품인지(false면 지워진 상품 : 전표에만 남음, 품목코드 없음).
/// </summary>
public sealed record PanProduct(long Id, string Name, int RecentLines, DateOnly? LastSold, string? Barcode = null, bool InMaster = true);

/// <summary>판매박사 전표 품목 한 줄(PANMAE).</summary>
public sealed record PanSlipLine(long SlipId, long? ProductId, string Name, decimal Qty, decimal UnitPrice, decimal Amount);

/// <summary>
/// 한 점포 × 출고일의 판매박사 입고 전표(금액이 0보다 큰 세븐일레븐 판매 전표) 품목.
/// SlipTotal = 전표 금액 합계(일정산 판매박사 금액과 같은 값).
/// </summary>
public sealed record PanStoreDayItems(string StoreCode, string StoreName, DateOnly ShipDate,
                                      int SlipCount, decimal SlipTotal, IReadOnlyList<PanSlipLine> Lines)
{
    /// <summary>입고(전표 금액 0보다 큼) / 반품(0보다 작음). 일정산과 같은 규칙.</summary>
    public TradeKind Kind { get; init; } = TradeKind.입고;
}

/// <summary>한 점포 × 구분 × 출고일 판매박사 전표의 거래명세서 인쇄 : 인쇄한 장수 / 전체 장수.</summary>
public sealed record PanPrintMark(int Printed, int Total);

/// <summary>포탈 상품 목록을 받을 때 쓸 세븐 점포 하나(최근 입고 전표가 있는 곳).</summary>
public sealed record PanSampleStore(string StoreCode, string StoreName, DateOnly Date);

/// <summary>
/// 세븐 포탈 입고 입력용 판매박사 품목 읽기 (requirement 5.8, plan 3.7).
/// 판매박사 DB는 읽기 전용 트랜잭션으로만 연다.
/// </summary>
public sealed class PanmaeItemReader
{
    public const int DefaultWeeks = 8;

    private readonly PanmaeDbOptions _opt;
    private readonly AppLog? _log;

    public PanmaeItemReader(PanmaeDbOptions options, AppLog? log = null)
    {
        _opt = options;
        _log = log;
    }

    /// <summary>
    /// 판매박사 상품 목록(이름 있는 상품 + 최근 판매된 상품). 최근 판매 줄 수가 많은 순.
    /// 함께 최근 세븐 입고 전표가 있는 점포 하나를 돌려준다(포탈 상품 목록 받기용, 없으면 null).
    /// </summary>
    public (IReadOnlyList<PanProduct> Products, PanSampleStore? Sample) ReadProducts(DateOnly today, int weeks = DefaultWeeks)
    {
        var from = today.AddDays(-7 * weeks);
        return Run("판매박사 상품 목록 읽기", (conn, tx) =>
        {
            var master = ReadMaster(conn, tx);

            var recent = new Dictionary<long, (string Name, int Lines, DateOnly Last)>();
            using (var cmd = conn.CreateCommand())
            {
                cmd.Transaction = tx;
                cmd.CommandText = """
                    SELECT JAEPUMCOUNT, CAST(JAEPUMNAME AS VARCHAR(100) CHARACTER SET OCTETS), COUNT(*), MAX(PANMAEDATE)
                      FROM PANMAE
                     WHERE PANMAEDATE >= @from AND PANMAEDATE < @to AND JAEPUMCOUNT IS NOT NULL
                     GROUP BY 1, 2
                    """;
                AddRange(cmd, from, today.AddDays(1));
                using var r = cmd.ExecuteReader();
                while (r.Read())
                {
                    var id = Convert.ToInt64(r.GetValue(0));
                    var name = KoreanText.Decode(r.GetValue(1)).Trim();
                    var lines = Convert.ToInt32(r.GetValue(2));
                    var last = DateOnly.FromDateTime(r.GetDateTime(3));
                    if (recent.TryGetValue(id, out var cur))
                        recent[id] = (cur.Lines >= lines ? cur.Name : name, cur.Lines + lines, cur.Last > last ? cur.Last : last);
                    else
                        recent[id] = (name, lines, last);
                }
            }

            var products = master.Keys.Union(recent.Keys)
                .Select(id =>
                {
                    var has = recent.TryGetValue(id, out var rc);
                    var inMaster = master.TryGetValue(id, out var m);
                    // 이름은 상품 마스터 우선(전표에는 예전 이름이 남아 있을 수 있음)
                    var name = inMaster && m.Name.Length > 0 ? m.Name : (has ? rc.Name : "");
                    return new PanProduct(id, name, has ? rc.Lines : 0, has ? rc.Last : null, inMaster ? m.Barcode : null, inMaster);
                })
                .Where(p => p.Name.Length > 0)
                .OrderByDescending(p => p.RecentLines).ThenBy(p => p.Name, StringComparer.CurrentCulture)
                .ToList();

            var sample = ReadSlips(conn, tx, from, today.AddDays(1))
                .OrderByDescending(s => s.Date).ThenByDescending(s => s.Id)
                .Select(s => new PanSampleStore(s.Code, s.Name, s.Date))
                .FirstOrDefault();

            _log?.Info($"판매박사 상품 {products.Count}개 (최근 {weeks}주 판매 {products.Count(p => p.RecentLines > 0)}개)" +
                       (sample is null ? "" : $", 최근 세븐 입고 점포 {sample.StoreCode} {sample.StoreName} {sample.Date:yyyy-MM-dd}"));
            return ((IReadOnlyList<PanProduct>)products, sample);
        });
    }

    /// <summary>
    /// 판매박사 상품번호 → 세븐 바코드(품목코드 JAEPUMCODE). 품목코드가 빈 상품은 빠진다.
    /// 13자리 숫자가 아닌 값도 그대로 돌려준다(입고 입력 계획이 "13자리 숫자가 아니에요"로 알려 줌).
    /// </summary>
    public IReadOnlyDictionary<long, string> ReadBarcodes() =>
        Run("판매박사 품목코드(바코드) 읽기", (conn, tx) =>
        {
            var map = ReadMaster(conn, tx).Where(kv => kv.Value.Barcode is not null).ToDictionary(kv => kv.Key, kv => kv.Value.Barcode!);
            _log?.Info($"판매박사 품목코드(바코드) {map.Count}개");
            return (IReadOnlyDictionary<long, string>)map;
        });

    /// <summary>상품 마스터(JAEPUM) : 상품번호 → 이름, 품목코드(바코드).</summary>
    private static Dictionary<long, (string Name, string? Barcode)> ReadMaster(FbConnection conn, FbTransaction tx)
    {
        var map = new Dictionary<long, (string Name, string? Barcode)>();
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            SELECT JAEPUMCOUNT, CAST(JAEPUMNAME AS VARCHAR(100) CHARACTER SET OCTETS),
                   CAST(JAEPUMCODE AS VARCHAR(100) CHARACTER SET OCTETS)
              FROM JAEPUM
            """;
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            if (r.IsDBNull(0)) continue;
            var name = KoreanText.Decode(r.GetValue(1)).Trim();
            var code = ProductBarcodeRepository.Normalize(KoreanText.Decode(r.GetValue(2)));
            if (name.Length > 0 || code is not null) map[Convert.ToInt64(r.GetValue(0))] = (name, code);
        }
        return map;
    }

    /// <summary>한 점포 × 출고일의 입고 전표 품목을 읽는다. 전표가 없으면 Lines가 빈 목록.</summary>
    public PanStoreDayItems ReadStoreDay(string storeCode, DateOnly shipDate)
    {
        var want = ReconcileRules.CodeKey(storeCode);
        return Run($"판매박사 품목 읽기 ({want} {shipDate:yyyy-MM-dd})", (conn, tx) =>
            ReadOne(conn, tx, ReadSlips(conn, tx, shipDate, shipDate.AddDays(1)), want, TradeKind.입고, shipDate, log: true));
    }

    /// <summary>
    /// 여러 점포 × 구분 × 출고일의 전표 품목을 DB를 한 번 열어 읽는다 (일정산 상세 저장, 2026-12-11).
    /// 결과는 요청 순서대로. 전표가 없으면 빈 품목.
    /// </summary>
    public IReadOnlyList<PanStoreDayItems> ReadStoreDays(IReadOnlyCollection<(string StoreCode, TradeKind Kind, DateOnly Date)> wants)
    {
        if (wants.Count == 0) return [];
        return Run($"판매박사 품목 읽기 ({wants.Count}건)", (conn, tx) =>
        {
            var from = wants.Min(w => w.Date);
            var to = wants.Max(w => w.Date).AddDays(1);
            var all = ReadSlips(conn, tx, from, to, includeReturns: true);
            var result = wants.Select(w => ReadOne(conn, tx, all, ReconcileRules.CodeKey(w.StoreCode), w.Kind, w.Date, log: false)).ToList();
            _log?.Info($"판매박사 품목 {wants.Count}건 읽음 : 전표 {result.Sum(r => r.SlipCount)}장, 품목 {result.Sum(r => r.Lines.Count)}줄");
            return (IReadOnlyList<PanStoreDayItems>)result;
        });
    }

    private PanStoreDayItems ReadOne(FbConnection conn, FbTransaction tx, List<Slip> all, string want, TradeKind kind, DateOnly shipDate, bool log)
    {
        {
            var slips = all.Where(s => s.Code == want && s.Date == shipDate && (kind == TradeKind.입고 ? s.Pay > 0 : s.Pay < 0)).ToList();
            var lines = new List<PanSlipLine>();
            if (slips.Count > 0)
            {
                using var cmd = conn.CreateCommand();
                cmd.Transaction = tx;
                // 전표 번호는 DB에서 읽은 정수라 그대로 넣어도 안전하다
                cmd.CommandText = $"""
                    SELECT JAEPUMPANMAETOPCOUNT, JAEPUMCOUNT, CAST(JAEPUMNAME AS VARCHAR(100) CHARACTER SET OCTETS),
                           SURANG, DANGA, PANMAEPAY
                      FROM PANMAE
                     WHERE JAEPUMPANMAETOPCOUNT IN ({string.Join(",", slips.Select(s => s.Id))})
                     ORDER BY JAEPUMPANMAETOPCOUNT, JAEPUMPANMAECOUNT
                    """;
                using var r = cmd.ExecuteReader();
                while (r.Read())
                {
                    lines.Add(new PanSlipLine(
                        Convert.ToInt64(r.GetValue(0)),
                        r.IsDBNull(1) ? null : Convert.ToInt64(r.GetValue(1)),
                        KoreanText.Decode(r.GetValue(2)).Trim(),
                        Dec(r, 3), Dec(r, 4), Dec(r, 5)));
                }
            }
            var name = slips.FirstOrDefault()?.Name ?? "";
            var result = new PanStoreDayItems(want, name, shipDate, slips.Count, slips.Sum(s => s.Pay), lines) { Kind = kind };
            if (log) _log?.Info($"판매박사 품목 {want} {name} {shipDate:yyyy-MM-dd}: {kind} 전표 {slips.Count}장 {result.SlipTotal:N0}원, 품목 {lines.Count}줄");
            return result;
        }
    }

    /// <summary>
    /// [from, toInclusive] 세븐일레븐 판매 전표의 거래명세서 인쇄 표시(PANMAETOP.T32LOGI = "Ok")를 점포 × 구분 × 출고일로 센다
    /// (일정산 조회 '출력' 칸, 2026-12-17 사용자 요청). 읽기만 한다.
    /// </summary>
    public IReadOnlyDictionary<(string Code, TradeKind Kind, DateOnly Date), PanPrintMark> ReadPrintMarks(DateOnly from, DateOnly toInclusive)
        => Run("판매박사 거래명세서 인쇄 표시 읽기", (conn, tx) =>
        {
            using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = """
                SELECT CAST(GOGAEK_NAME AS VARCHAR(50) CHARACTER SET OCTETS),
                       CAST(GOGUBUN     AS VARCHAR(30) CHARACTER SET OCTETS),
                       CAST(JUNPU_GUBUN AS VARCHAR(20) CHARACTER SET OCTETS),
                       PANMAEPAY, PANMAEDATE, CAST(T32LOGI AS VARCHAR(20) CHARACTER SET OCTETS)
                  FROM PANMAETOP
                 WHERE PANMAEDATE >= @from AND PANMAEDATE < @to
                """;
            AddRange(cmd, from, toInclusive.AddDays(1));
            var marks = new Dictionary<(string, TradeKind, DateOnly), PanPrintMark>();
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                if (!KoreanText.Decode(r.GetValue(2)).Replace(" ", "").Contains("판매")) continue;
                if (!ReconcileRules.IncludeVendor(KoreanText.Decode(r.GetValue(1)))) continue;
                var pay = Dec(r, 3);
                if (pay == 0) continue;   // 일정산과 같은 규칙 : 0보다 크면 입고, 음수면 반품
                var (code, _) = ReconcileRules.SplitStore(KoreanText.Decode(r.GetValue(0)));
                if (code.StartsWith("코드없음:", StringComparison.Ordinal)) continue;
                bool printed = !r.IsDBNull(5) && KoreanText.Decode(r.GetValue(5)).Trim().Equals("Ok", StringComparison.OrdinalIgnoreCase);
                var key = (code, pay > 0 ? TradeKind.입고 : TradeKind.반품, DateOnly.FromDateTime(r.GetDateTime(4)));
                var cur = marks.GetValueOrDefault(key) ?? new PanPrintMark(0, 0);
                marks[key] = new PanPrintMark(cur.Printed + (printed ? 1 : 0), cur.Total + 1);
            }
            _log?.Info($"판매박사 거래명세서 인쇄 표시 {from:yyyy-MM-dd} ~ {toInclusive:yyyy-MM-dd} : 점포×구분×날짜 {marks.Count}건, " +
                       $"전표 {marks.Values.Sum(m => m.Total)}장 중 인쇄 {marks.Values.Sum(m => m.Printed)}장");
            return (IReadOnlyDictionary<(string, TradeKind, DateOnly), PanPrintMark>)marks;
        });

    /// <summary>점포 코드를 읽기 키 모양으로(일정산 결과 행의 점포 코드 → <see cref="ReadPrintMarks"/> 키).</summary>
    public static string CodeKey(string storeCode) => ReconcileRules.CodeKey(storeCode);

    private sealed record Slip(long Id, string Code, string Name, DateOnly Date, decimal Pay);

    /// <summary>[from, to) 세븐일레븐 판매 전표 중 금액이 0보다 큰 것(= 일정산의 판매박사 입고). includeReturns면 음수(반품)도.</summary>
    private static List<Slip> ReadSlips(FbConnection conn, FbTransaction tx, DateOnly from, DateOnly toExclusive, bool includeReturns = false)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            SELECT JAEPUMPANMAETOPCOUNT,
                   CAST(GOGAEK_NAME AS VARCHAR(50) CHARACTER SET OCTETS),
                   CAST(GOGUBUN     AS VARCHAR(30) CHARACTER SET OCTETS),
                   CAST(JUNPU_GUBUN AS VARCHAR(20) CHARACTER SET OCTETS),
                   PANMAEPAY, PANMAEDATE
              FROM PANMAETOP
             WHERE PANMAEDATE >= @from AND PANMAEDATE < @to
            """;
        AddRange(cmd, from, toExclusive);
        var list = new List<Slip>();
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            if (r.IsDBNull(0)) continue;
            if (!KoreanText.Decode(r.GetValue(3)).Replace(" ", "").Contains("판매")) continue;
            if (!ReconcileRules.IncludeVendor(KoreanText.Decode(r.GetValue(2)))) continue;
            var pay = Dec(r, 4);
            if (pay == 0 || (pay < 0 && !includeReturns)) continue;   // 일정산과 같은 규칙 : 금액 0보다 크면 입고, 음수면 반품
            var (code, name) = ReconcileRules.SplitStore(KoreanText.Decode(r.GetValue(1)));
            if (code.StartsWith("코드없음:", StringComparison.Ordinal)) continue;
            list.Add(new Slip(Convert.ToInt64(r.GetValue(0)), code, name, DateOnly.FromDateTime(r.GetDateTime(5)), pay));
        }
        return list;
    }

    private static void AddRange(FbCommand cmd, DateOnly from, DateOnly toExclusive)
    {
        cmd.Parameters.Add("@from", FbDbType.TimeStamp).Value = from.ToDateTime(TimeOnly.MinValue);
        cmd.Parameters.Add("@to", FbDbType.TimeStamp).Value = toExclusive.ToDateTime(TimeOnly.MinValue);
    }

    private static decimal Dec(FbDataReader r, int i) => r.IsDBNull(i) ? 0m : Convert.ToDecimal(r.GetValue(i));

    private T Run<T>(string what, Func<FbConnection, FbTransaction, T> body)
    {
        var src = _opt.Check();
        try
        {
            using var conn = new FbConnection(PanmaeConnection.BuildConnectionString(_opt));
            conn.Open();
            using var tx = PanmaeConnection.BeginReadOnly(conn);
            var result = body(conn, tx);
            tx.Commit();
            return result;
        }
        catch (FbException ex)
        {
            _log?.Error($"{what} 실패: {src.FullName}", ex);
            throw new PanmaeReadException(
                "판매박사 DB를 읽지 못했습니다.\n" +
                _opt.OpenFailHint +
                $"({src.FullName})", ex);
        }
    }
}
