using FirebirdSql.Data.FirebirdClient;
using SmileStore.Core.Logging;
using SmileStore.Core.Reconcile;

namespace SmileStore.Core.Firebird;

/// <summary>판매박사 DB 읽기 설정.</summary>
public sealed class PanmaeDbOptions
{
    /// <summary>판매박사 DB 경로. 복사하지 않고 이 파일을 그대로 연다.</summary>
    public required string SourceDbPath { get; init; }

    /// <summary>Firebird 2.5 Embedded 클라이언트(fbembed.dll) 경로. 비우면 기본 탐색.</summary>
    public string? ClientLibrary { get; init; }
}

/// <summary>판매박사 DB 읽기 중 사용자 안내용 예외.</summary>
public sealed class PanmaeReadException : Exception
{
    public PanmaeReadException(string message, Exception? inner = null) : base(message, inner) { }
}

/// <summary>
/// 판매박사 DB(Firebird 2.5 Embedded)를 읽어 대사 입력(PanRow)으로 변환한다.
/// 임시 폴더로 복사하지 않고 DB 파일을 그 자리에서 읽기 전용 트랜잭션으로 연다
/// (운영: 일정산 직전 메인 PC에서 가져온 판매박사 DATA 경로의 DB, 사용자 결정 2026-12-06).
/// Dialect=1, Charset=NONE으로 연결하고 한글은 CP949로 복원한다.
/// </summary>
public sealed class PanmaeDbReader
{
    private readonly PanmaeDbOptions _opt;
    private readonly AppLog? _log;

    public PanmaeDbReader(PanmaeDbOptions options, AppLog? log = null)
    {
        _opt = options;
        _log = log;
    }

    /// <summary>직전 ReadForDate가 0건이었을 때, 그 DB의 마지막 전표 날짜(진단용). 그 외에는 null.</summary>
    public DateOnly? LastSlipDate { get; private set; }

    /// <summary>읽는 DB 경로.</summary>
    public string SourceDbPath => _opt.SourceDbPath;

    /// <summary>DB의 수정 시각(정산 결과에 '어느 시점 DB로 정산했는지' 표시용).</summary>
    public DateTime GetSourceModified() => File.GetLastWriteTime(_opt.SourceDbPath);

    /// <summary>지정한 날짜의 판매 전표를 DB 파일에서 바로 읽는다.</summary>
    public IReadOnlyList<PanRow> ReadForDate(DateOnly date)
    {
        LastSlipDate = null;
        var src = new FileInfo(_opt.SourceDbPath);
        if (!src.Exists)
            throw new PanmaeReadException($"판매박사 DB 파일을 찾을 수 없습니다.\n{_opt.SourceDbPath}");
        _log?.Info($"판매박사 DB 읽기: {src.FullName} (수정 {src.LastWriteTime:yyyy-MM-dd HH:mm}, {src.Length / 1024.0 / 1024.0:N1} MB)");

        try
        {
            using var conn = new FbConnection(BuildConnectionString(src.FullName));
            conn.Open();
            // 읽기 전용 트랜잭션 (전표를 바꾸지 않음)
            using var tx = conn.BeginTransaction(new FbTransactionOptions
            {
                TransactionBehavior = FbTransactionBehavior.Read | FbTransactionBehavior.ReadCommitted
                                    | FbTransactionBehavior.RecVersion | FbTransactionBehavior.NoWait,
            });

            var rows = Query(conn, tx, date, date.AddDays(1), $"{date:yyyy-MM-dd}");
            if (rows.Count == 0)
            {
                // 0건이면 오래된 DB를 읽은 것인지 알 수 있도록 마지막 전표 날짜를 남긴다
                LastSlipDate = QueryLastSlipDate(conn, tx);
                _log?.Warn($"판매박사 전표 0건 ({date:yyyy-MM-dd}) - 이 DB의 마지막 전표 날짜: {LastSlipDate:yyyy-MM-dd}, DB {src.FullName}");
            }
            tx.Commit();
            return rows;
        }
        catch (FbException ex)
        {
            _log?.Error($"판매박사 DB 열기/조회 실패: {src.FullName}", ex);
            throw new PanmaeReadException(
                "판매박사 DB를 읽지 못했습니다.\n" +
                "이 PC에서 판매박사가 켜져 있으면 닫은 뒤 다시 실행해 주세요.\n" +
                $"({src.FullName})", ex);
        }
    }

