using FirebirdSql.Data.FirebirdClient;
using SmileStore.Core.Logging;
using SmileStore.Core.Reconcile;

namespace SmileStore.Core.Firebird;

/// <summary>판매박사 DB 읽기 설정.</summary>
public sealed class PanmaeDbOptions
{
    /// <summary>사무 PC 판매박사 DB 경로(원본). 원본은 열지 않고 복사본만 조회한다.</summary>
    public required string SourceDbPath { get; init; }

    /// <summary>복사본을 둘 임시 폴더.</summary>
    public required string TempDir { get; init; }

    /// <summary>Firebird 2.5 Embedded 클라이언트(fbembed.dll) 경로. 비우면 기본 탐색.</summary>
    public string? ClientLibrary { get; init; }

    /// <summary>복사 실패 시 재시도 횟수.</summary>
    public int CopyRetries { get; init; } = 2;
}

/// <summary>판매박사 DB 읽기 중 사용자 안내용 예외.</summary>
public sealed class PanmaeReadException : Exception
{
    public PanmaeReadException(string message, Exception? inner = null) : base(message, inner) { }
}

/// <summary>
/// 사무 PC 판매박사 DB(Firebird 2.5 Embedded)를 읽어 대사 입력(PanRow)으로 변환한다.
/// 원본은 열지 않고 임시 폴더로 복사한 복사본을 Embedded로 연다(plan 3.2, analysis 5.6).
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

    /// <summary>원본 DB의 수정 시각(정산 결과에 '어느 시점 DB로 정산했는지' 표시용).</summary>
    public DateTime GetSourceModified() => File.GetLastWriteTime(_opt.SourceDbPath);

    /// <summary>
    /// 지정한 날짜의 세븐일레븐 판매 전표를 읽는다.
    /// 복사 → 연결·조회 테스트 → 실패 시 재복사, 그래도 실패하면 안내.
    /// </summary>
    public IReadOnlyList<PanRow> ReadForDate(DateOnly date)
    {
        var copyPath = CopyForRead();
        try
        {
            return Query(copyPath, date);
        }
        finally
        {
            TryDelete(copyPath);
        }
    }

    /// <summary>원본을 임시 폴더로 복사하고 열어볼 수 있는지 확인한다. 복사본 경로를 반환.</summary>
    private string CopyForRead()
    {
        if (!File.Exists(_opt.SourceDbPath))
            throw new PanmaeReadException($"판매박사 DB 파일을 찾을 수 없습니다.\n{_opt.SourceDbPath}");

        Directory.CreateDirectory(_opt.TempDir);
        var copyPath = Path.Combine(_opt.TempDir,
            $"panmae_{DateTime.Now:yyyyMMdd_HHmmss_fff}.fdb");

        Exception? last = null;
        for (int attempt = 0; attempt <= _opt.CopyRetries; attempt++)
        {
            try
            {
                CopyFileSharing(_opt.SourceDbPath, copyPath);
                TestOpen(copyPath); // 복사 도중 파일이면 손상 DB로 인식됨 → 예외
                _log?.Info($"판매박사 DB 복사·연결 확인: {copyPath}");
                return copyPath;
            }
            catch (Exception ex)
            {
                last = ex;
                _log?.Warn($"판매박사 DB 복사/연결 실패({attempt + 1}회): {ex.Message}");
                TryDelete(copyPath);
                Thread.Sleep(500);
            }
        }

        throw new PanmaeReadException(
            "판매박사 DB를 읽지 못했습니다.\n" +
            "판매박사가 저장 중일 수 있으니 판매박사를 잠시 닫은 뒤 다시 시도해 주세요.", last);
    }

    /// <summary>판매박사가 열고 있어도 읽을 수 있도록 FileShare.ReadWrite로 복사한다.</summary>
    private static void CopyFileSharing(string source, string dest)
    {
        using var src = new FileStream(source, FileMode.Open, FileAccess.Read,
            FileShare.ReadWrite, 1024 * 1024, FileOptions.SequentialScan);
        using var dst = new FileStream(dest, FileMode.Create, FileAccess.Write,
            FileShare.None, 1024 * 1024, FileOptions.SequentialScan);
        src.CopyTo(dst, 1024 * 1024);
    }

    private void TestOpen(string dbPath)
    {
        using var conn = new FbConnection(BuildConnectionString(dbPath));
        conn.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT 1 FROM RDB$DATABASE";
        cmd.ExecuteScalar();
    }

    private IReadOnlyList<PanRow> Query(string dbPath, DateOnly date)
    {
        var rows = new List<PanRow>();
        var from = date.ToDateTime(TimeOnly.MinValue);
        var to = from.AddDays(1);

        using var conn = new FbConnection(BuildConnectionString(dbPath));
        conn.Open();
        using var cmd = conn.CreateCommand();
        // 한글 리터럴(Charset NONE 파라미터) 인코딩 문제를 피하려고 업체구분/전표구분은
        // 코드에서 거르고, 날짜(숫자형)만 파라미터로 건다.
        cmd.CommandText = """
            SELECT GOGAEK_NAME, GOGUBUN, JUNPU_GUBUN, PANMAEPAY, PANMAEDATE
              FROM PANMAETOP
             WHERE PANMAEDATE >= @from AND PANMAEDATE < @to
            """;
        cmd.Parameters.Add("@from", FbDbType.TimeStamp).Value = from;
        cmd.Parameters.Add("@to", FbDbType.TimeStamp).Value = to;

        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            var junpu = KoreanText.Decode(r.GetValue(2)).Replace(" ", "");
            if (!junpu.Contains("판매")) continue; // "판 매"만 대상

            var name = KoreanText.Decode(r.GetValue(0));
            var vendor = KoreanText.Decode(r.GetValue(1));
            var pay = r.IsDBNull(3) ? 0m : Convert.ToDecimal(r.GetValue(3));
            var panmaeDate = r.GetDateTime(4);

            rows.Add(new PanRow(name, pay, DateOnly.FromDateTime(panmaeDate), vendor));
        }
        _log?.Info($"판매박사 전표 {rows.Count}건 읽음 ({date:yyyy-MM-dd})");
        return rows;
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

    private static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch { /* 무시 */ }
    }
}
