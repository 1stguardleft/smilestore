namespace SmileStore.Core.Storage;

/// <summary>판매박사 DB 가져오기 이력 한 건.</summary>
public sealed record DbPullLogEntry
{
    public long Id { get; init; }
    public required DateTime PulledAt { get; init; }

    /// <summary>메인 PC DB 수정 시각·크기(연결 전에 실패하면 null).</summary>
    public DateTime? RemoteModified { get; init; }
    public long? RemoteSize { get; init; }

    /// <summary>가져오기 '전' 사무 PC DB 수정 시각·크기(파일이 없거나 확인 전에 실패하면 null).</summary>
    public DateTime? LocalModified { get; init; }
    public long? LocalSize { get; init; }

    /// <summary>성공 / 취소 / 실패</summary>
    public required string Result { get; init; }

    /// <summary>실패·취소 사유, 성공 시 백업 경로 등.</summary>
    public string? Message { get; init; }
}

/// <summary>
/// 판매박사 DB 가져오기 이력(db_pull_log). 일정산 때마다 가져오기를 하므로
/// 언제 어떤 메인 PC DB를 가져왔는지, 왜 실패했는지를 남겨 문제 추적에 쓴다.
/// </summary>
public sealed class DbPullLogRepository
{
    public const string ResultSuccess = "성공";
    public const string ResultCanceled = "취소";
    public const string ResultFailed = "실패";

    private const string TimeFormat = "yyyy-MM-dd HH:mm:ss";
    private readonly SmileDatabase _db;

    public DbPullLogRepository(SmileDatabase db) => _db = db;

    public long Add(DbPullLogEntry e)
    {
        using var conn = _db.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT INTO db_pull_log (pulled_at, remote_modified, remote_size, local_modified, local_size, result, message)
            VALUES ($at, $rm, $rs, $lm, $ls, $res, $msg);
            SELECT last_insert_rowid();
            """;
        cmd.Parameters.AddWithValue("$at", e.PulledAt.ToString(TimeFormat));
        cmd.Parameters.AddWithValue("$rm", (object?)e.RemoteModified?.ToString(TimeFormat) ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$rs", (object?)e.RemoteSize ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$lm", (object?)e.LocalModified?.ToString(TimeFormat) ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$ls", (object?)e.LocalSize ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$res", e.Result);
        cmd.Parameters.AddWithValue("$msg", (object?)e.Message ?? DBNull.Value);
        return (long)cmd.ExecuteScalar()!;
    }

    /// <summary>최근 이력(최신이 먼저).</summary>
    public IReadOnlyList<DbPullLogEntry> GetRecent(int count = 50)
    {
        using var conn = _db.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT id, pulled_at, remote_modified, remote_size, local_modified, local_size, result, message
              FROM db_pull_log ORDER BY id DESC LIMIT $n
            """;
        cmd.Parameters.AddWithValue("$n", count);
        var list = new List<DbPullLogEntry>();
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            list.Add(new DbPullLogEntry
            {
                Id = r.GetInt64(0),
                PulledAt = ParseTime(r.GetString(1))!.Value,
                RemoteModified = r.IsDBNull(2) ? null : ParseTime(r.GetString(2)),
                RemoteSize = r.IsDBNull(3) ? null : r.GetInt64(3),
                LocalModified = r.IsDBNull(4) ? null : ParseTime(r.GetString(4)),
                LocalSize = r.IsDBNull(5) ? null : r.GetInt64(5),
                Result = r.GetString(6),
                Message = r.IsDBNull(7) ? null : r.GetString(7),
            });
        }
        return list;
    }

    private static DateTime? ParseTime(string s) =>
        DateTime.TryParseExact(s, TimeFormat, null, System.Globalization.DateTimeStyles.None, out var d) ? d : null;
}
