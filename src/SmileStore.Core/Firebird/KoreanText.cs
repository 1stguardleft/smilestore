using System.Text;

namespace SmileStore.Core.Firebird;

/// <summary>
/// 판매박사 DB는 문자셋 NONE(한글이 CP949 바이트로 저장)이다.
/// 조회 시 한글 칸을 CHARACTER SET OCTETS로 바꿔 byte[]로 받고 여기서 CP949로 해석한다(PC 설정과 무관).
/// string으로 받으면 FirebirdClient가 PC의 Windows 기본 코드페이지로 이미 해석해 버리므로
/// (영문 Windows=1252, 한국어 Windows=949) string 경로는 쓰지 않는 것을 원칙으로 한다.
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
                // (예비) 이미 한글로 해석된 문자열(0~255 밖 글자 포함)은 그대로 쓴다.
                if (s.Any(ch => ch > 'ÿ')) return s.TrimEnd();
                // 각 char가 바이트(0~255)를 담고 있다고 보고 Latin1로 되돌린 뒤 CP949로 해석.
                var raw = Latin1.GetBytes(s);
                return Cp949.GetString(raw).TrimEnd();
            default:
                return value.ToString() ?? "";
        }
    }
}
