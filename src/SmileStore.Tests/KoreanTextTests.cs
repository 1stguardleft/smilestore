using System.Text;
using SmileStore.Core;
using SmileStore.Core.Firebird;
using Xunit;

namespace SmileStore.Tests;

/// <summary>
/// 판매박사 DB 한글(CP949, 문자셋 NONE) 복원이 PC의 Windows 기본 코드페이지와 무관하게 되는지 검증.
/// (2026-12-06 사무 PC=한국어 Windows에서 "판 매"가 '? ?'로 깨져 전표 0건이 된 문제)
/// </summary>
public sealed class KoreanTextTests
{
    private static readonly Encoding Cp949;

    static KoreanTextTests()
    {
        CoreBootstrap.Initialize();
        Cp949 = Encoding.GetEncoding(949);
    }

    [Fact]
    public void OCTETS_바이트는_CP949로_해석()
    {
        var bytes = Cp949.GetBytes("판 매");
        Assert.Equal("판 매", KoreanText.Decode(bytes));
    }

    [Fact]
    public void 영문_Windows_1252로_해석된_문자열도_복원()
    {
        var bytes = Cp949.GetBytes("세븐일레븐");
        var asEnglishPc = Encoding.Latin1.GetString(bytes);
        Assert.Equal("세븐일레븐", KoreanText.Decode(asEnglishPc));
    }

    [Fact]
    public void 한국어_Windows_949로_이미_해석된_문자열은_그대로()
    {
        var bytes = Cp949.GetBytes("판 매");
        var asKoreanPc = Cp949.GetString(bytes);
        Assert.Equal("판 매", KoreanText.Decode(asKoreanPc));
    }
}
