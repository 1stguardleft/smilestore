namespace SmileStore.Core;

/// <summary>실행 환경 구분. 운영(사무 PC) / 개발(개발 PC).</summary>
public enum AppEnvironment
{
    /// <summary>운영 환경(사무 PC). 메인 PC 연결·가져오기·최신 DB 확인 동작.</summary>
    Production,

    /// <summary>개발 환경(개발 PC). 메인 PC 연결 없음, db 폴더 파일 사용.</summary>
    Development,
}
