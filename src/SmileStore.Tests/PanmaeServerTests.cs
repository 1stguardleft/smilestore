using SmileStore.Core.Firebird;
using Xunit;

namespace SmileStore.Tests;

/// <summary>판매박사 DB 접속 방식 : 파일(Embedded) / 서버 (2026-12-13).</summary>
public sealed class PanmaeServerTests
{
    [Fact]
    public void 서버_방식은_파일을_확인하지_않고_주소로_표시()
    {
        var sv = new PanmaeServer("100.1.2.3", 3050, @"C:\판매박사\SALE_ACE_DATA.FDB", "SYSDBA", "pw");
        var opt = new PanmaeDbOptions { SourceDbPath = sv.ToString(), Server = sv };
        Assert.True(opt.IsServer);
        Assert.Equal(@"100.1.2.3:C:\판매박사\SALE_ACE_DATA.FDB", sv.ToString());
        Assert.Equal("100.1.2.3/3051:db", (sv with { Port = 3051, Database = "db" }).ToString());
        Assert.Contains("서버", opt.Check().FullName);   // 파일이 없어도 예외 없음
        Assert.Contains("서버 PC", opt.OpenFailHint);
    }

    [Fact]
    public void 파일_방식은_파일이_없으면_안내()
    {
        var opt = new PanmaeDbOptions { SourceDbPath = Path.Combine(Path.GetTempPath(), "없는파일_" + Guid.NewGuid() + ".fdb") };
        Assert.False(opt.IsServer);
        Assert.Throws<PanmaeReadException>(() => opt.Check());
        Assert.Contains("판매박사가 켜져", opt.OpenFailHint);
    }

    [Fact]
    public void 서버에_접속하지_못하면_쉬운_안내_예외()
    {
        // 쓰지 않는 로컬 포트 : 바로 거절됨
        var sv = new PanmaeServer("127.0.0.1", 1, "nothing.fdb", "SYSDBA", "x");
        var ex = Assert.ThrowsAny<Exception>(() => PanmaeDbTester.Test(new PanmaeDbOptions { SourceDbPath = sv.ToString(), Server = sv }));
        Assert.IsType<PanmaeReadException>(ex);
    }
}
