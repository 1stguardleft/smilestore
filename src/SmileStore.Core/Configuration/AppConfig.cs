namespace SmileStore.Core.Configuration;

/// <summary>
/// 프로그램 폴더의 appsettings.json에서 읽는 실행 환경 설정.
/// 운영/개발을 구분하고, 개발 환경의 고정 경로를 담는다.
/// 운영에 필요한 상세 설정(경로·백업·포탈 등)은 SQLite settings 테이블에 둔다.
/// </summary>
public sealed class AppConfig
{
    /// <summary>실행 환경(기본값 Production).</summary>
    public AppEnvironment Environment { get; set; } = AppEnvironment.Production;

    /// <summary>개발 환경 전용 설정.</summary>
    public DevelopmentConfig Development { get; set; } = new();

    public bool IsDevelopment => Environment == AppEnvironment.Development;
}

public sealed class DevelopmentConfig
{
    /// <summary>
    /// 개발 환경에서 사용할 판매박사 DB 경로(프로젝트 db 폴더).
    /// 상대 경로면 프로그램 실행 폴더 기준으로 해석한다.
    /// </summary>
    public string PanmaeDbPath { get; set; } = @"db\SALE_ACE_DATA.FDB";
}
