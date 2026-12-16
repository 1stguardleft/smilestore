using System.Text.Json;
using SmileStore.Core.Stats;
using Xunit;

namespace SmileStore.Tests;

/// <summary>통계 › 종합 대시보드 자료 (2026-12-16) : 주소 → 지역, 화면에 넘길 자료 만들기.</summary>
public class StatsTests
{
    [Theory]
    [InlineData("서울특별시 송파구 양재대로 932", "서울 송파구")]
    [InlineData("서울 용산구 이촌동 300-153", "서울 용산구")]
    [InlineData("경기 광명시 철산동489-32", "경기 광명시")]
    [InlineData("경기도 수원시 장안구 정자동 1", "경기 수원시")]          // 일반구는 시로 합침(지도도 시 단위)
    [InlineData("인천광역시 남구 주안동 1", "인천 미추홀구")]             // 2018년 이름 바뀜
    [InlineData("인천 계양구 계산동 1", "인천 계양구")]
    [InlineData("부산광역시 중구 중앙동 1", null)]                        // 서울·경기·인천만
    [InlineData("마포구 서교동 351-9", null)]                              // 시·도가 없으면 모름
    [InlineData("", null)]
    [InlineData(null, null)]
    public void 주소에서_지역(string? address, string? expected)
    {
        Assert.Equal(expected, RegionKey.FromAddress(address));
    }

    private static readonly DateOnly Jan = new(2026, 1, 1);

    [Fact]
    public void 화면_자료_만들기()
    {
        var stores = new[]
        {
            new StatsStore(1, "가매장점", "10001", "기사A", "세븐일레븐", "서울특별시 강남구 역삼동 1"),
            new StatsStore(2, "나매장점", "10002", "", "개인편의점", null),
            new StatsStore(3, "판매없음점", "10003", "기사B", "세븐일레븐", null),   // 기간 안에 판매가 없으면 빠짐
        };
        var lines = new List<StatsLine>
        {
            new(1, Jan, 11, "야채/과일_10(바나나 3입)", 1000m, 0m),
            new(1, Jan, 12, "바나나 3입", 500m, 100m),                         // 짧은 이름이 같으면 한 품목
            new(2, Jan.AddMonths(1), 13, "사과2입", 300m, 0m),
        };
        // 적게 팔린 상품 13개를 더 넣어 "그 밖의 상품"으로 묶이는지 본다
        for (int i = 0; i < DashboardPayload.TopProducts + 1; i++)
            lines.Add(new(2, Jan.AddMonths(1), 100 + i, $"작은상품{i:00}", 10m + i, 0m));
        var src = new StatsSource(stores, lines, Jan, Jan.AddMonths(1), new DateOnly(2026, 2, 11));

        var doc = JsonDocument.Parse(DashboardPayload.Build(src, "시험")).RootElement;
        Assert.Equal(["2026-01", "2026-02"], doc.GetProperty("months").EnumerateArray().Select(e => e.GetString()));
        Assert.Equal("2026-02-11", doc.GetProperty("lastSlip").GetString());

        var products = doc.GetProperty("products").EnumerateArray().Select(e => e.GetString()).ToList();
        Assert.Equal("바나나 3입", products[0]);
        Assert.Equal(DashboardPayload.TopProducts + 1, products.Count);
        Assert.Equal("그 밖의 상품", products[^1]);

        var st = doc.GetProperty("stores").EnumerateArray().ToList();
        Assert.Equal(2, st.Count);
        Assert.Equal("서울 강남구", st[0].GetProperty("r").GetString());
        Assert.Equal(JsonValueKind.Null, st[1].GetProperty("r").ValueKind);
        var drivers = doc.GetProperty("drivers").EnumerateArray().Select(e => e.GetString()).ToList();
        Assert.Equal(["기사A", "담당 없음"], drivers);                         // 담당 없음은 맨 뒤
        Assert.Equal(["세븐일레븐", "개인편의점"], doc.GetProperty("vendors").EnumerateArray().Select(e => e.GetString()));

        var rows = doc.GetProperty("rows").EnumerateArray().Select(r => r.EnumerateArray().Select(x => x.GetInt64()).ToArray()).ToList();
        var banana = Assert.Single(rows, r => r[0] == 0 && r[1] == 0);
        Assert.Equal([0L, 0L, 0L, 1500L, 100L], banana);                       // 두 상품 줄이 합쳐짐
        Assert.Equal(lines.Where(l => l.StoreId == 2).Sum(l => l.Sales), rows.Where(r => r[0] == 1).Sum(r => r[3]));
        Assert.Equal(JsonValueKind.Null, doc.GetProperty("part").ValueKind);   // 같은 날 비교 자료를 안 주면 없음
    }