    /// <summary>
    /// 누적 일정산용(요구사항 5.1) : 정산일 전날까지 세븐일레븐 판매 전표가 있는 마지막 출고일을 기준 출고일로 정하고,
    /// 그달 1일 ~ 기준 출고일의 전표를 읽는다. 정산일 전 약 두 달 안에 전표가 없으면 안내 예외.
    /// </summary>
    public (ClosePeriod period, IReadOnlyList<PanRow> rows) ReadForClose(DateOnly settleDate)
    {
        LastSlipDate = null;
        var src = new FileInfo(_opt.SourceDbPath);
        if (!src.Exists)
            throw new PanmaeReadException($"판매박사 DB 파일을 찾을 수 없습니다.\n{_opt.SourceDbPath}");
        _log?.Info($"판매박사 DB 읽기: {src.FullName} (수정 {src.LastWriteTime:yyyy-MM-dd HH:mm}, {src.Length / 1024.0 / 1024.0:N1} MB)");

        try
        {
            using var conn = new FbConnection(BuildConnectionString(src.FullName));
            conn.Open();
            using var tx = conn.BeginTransaction(new FbTransactionOptions
            {
                TransactionBehavior = FbTransactionBehavior.Read | FbTransactionBehavior.ReadCommitted
                                    | FbTransactionBehavior.RecVersion | FbTransactionBehavior.NoWait,
            });

            // 기준 출고일은 정산일 전날 이전 62일 안에서 찾고, 그달 1일까지 덮도록 95일을 한 번에 읽는다
            var from = settleDate.AddDays(-95);
            var all = Query(conn, tx, from, settleDate, $"{from:yyyy-MM-dd} ~ {settleDate.AddDays(-1):yyyy-MM-dd}");
            var seven = all.Where(r => !string.IsNullOrWhiteSpace(r.StoreName) && ReconcileEngine.IncludeVendor(r.Vendor)).ToList();
            var baseDate = ClosePeriod.FindBaseShipDate(seven.Select(r => r.Date), settleDate);
            if (baseDate is not { } b || b < settleDate.AddDays(-62))
            {
                LastSlipDate = QueryLastSlipDate(conn, tx);
                tx.Commit();
                _log?.Warn($"기준 출고일을 찾지 못함 (정산일 {settleDate:yyyy-MM-dd}) - 이 DB의 마지막 전표 날짜: {LastSlipDate:yyyy-MM-dd}, DB {src.FullName}");
                var last = LastSlipDate is { } l ? $"{l:yyyy-MM-dd}" : "알 수 없음";
                throw new PanmaeReadException(
                    $"정산일({settleDate:M월 d일}) 전에 세븐일레븐 판매 전표가 없어 정산할 출고일을 찾지 못했습니다.\n\n" +
                    $"읽은 DB : {src.FullName}\n" +
                    $"DB 수정 시각 : {src.LastWriteTime:yyyy-MM-dd HH:mm}\n" +
                    $"이 DB의 마지막 전표 날짜 : {last}\n\n" +
                    "정산일을 확인하거나, 메인 PC의 최신 DB를 가져왔는지 확인해 주세요.");
            }
            tx.Commit();

            var period = new ClosePeriod(settleDate, b);
            var rows = all.Where(r => period.InPan(r.Date)).ToList();
            _log?.Info($"기준 출고일 {b:yyyy-MM-dd} → 판매박사 {period.PanFrom:M/d}~{period.PanTo:M/d} 전표 {rows.Count}건 " +
                       $"(세븐 {rows.Count(r => ReconcileEngine.IncludeVendor(r.Vendor))}건), 합계 {rows.Sum(r => r.Amount):N0}원");
            return (period, rows);
        }
        catch (FbException ex)
        {
            _log?.Error($"판매박사 DB 열기/조회 실패: {src.FullName}", ex);
            throw new PanmaeReadException(
                "판매박사 DB를 읽지 못했습니다.\n" +
                "이 PC에서 판매박사가 켜져 있으면 닫은 뒤 다시 실행해 주세요.\n" +
                $"({src.FullName})", ex);
        }
    }

