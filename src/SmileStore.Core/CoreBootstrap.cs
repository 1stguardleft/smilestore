using System.Text;

namespace SmileStore.Core;

/// <summary>Core 기능 사용 전에 1회 호출해야 하는 초기화(한글 CP949 코드페이지 등록).</summary>
public static class CoreBootstrap
{
    private static bool _initialized;
    private static readonly object Gate = new();

    /// <summary>
    /// CP949(한글) 인코딩을 사용할 수 있도록 CodePages Provider를 등록한다.
    /// 판매박사 DB(문자셋 NONE, CP949 바이트)와 엑셀 처리에 필요.
    /// 여러 번 호출해도 1회만 적용된다.
    /// </summary>
    public static void Initialize()
    {
        if (_initialized) return;
        lock (Gate)
        {
            if (_initialized) return;
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
            _initialized = true;
        }
    }
}
