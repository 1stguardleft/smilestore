using SmileStore.Core.Course;
using SmileStore.Core.Firebird;
using SmileStore.Core.Storage;
using Xunit;

namespace SmileStore.Tests;

/// <summary>판매박사 전송 이력 (넣은 전표·넣기 시도, 2026-12-13).</summary>
public sealed class PanSlipHistoryTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "smileslip_" + Guid.NewGuid().ToString("N"));

    public PanSlipHistoryTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch { }
    }

    [Fact]
    public void 넣은_전표와_시도를_기간으로_읽고_지워짐을_표시()
    {
        var db = new SmileDatabase(Path.Combine(_root, "app.db"));
        db.EnsureCreated();
        db.EnsureCreated();
        var repo = new PanSlipInsertRepository(db);
        var ship = new DateOnly(2026, 12, 14);
        var line = new PanPlannedLine(1, 5001, 1, "바나나 3입", "바나나", 10, 2190, "", "Ea");
        var slip = new PanPlannedSlip(10, "가매장 10001", "기사A", "세븐일레븐", PanSlipKind.입고, 901, [line], 0, null);
        var at = new DateTime(2026, 12, 13, 21, 30, 0);

        repo.Record(at, ship, 1, "기사A 월", "서버:DB", [new PanSlipInserted(slip, 901, 5001, 5001)]);
        repo.RecordAttempt(at, ship, 1, "기사A 월", "서버:DB", 1, 21900, PanSlipInsertRepository.Success, [901], "자동입력 12/13 21:30 기사A 월", false);
        repo.RecordAttempt(at.AddMinutes(-5), ship, 1, "기사A 월", "서버:DB", 1, 21900, PanSlipInsertRepository.Changed, null, "자료가 바뀜", false);
        repo.RecordAttempt(at.AddDays(-40), ship, 1, "기사A 월", "서버:DB", 1, 21900, PanSlipInsertRepository.Cancelled, null, null, true);

        var range = (new DateOnly(2026, 12, 1), new DateOnly(2026, 12, 13));
        var slips = repo.InsertedBetween(range.Item1, range.Item2);
        var one = Assert.Single(slips);
        Assert.Equal((901L, 21900L, 10, "입고"), (one.SlipId, one.Total, one.TotalQty, one.Kind));
        Assert.Null(one.GoneAt);

        var attempts = repo.Attempts(range.Item1, range.Item2);
        Assert.Equal([PanSlipInsertRepository.Success, PanSlipInsertRepository.Changed], attempts.Select(a => a.Result));   // 최근 것부터, 기간 밖 제외
        Assert.Equal("901", attempts[0].SlipIds);

        // 판매박사에서 지워진 것을 확인하면 GoneAt이 채워지고 Active에서 빠짐
        var active = repo.Active(ship, 1, "서버:DB");
        repo.MarkUndone(active.Select(a => a.Id), at.AddHours(1));
        Assert.NotNull(Assert.Single(repo.InsertedBetween(range.Item1, range.Item2)).GoneAt);
        Assert.Empty(repo.Active(ship, 1, "서버:DB"));
    }
}
