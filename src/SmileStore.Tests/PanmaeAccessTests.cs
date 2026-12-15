using SmileStore.Core.Firebird;
using SmileStore.Core.Reconcile;
using SmileStore.Core.Storage;
using Xunit;

namespace SmileStore.Tests;

/// <summary>판매박사 서버 접속 기본 · 가져온 DB는 비상용 (2026-12-15, requirement 5.3 · plan 11-1).</summary>
public sealed class PanmaeAccessTests
{
    private static PanmaeServer Sv(string host = "100.1.2.3", string db = "SALE.FDB") => new(host, 3050, db, "SYSDBA", "pw");

    [Fact]
    public void 운영은_항상_서버_개발_모드만_시험_서버를_켜지_않으면_파일()
    {
        Assert.False(PanmaeAccess.UseDevFile(isDevelopment: false, devServerOn: false));
        Assert.False(PanmaeAccess.UseDevFile(isDevelopment: false, devServerOn: true));
        Assert.True(PanmaeAccess.UseDevFile(isDevelopment: true, devServerOn: false));
        Assert.False(PanmaeAccess.UseDevFile(isDevelopment: true, devServerOn: true));
    }

    [Fact]
    public void 서버_설정이_비면_이유를_알려_줌()
    {
        Assert.Null(PanmaeAccess.ServerSetupProblem(Sv()));
        Assert.NotNull(PanmaeAccess.ServerSetupProblem(Sv(host: "")));
        Assert.NotNull(PanmaeAccess.ServerSetupProblem(Sv(db: " ")));
        // 접속해 보지 않고 바로 실패
        var f = PanmaeAccess.Probe(Sv(host: ""));
        Assert.NotNull(f);
        Assert.Contains("비어", f!.Reason);
    }

    [Fact]
    public void 접속_안_되는_서버는_연결_실패로_알려_줌()
    {
        // 쓰지 않는 로컬 포트 : 바로 거절됨
        var f = PanmaeAccess.Probe(new PanmaeServer("127.0.0.1", 1, "nothing.fdb", "SYSDBA", "x"));
        Assert.NotNull(f);
        Assert.Contains("판매박사 서버", f!.Reason);
        Assert.False(string.IsNullOrWhiteSpace(f.Detail));
    }

    [Theory]
    [InlineData(335544472, "Your user name and password are not defined", "비밀번호")]
    [InlineData(335544344, "I/O error during \"CreateFile (open)\" operation", "DB 경로")]
    [InlineData(335544721, "Unable to complete network request to host \"x\"", "연결하지 못했어요")]
    [InlineData(null, "Connection timed out", "응답하지 않아요")]
    [InlineData(null, "무언가 다른 오류", "접속하지 못했어요")]
    public void 접속_오류를_쉬운_이유로_바꿈(int? code, string message, string expected)
    {
        Assert.Contains(expected, PanmaeAccess.Describe(code, message));
    }

    [Fact]
    public void 쓰기는_서버_접속이고_비상이_아닐_때만()
    {
        var server = new PanmaeDbOptions { SourceDbPath = Sv().ToString(), Server = Sv() };
        Assert.True(server.CanWrite);
        Assert.Null(PanmaeAccess.WriteBlockReason(server));
        Assert.Contains("서버에서 바로", server.Describe());

        var emergency = new PanmaeDbOptions { SourceDbPath = @"C:\DATA\DB.FDB", Emergency = true, DataTime = new DateTime(2026, 12, 14, 18, 30, 0) };
        Assert.False(emergency.CanWrite);
        Assert.Contains("접속하지 못해", PanmaeAccess.WriteBlockReason(emergency));
        Assert.Contains("비상", emergency.Describe());
        Assert.Contains("12월 14일 18:30", emergency.Describe());

        var devFile = new PanmaeDbOptions { SourceDbPath = @"D:\db\SALE.FDB" };
        Assert.False(devFile.CanWrite);
        Assert.Contains("개발 모드", PanmaeAccess.WriteBlockReason(devFile));
    }

    [Fact]
    public void 비상_정산은_결과에_남음()
    {
        var path = Path.Combine(Path.GetTempPath(), $"smile_emg_{Guid.NewGuid():N}.db");
        try
        {
            var db = new SmileDatabase(path);
            db.EnsureCreated();
            var repo = new CloseRepository(db);
            var period = new ClosePeriod(new DateOnly(2026, 12, 15), new DateOnly(2026, 12, 14));
            var result = new ReconcileResult { CloseDate = period.BaseShipDate, Period = period, Rows = [], Summary = new() };
            repo.SaveResult(result, new DateTime(2026, 12, 14, 18, 30, 0), panmaeEmergency: true);
            var day = repo.LoadDays(period.BaseShipDate, period.BaseShipDate).Single();
            Assert.True(day.PanmaeEmergency);

            repo.SaveResult(result, DateTime.Now);   // 서버로 다시 정산하면 비상 표시가 없어짐
            Assert.False(repo.LoadDays(period.BaseShipDate, period.BaseShipDate).Single().PanmaeEmergency);
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            try { File.Delete(path); } catch { /* 임시 파일 */ }
        }
    }
}