    [Theory]
    [InlineData("2026-12-16", 16)]
    [InlineData("2026-12-31", 0)]      // 말일이면 다 찬 달
    [InlineData("2024-02-28", 28)]     // 윤년 2월 28일은 아직 덜 참
    [InlineData("2024-02-29", 0)]
    public void 마지막_달_덜_찬_날(string last, int expected)
        => Assert.Equal(expected, SalesStatsReader.PartDayOf(DateOnly.Parse(last)));

    [Fact]
    public void 작년_같은_달_같은_날까지()
    {
        var prev = new DateOnly(2025, 12, 1);
        var now = new DateOnly(2026, 12, 1);
        var stores = new[] { new StatsStore(1, "가매장점", "10001", "기사A", "세븐일레븐", null) };
        var lines = new List<StatsLine>
        {
            new(1, prev, 11, "바나나 3입", 3000m, 0m),          // 작년 12월 전체
            new(1, now, 11, "바나나 3입", 1200m, 0m),
        };
        var part = new List<StatsLine> { new(1, prev, 11, "바나나 3입", 1100m, 50m), new(1, prev, 12, "야채/과일_10(바나나 3입)", 100m, 0m) };
        var src = new StatsSource(stores, lines, new DateOnly(2025, 1, 1), now, new DateOnly(2026, 12, 16), 16, part);

        var p = JsonDocument.Parse(DashboardPayload.Build(src, "시험")).RootElement.GetProperty("part");
        Assert.Equal(16, p.GetProperty("day").GetInt32());
        var row = Assert.Single(p.GetProperty("rows").EnumerateArray()).EnumerateArray().Select(x => x.GetInt64()).ToArray();
        Assert.Equal([0L, 0L, 1200L, 50L], row);                // [매장, 상품, 판매, 반품], 같은 품목은 합침
    }

    [Fact]
    public void 매장_순위_자료()
    {
        var first = new DateOnly(2024, 11, 1);
        var last = new DateOnly(2025, 12, 1);
        var stores = new[]
        {
            new StatsStore(1, "가매장점", "10001", "기사A", "세븐일레븐", null),
            new StatsStore(2, "나매장점", "10002", "", "개인편의점", "인천광역시 남구 주안동 1"),
            new StatsStore(3, "반품만점", "10003", "기사A", "세븐일레븐", null),   // 판매가 없으면 빠짐
        };
        var lines = new List<StoreMonth>
        {
            new(1, first, 1000m, 0m),
            new(1, first, 500m, 20m),                 // 같은 매장·달은 합침
            new(2, last, 300m, 0m),
            new(3, last, 0m, 100m),
        };
        var src = new StoreTrendSource(stores, lines, first, last, new DateOnly(2025, 12, 16), 16, [new(2, new DateOnly(2024, 12, 1), 120m, 0m)]);
        var doc = JsonDocument.Parse(StoreTrendPayload.Build(src, "시험")).RootElement;
        Assert.Equal(14, doc.GetProperty("months").GetArrayLength());
        var st = doc.GetProperty("stores").EnumerateArray().ToList();
        Assert.Equal(["가매장점", "나매장점"], st.Select(e => e.GetProperty("n").GetString()));
        Assert.Equal("인천 미추홀구", st[1].GetProperty("r").GetString());
        var rows = doc.GetProperty("rows").EnumerateArray().Select(r => r.EnumerateArray().Select(x => x.GetInt64()).ToArray()).ToList();
        Assert.Equal([0L, 0L, 1500L, 20L], rows[0]);
        Assert.Equal([1L, 13L, 300L, 0L], rows[1]);
        var part = doc.GetProperty("part");
        Assert.Equal(16, part.GetProperty("day").GetInt32());
        Assert.Equal([1L, 120L, 0L], Assert.Single(part.GetProperty("rows").EnumerateArray()).EnumerateArray().Select(x => x.GetInt64()));
    }

