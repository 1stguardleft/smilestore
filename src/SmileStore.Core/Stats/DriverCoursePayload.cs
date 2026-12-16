using System.Text.Json;
using SmileStore.Core.Course;

namespace SmileStore.Core.Stats;

/// <summary>
/// 기사·코스 화면(driver-course.html)에 넘길 자료 (2026-12-16 사용자 요청).
/// from·to : 기간(마지막 전표 날까지), drivers : 기사 이름(전표 기사 + 코스 기사, 이름 순, "담당 없음"은 맨 뒤),
/// stores : 판매가 있거나 코스에 든 매장 { n 이름, c 점포코드, v 업체 구분, r 지역, p [위도, 경도](좌표 받기로 저장한 것, 없으면 null) },
/// rows : [매장, 날짜(from부터 며칠째), 전표 기사, 판매, 반품], courses : 프로그램 코스 { d 기사, w 요일(0 = 일요일), s 매장 순서 },
/// base : 배송 출발·도착(스마일상회) { n 이름, p [위도, 경도] }, 설정에 없으면 null.
/// </summary>
public static class DriverCoursePayload
{
    /// <summary>"37.566535, 126.977969"처럼 지도 앱에서 복사한 위도·경도를 읽는다. 수도권 근처(위도 33~39, 경도 124~132)만 받는다.</summary>
    public static bool TryParseLatLng(string? text, out double lat, out double lng)
    {
        lat = lng = 0;
        var parts = (text ?? "").Split([',', ' ', '	'], StringSplitOptions.RemoveEmptyEntries);
        return parts.Length == 2
            && double.TryParse(parts[0], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out lat)
            && double.TryParse(parts[1], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out lng)
            && lat is >= 33 and <= 39 && lng is >= 124 and <= 132;
    }

    public static string Build(StoreDaySource src, IReadOnlyList<CourseEntry> courses, string sourceText, Func<StatsStore, string?>? regionOf = null,
                               IReadOnlyDictionary<long, (double Lat, double Lng)>? coords = null, (double Lat, double Lng)? baseAt = null)
    {
        regionOf ??= s => RegionKey.FromAddress(s.Address);
        static string Drv(string d) => d.Trim().Length > 0 ? d.Trim() : "담당 없음";

        var storeById = src.Stores.ToDictionary(s => s.Id);
        var ids = src.Lines.Where(l => l.Sales > 0 || l.Returns > 0).Select(l => l.StoreId)
                     .Concat(courses.SelectMany(c => c.StoreIds))
                     .Distinct().Where(storeById.ContainsKey).ToList();
        var stores = ids.Select(id => storeById[id]).OrderBy(s => s.Name, StringComparer.CurrentCulture).ThenBy(s => s.Id).ToList();
        var sIndex = stores.Select((s, i) => (s.Id, i)).ToDictionary(x => x.Id, x => x.i);

        var drivers = src.Lines.Select(l => Drv(l.Driver)).Concat(courses.Select(c => Drv(c.Driver)))
                         .Distinct().OrderBy(d => d == "담당 없음" ? 1 : 0).ThenBy(d => d, StringComparer.CurrentCulture).ToList();
        var dIndex = drivers.Select((d, i) => (d, i)).ToDictionary(x => x.d, x => x.i);

        int nDays = src.To.DayNumber - src.From.DayNumber + 1;
        var rows = new List<long[]>();
        foreach (var l in src.Lines.OrderBy(l => l.Date).ThenBy(l => l.StoreId))
        {
            if (!sIndex.TryGetValue(l.StoreId, out var si)) continue;
            int di = l.Date.DayNumber - src.From.DayNumber;
            if (di < 0 || di >= nDays) continue;
            rows.Add([si, di, dIndex[Drv(l.Driver)], DashboardPayload.Won(l.Sales), DashboardPayload.Won(l.Returns)]);
        }

        var payload = new
        {
            source = sourceText,
            lastSlip = src.LastSlip?.ToString("yyyy-MM-dd"),
            from = src.From.ToString("yyyy-MM-dd"),
            to = src.To.ToString("yyyy-MM-dd"),
            days = nDays,
            drivers,
            stores = stores.Select(s => new
            {
                n = s.Name, c = s.Code, v = DashboardPayload.VendorName(s), r = regionOf(s),
                p = coords is not null && coords.TryGetValue(s.Id, out var p) ? new[] { Math.Round(p.Lat, 6), Math.Round(p.Lng, 6) } : null,
            }).ToList(),
            rows,
            @base = baseAt is { } b ? new { n = "스마일상회", p = new[] { Math.Round(b.Lat, 6), Math.Round(b.Lng, 6) } } : null,
            courses = courses.Where(c => c.StoreIds.Count > 0)
                             .Select(c => new
                             {
                                 d = dIndex[Drv(c.Driver)],
                                 w = (int)c.Day,
                                 s = c.StoreIds.Where(sIndex.ContainsKey).Select(id => sIndex[id]).ToList(),
                             })
                             .OrderBy(c => c.d).ThenBy(c => c.w).ToList(),
        };
        return JsonSerializer.Serialize(payload);
    }
}
