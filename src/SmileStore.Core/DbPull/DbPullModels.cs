namespace SmileStore.Core.DbPull;

/// <summary>판매박사 DB 가져오기 설정값(Pull-DB.ps1 상단 설정과 동일 항목).</summary>
public sealed class DbPullOptions
{
    /// <summary>사무 PC 판매박사 실행 파일 이름(.exe 제외). 비우면 프로세스 확인 생략.</summary>
    public string? ProcessName { get; init; }

    /// <summary>사무 PC의 판매박사 DB 경로.</summary>
    public required string LocalDbPath { get; init; }

    /// <summary>메인 PC 공유 경로의 DB 파일.</summary>
    public required string RemoteDbPath { get; init; }

    /// <summary>교체 전 기존 DB를 보관할 백업 폴더.</summary>
    public required string BackupDir { get; init; }

    /// <summary>백업 보관 개수(기본 30).</summary>
    public int KeepBackups { get; init; } = 30;

    /// <summary>
    /// 메인 PC 연결 확인에 기다리는 최대 시간(기본 5초). 메인 PC가 꺼졌거나 네트워크가 끊기면
    /// Windows 공유 폴더 접근은 수십 초를 기다리므로, 먼저 이 시간 안에 파일 공유 포트(445) 연결을 확인한다.
    /// </summary>
    public TimeSpan ConnectTimeout { get; init; } = TimeSpan.FromSeconds(5);

    /// <summary>연결된 뒤 메인 PC DB 파일 확인에 기다리는 최대 시간(기본 15초).</summary>
    public TimeSpan FileCheckTimeout { get; init; } = TimeSpan.FromSeconds(15);

    /// <summary>복사 버퍼 크기(기본 4MB).</summary>
    public int BufferSize { get; init; } = 4 * 1024 * 1024;
}

/// <summary>메인 PC·사무 PC DB의 수정 시각·크기 비교 정보(교체 확인 화면용).</summary>
public sealed record DbCompareInfo
{
    public required DateTime RemoteModified { get; init; }
    public required long RemoteSize { get; init; }
    public DateTime? LocalModified { get; init; }
    public long? LocalSize { get; init; }

    /// <summary>사무 PC DB가 메인 PC DB보다 최신이면 true(덮어쓰기 경고).</summary>
    public bool LocalIsNewer =>
        LocalModified is { } lm && lm > RemoteModified;

    /// <summary>메인 PC DB가 사무 PC DB보다 최신이면 true(가져오기 권유). 사무 PC에 DB가 없어도 true.</summary>
    public bool RemoteIsNewer =>
        LocalModified is not { } lm || RemoteModified > lm;
}

/// <summary>복사 진행 상황.</summary>
public sealed record DbPullProgress
{
    public required long CopiedBytes { get; init; }
    public required long TotalBytes { get; init; }
    public double Percent => TotalBytes > 0 ? (double)CopiedBytes / TotalBytes * 100.0 : 0;
}

public enum DbPullOutcome { Success, Canceled }

/// <summary>가져오기 결과.</summary>
public sealed record DbPullResult
{
    public required DbPullOutcome Outcome { get; init; }
    public string? BackupPath { get; init; }
    public DateTime RemoteModified { get; init; }
    public long Bytes { get; init; }
}

/// <summary>가져오기를 중단해야 하는 사용자 안내용 예외(쉬운 한글 메시지 포함).</summary>
public sealed class DbPullException : Exception
{
    public DbPullException(string message) : base(message) { }
}