    [Fact]
    public void 기사_코스_자료()
    {
        var stores = new[]
        {
            new StatsStore(1, "가매장점", "10001", "기사A", "세븐일레븐", "서울특별시 강남구 역삼동 1"),
            new StatsStore(2, "나매장점", "10002", "기사B", "개인편의점", null),
            new StatsStore(3, "다매장점", "10003", "기사A", "세븐일레븐", null),   // 코스에만 있고 판매 없음
            new StatsStore(4, "라매장점", "10004", "", "세븐일레븐", null),        // 판매도 코스도 없음 → 빠짐
        };
        var from = new DateOnly(2026, 12, 1);
        var lines = new[]
        {
            new StoreDay(1, new DateOnly(2026, 12, 7), "기사A", 1000m, 0m),
            new StoreDay(2, new DateOnly(2026, 12, 8), "", 500m, 50m),
            new StoreDay(1, new DateOnly(2026, 11, 30), "기사A", 9m, 0m),          // 기간 밖
        };
        var courses = new[] { new Core.Course.CourseEntry(7, "기사A", DayOfWeek.Monday, [3, 1, 99]) };
        var json = DriverCoursePayload.Build(new StoreDaySource(stores, lines, from, new DateOnly(2026, 12, 14), new DateOnly(2026, 12, 14)), courses, "시험",
            coords: new Dictionary<long, (double, double)> { [1] = (37.5, 127.0123456789) }, baseAt: (37.566535, 126.977969));
        using var doc = JsonDocument.Parse(json);
        var r = doc.RootElement;
        Assert.Equal(14, r.GetProperty("days").GetInt32());
        Assert.Equal(["기사A", "담당 없음"], r.GetProperty("drivers").EnumerateArray().Select(x => x.GetString()!));
        Assert.Equal(["가매장점", "나매장점", "다매장점"], r.GetProperty("stores").EnumerateArray().Select(x => x.GetProperty("n").GetString()!));
        Assert.Equal("서울 강남구", r.GetProperty("stores")[0].GetProperty("r").GetString());
        Assert.Equal(127.012346, r.GetProperty("stores")[0].GetProperty("p")[1].GetDouble());
        Assert.Equal(JsonValueKind.Null, r.GetProperty("stores")[1].GetProperty("p").ValueKind);
        Assert.Equal("스마일상회", r.GetProperty("base").GetProperty("n").GetString());
        Assert.Equal(126.977969, r.GetProperty("base").GetProperty("p")[1].GetDouble());

        Assert.True(DriverCoursePayload.TryParseLatLng("37.566535,126.977969", out var la, out var ln));
        Assert.Equal((37.566535, 126.977969), (la, ln));
        Assert.True(DriverCoursePayload.TryParseLatLng(" 37.566535, 126.977969 ", out _, out _));
        Assert.False(DriverCoursePayload.TryParseLatLng("126.977969, 37.566535", out _, out _));   // 순서 바뀜
        Assert.False(DriverCoursePayload.TryParseLatLng("의왕시", out _, out _));
        var rows = r.GetProperty("rows").EnumerateArray().Select(x => x.EnumerateArray().Select(v => v.GetInt64()).ToArray()).ToList();
        Assert.Equal(2, rows.Count);
        Assert.Equal([0L, 6L, 0L, 1000L, 0L], rows[0]);
        Assert.Equal([1L, 7L, 1L, 500L, 50L], rows[1]);
        var c = Assert.Single(r.GetProperty("courses").EnumerateArray());
        Assert.Equal(1, c.GetProperty("w").GetInt32());
        Assert.Equal([2, 0], c.GetProperty("s").EnumerateArray().Select(x => x.GetInt32()));   // 순서 그대로, 없는 매장(99)은 뺌
    }
}
