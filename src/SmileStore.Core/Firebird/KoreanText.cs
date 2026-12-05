using System.Text;

namespace SmileStore.Core.Firebird;

/// <summary>
/// 판매박사 DB는 문자셋 NONE(한글이 CP949 바이트로 저장)이다.
/// Charset=NONE으로 연결하면 FirebirdClient는 각 바이트를 그대로(Latin1처럼) 문자로 돌려주므로,
/// 그 문자열을 다시 바이트로 되돌린 뒤 CP949로 해석하면 한글을 복원할 수 있다.
/// </summary>
public static class KoreanText
{
    private static Encoding? _cp949;
    private static readonly Encoding Latin1 = Encoding.GetEncoding("ISO-8859-1");

    private static Encoding Cp949
    {
        get
        {
            // CodePagesEncodingProvider 등록 필요(CoreBootstrap.Initialize).
            _cp949 ??= Encoding.GetEncoding(949);
            return _cp949;
        }
    }

    /// <summary>Charset=NONE으로 읽은 값을 한글 문자열로 복원한다.</summary>
    public static string Decode(object? value)
    {
        switch (value)
        {
            case null or DBNull:
                return "";
            case byte[] bytes:
                return Cp949.GetString(bytes).TrimEnd();
            case string s:
                // 각 char가 바이트(0~255)를 담고 있다고 보고 Latin1로 되돌린 뒤 CP949로 해석.
                var raw = Latin1.GetBytes(s);
                return Cp949.GetString(raw).TrimEnd();
            default:
                return value.ToString() ?? "";
        }
    }
}
