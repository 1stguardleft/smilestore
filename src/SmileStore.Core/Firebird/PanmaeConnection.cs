using FirebirdSql.Data.FirebirdClient;

namespace SmileStore.Core.Firebird;

/// <summary>판매박사 DB 접속 시험 (설정 화면용 공개 창구).</summary>
public static class PanmaeDbTester
{
    /// <summary>열어서 마지막 판매 전표 날짜와 전표 수를 읽는다(읽기만). 실패하면 PanmaeReadException.</summary>
    public static (DateOnly? LastSlip, long Slips) Test(PanmaeDbOptions opt) => PanmaeConnection.Test(opt);
}

/// <summary>판매박사 DB(Firebird 2.5, Dialect 1, 문자셋 NONE) 연결 공통 설정. 파일(Embedded) 또는 서버 접속.</summary>
internal static class PanmaeConnection
{
    public static string BuildConnectionString(PanmaeDbOptions opt)
    {
        if (opt.Server is { } sv)
        {
            // 서버 접속 : 관리 코드 클라이언트라 fbclient.dll이 필요 없음
            return new FbConnectionStringBuilder
            {
                ServerType = FbServerType.Default,
                DataSource = sv.Host,
                Port = sv.Port,
                Database = sv.Database,
                UserID = sv.User,
                Password = sv.Password,
                Dialect = 1,
                Charset = "NONE",
                Pooling = false,
                ConnectionTimeout = 10,
            }.ToString();
        }
        var b = new FbConnectionStringBuilder
        {
            ServerType = FbServerType.Embedded,
            UserID = "SYSDBA",
            Password = "masterkey",
            Database = new FileInfo(opt.SourceDbPath).FullName,
            Dialect = 1,
            Charset = "NONE",
            Pooling = false,
        };
        if (!string.IsNullOrWhiteSpace(opt.ClientLibrary))
            b.ClientLibrary = opt.ClientLibrary;
        return b.ToString();
    }

    /// <summary>
    /// 접속 시험 (설정 화면 [접속 시험]) : 열어서 마지막 판매 전표 날짜와 전표 수를 읽는다. 읽기만 함.
    /// 실패하면 PanmaeReadException(쉬운 안내 + 원래 오류).
    /// </summary>
    public static (DateOnly? LastSlip, long Slips) Test(PanmaeDbOptions opt)
    {
        opt.Check();
        try
        {
            using var conn = new FbConnection(BuildConnectionString(opt));
            conn.Open();
            using var tx = BeginReadOnly(conn);
            using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = "SELECT MAX(PANMAEDATE), COUNT(*) FROM PANMAETOP";
            using var r = cmd.ExecuteReader();
            r.Read();
            DateOnly? last = r.IsDBNull(0) ? null : DateOnly.FromDateTime(Convert.ToDateTime(r.GetValue(0)));
            long n = r.IsDBNull(1) ? 0 : Convert.ToInt64(r.GetValue(1));
            tx.Commit();
            return (last, n);
        }
        catch (FbException ex)
        {
            throw new PanmaeReadException($"판매박사 DB에 접속하지 못했습니다.\n{opt.OpenFailHint}\n({opt.SourceDbPath})\n\n오류 : {ex.Message}", ex);
        }
    }

    /// <summary>
    /// 서버에 짧게 접속해 본다(작업 시작 때, requirement 5.3). 표를 읽지 않고 접속·DB 열기만 확인한다.
    /// 되면 null, 안 되면 쉬운 이유와 로그용 원문.
    /// </summary>
    public static PanmaeProbeFailure? Probe(PanmaeDbOptions opt)
    {
        try
        {
            using var conn = new FbConnection(BuildConnectionString(opt));
            conn.Open();
            using var tx = BeginReadOnly(conn);
            using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = "SELECT 1 FROM RDB$DATABASE";
            cmd.ExecuteScalar();
            tx.Commit();
            return null;
        }
        catch (Exception ex)
        {
            int? code = null;
            var text = new List<string>();
            for (var e = ex; e is not null; e = e.InnerException)
            {
                if (e is FbException fb && code is null && fb.ErrorCode != 0) code = fb.ErrorCode;
                text.Add(e.Message);
            }
            var all = string.Join(" / ", text);
            return new PanmaeProbeFailure(PanmaeAccess.Describe(code, all), $"{(code is { } c ? $"[{c}] " : "")}{all}");
        }
    }

    /// <summary>읽기 전용 트랜잭션 (판매박사 자료를 바꾸지 않음).</summary>
    public static FbTransaction BeginReadOnly(FbConnection conn) =>
        conn.BeginTransaction(new FbTransactionOptions
        {
            TransactionBehavior = FbTransactionBehavior.Read | FbTransactionBehavior.ReadCommitted
                                | FbTransactionBehavior.RecVersion | FbTransactionBehavior.NoWait,
        });
}