    /// <summary>[from, toExclusive) 출고일의 판매 전표를 읽는다.</summary>
    private IReadOnlyList<PanRow> Query(FbConnection conn, FbTransaction tx, DateOnly fromDate, DateOnly toExclusive, string label)
    {
        var rows = new List<PanRow>();
        var from = fromDate.ToDateTime(TimeOnly.MinValue);
        var to = toExclusive.ToDateTime(TimeOnly.MinValue);

        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        // 한글 칸은 OCTETS로 바꿔 원래 바이트(CP949) 그대로 받는다.
        // Charset NONE 문자열은 FirebirdClient가 'PC의 Windows 기본 코드페이지'로 해석하므로
        // 한국어 Windows(949)와 영문 Windows(1252)에서 결과가 달라진다(사무 PC 0건 원인, 2026-12-06).
        // 업체구분/전표구분은 코드에서 거르고, 날짜(숫자형)만 파라미터로 건다.
        cmd.CommandText = """
            SELECT CAST(GOGAEK_NAME AS VARCHAR(50) CHARACTER SET OCTETS),
                   CAST(GOGUBUN     AS VARCHAR(30) CHARACTER SET OCTETS),
                   CAST(JUNPU_GUBUN AS VARCHAR(20) CHARACTER SET OCTETS),
                   PANMAEPAY, PANMAEDATE
              FROM PANMAETOP
             WHERE PANMAEDATE >= @from AND PANMAEDATE < @to
            """;
        cmd.Parameters.Add("@from", FbDbType.TimeStamp).Value = from;
        cmd.Parameters.Add("@to", FbDbType.TimeStamp).Value = to;

        // 0건·건수 이상 원인 파악용: 그 날짜 전체 전표 수와 제외된 전표구분별 건수를 남긴다
        int total = 0;
        var skipped = new Dictionary<string, int>();
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            total++;
            var junpu = KoreanText.Decode(r.GetValue(2)).Replace(" ", "");
            if (!junpu.Contains("판매")) // "판 매"만 대상
            {
                var key = junpu.Length == 0 ? "(빈 값)" : junpu;
                skipped[key] = skipped.GetValueOrDefault(key) + 1;
                continue;
            }

            var name = KoreanText.Decode(r.GetValue(0));
            var vendor = KoreanText.Decode(r.GetValue(1));
            var pay = r.IsDBNull(3) ? 0m : Convert.ToDecimal(r.GetValue(3));
            var panmaeDate = r.GetDateTime(4);

            rows.Add(new PanRow(name, pay, DateOnly.FromDateTime(panmaeDate), vendor));
        }
        var skippedText = skipped.Count == 0 ? "없음"
            : string.Join(", ", skipped.OrderByDescending(k => k.Value).Select(k => $"{k.Key} {k.Value}건"));
        _log?.Info($"판매박사 전표 {rows.Count}건 읽음 ({label}) — 그 기간 전체 {total}건, 판매 아님 제외: {skippedText}");
        if (rows.Count > 0)
            _log?.Info($"판매박사 판매 합계 {rows.Sum(x => x.Amount):N0}원, 업체구분: " +
                       string.Join(", ", rows.GroupBy(x => string.IsNullOrEmpty(x.Vendor) ? "(빈 값)" : x.Vendor)
                                             .Select(g => $"{g.Key} {g.Count()}건")));
        return rows;
    }

    private DateOnly? QueryLastSlipDate(FbConnection conn, FbTransaction tx)
    {
        try
        {
            using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = "SELECT MAX(PANMAEDATE) FROM PANMAETOP";
            var v = cmd.ExecuteScalar();
            return v is DateTime dt ? DateOnly.FromDateTime(dt) : null;
        }
        catch (Exception ex)
        {
            _log?.Warn($"마지막 전표 날짜 조회 실패: {ex.Message}");
            return null;
        }
    }

    private string BuildConnectionString(string dbPath)
    {
        var b = new FbConnectionStringBuilder
        {
            ServerType = FbServerType.Embedded,
            UserID = "SYSDBA",
            Password = "masterkey",
            Database = dbPath,
            Dialect = 1,
            Charset = "NONE",
            Pooling = false,
        };
        if (!string.IsNullOrWhiteSpace(_opt.ClientLibrary))
            b.ClientLibrary = _opt.ClientLibrary;
        return b.ToString();
    }
}
