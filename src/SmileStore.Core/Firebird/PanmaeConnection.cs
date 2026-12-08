using FirebirdSql.Data.FirebirdClient;

namespace SmileStore.Core.Firebird;

/// <summary>판매박사 DB(Firebird 2.5 Embedded, Dialect 1, 문자셋 NONE) 연결 공통 설정.</summary>
internal static class PanmaeConnection
{
    public static string BuildConnectionString(string dbPath, string? clientLibrary)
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
        if (!string.IsNullOrWhiteSpace(clientLibrary))
            b.ClientLibrary = clientLibrary;
        return b.ToString();
    }

    /// <summary>읽기 전용 트랜잭션 (판매박사 자료를 바꾸지 않음).</summary>
    public static FbTransaction BeginReadOnly(FbConnection conn) =>
        conn.BeginTransaction(new FbTransactionOptions
        {
            TransactionBehavior = FbTransactionBehavior.Read | FbTransactionBehavior.ReadCommitted
                                | FbTransactionBehavior.RecVersion | FbTransactionBehavior.NoWait,
        });
}
