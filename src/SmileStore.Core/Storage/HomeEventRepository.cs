namespace SmileStore.Core.Storage;

/// <summary>홈 달력의 일정(세무/메모/기타).</summary>
public sealed record HomeEvent
{
    public long Id { get; init; }
    public required DateOnly Date { get; init; }
    public required string Kind { get; init; }   // 세무 / 메모 / 기타
    public required string Content { get; init; }
    public bool RepeatMonthly { get; init; }
}

/// <summary>홈 달력 일정(세무·메모) 저장소. 매달 반복 일정은 같은 '일'에 매달 표시한다.</summary>
public sealed class HomeEventRepository
{
    private readonly SmileDatabase _db;

    public HomeEventRepository(SmileDatabase db) => _db = db;

    public long Add(DateOnly date, string kind, string content, bool repeatMonthly)
    {
        using var conn = _db.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT INTO home_event (event_date, kind, content, repeat_monthly, created_at)
            VALUES ($d, $k, $c, $r, $t);
            SELECT last_insert_rowid();
            """;
        cmd.Parameters.AddWithValue("$d", date.ToString("yyyy-MM-dd"));
        cmd.Parameters.AddWithValue("$k", kind);
        cmd.Parameters.AddWithValue("$c", content);
        cmd.Parameters.AddWithValue("$r", repeatMonthly ? 1 : 0);
        cmd.Parameters.AddWithValue("$t", DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
        return (long)cmd.ExecuteScalar()!;
    }

    /// <summary>일정 고치기(종류·내용·매달 반복). 날짜(반복 일정은 시작일)는 그대로 둔다.</summary>
    public void Update(long id, string kind, string content, bool repeatMonthly)
    {
        using var conn = _db.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "UPDATE home_event SET kind = $k, content = $c, repeat_monthly = $r WHERE id = $id";
        cmd.Parameters.AddWithValue("$k", kind);
        cmd.Parameters.AddWithValue("$c", content);
        cmd.Parameters.AddWithValue("$r", repeatMonthly ? 1 : 0);
        cmd.Parameters.AddWithValue("$id", id);
        cmd.ExecuteNonQuery();
    }

    public void Delete(long id)
    {
        using var conn = _db.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "DELETE FROM home_event WHERE id = $id";
        cmd.Parameters.AddWithValue("$id", id);
        cmd.ExecuteNonQuery();
    }

    /// <summary>해당 날짜에 표시할 일정(그 날짜의 단건 + 매달 반복 중 같은 '일').</summary>
    public IReadOnlyList<HomeEvent> GetForDate(DateOnly date)
    {
        using var conn = _db.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT id, event_date, kind, content, repeat_monthly FROM home_event
            WHERE (repeat_monthly = 0 AND event_date = $d)
               OR (repeat_monthly = 1 AND CAST(substr(event_date, 9, 2) AS INTEGER) = $day AND event_date <= $d)
            ORDER BY id
            """;
        cmd.Parameters.AddWithValue("$d", date.ToString("yyyy-MM-dd"));
        cmd.Parameters.AddWithValue("$day", date.Day);
        return ReadAll(cmd, date);
    }

    /// <summary>해당 월의 날짜별 일정 목록(달력 표시용).</summary>
    public Dictionary<DateOnly, List<HomeEvent>> GetForMonth(int year, int month)
    {
        var map = new Dictionary<DateOnly, List<HomeEvent>>();
        var first = new DateOnly(year, month, 1);
        var last = first.AddMonths(1).AddDays(-1);

        using var conn = _db.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT id, event_date, kind, content, repeat_monthly FROM home_event
            WHERE (repeat_monthly = 0 AND event_date BETWEEN $s AND $e)
               OR (repeat_monthly = 1 AND event_date <= $e)
            ORDER BY id
            """;
        cmd.Parameters.AddWithValue("$s", first.ToString("yyyy-MM-dd"));
        cmd.Parameters.AddWithValue("$e", last.ToString("yyyy-MM-dd"));
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            var baseDate = DateOnly.Parse(r.GetString(1));
            var ev = new HomeEvent
            {
                Id = r.GetInt64(0),
                Date = baseDate,
                Kind = r.GetString(2),
                Content = r.GetString(3),
                RepeatMonthly = r.GetInt32(4) != 0,
            };
            if (!ev.RepeatMonthly)
            {
                Put(map, baseDate, ev);
            }
            else
            {
                // 이 달에서 같은 '일'에 표시(그 달에 해당 일이 있을 때, 시작일 이후)
                int day = baseDate.Day;
                if (day <= DateTime.DaysInMonth(year, month))
                {
                    var d = new DateOnly(year, month, day);
                    if (d >= baseDate) Put(map, d, ev with { Date = d });
                }
            }
        }
        return map;
    }

    private static void Put(Dictionary<DateOnly, List<HomeEvent>> map, DateOnly d, HomeEvent ev)
    {
        if (!map.TryGetValue(d, out var list)) map[d] = list = [];
        list.Add(ev);
    }

    private static List<HomeEvent> ReadAll(Microsoft.Data.Sqlite.SqliteCommand cmd, DateOnly showDate)
    {
        var list = new List<HomeEvent>();
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            list.Add(new HomeEvent
            {
                Id = r.GetInt64(0),
                Date = showDate,
                Kind = r.GetString(2),
                Content = r.GetString(3),
                RepeatMonthly = r.GetInt32(4) != 0,
            });
        }
        return list;
    }
}
