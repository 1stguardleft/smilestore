using SmileStore.Core.DbPull;
using Xunit;

namespace SmileStore.Tests;

/// <summary>
/// 로컬 폴더 2개를 메인 PC·사무 PC로 가정해 가져오기 로직을 검증한다(plan 2단계).
/// </summary>
public sealed class DbPullServiceTests : IDisposable
{
    private readonly string _root;
    private readonly string _remoteDb;
    private readonly string _localDb;
    private readonly string _backupDir;

    public DbPullServiceTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "smilepull_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(_root, "main"));
        Directory.CreateDirectory(Path.Combine(_root, "office"));
        _remoteDb = Path.Combine(_root, "main", "DB.FDB");
        _localDb = Path.Combine(_root, "office", "DB.FDB");
        _backupDir = Path.Combine(_root, "backup");
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch { }
    }

    private DbPullOptions Options(int keep = 30) => new()
    {
        ProcessName = null,
        LocalDbPath = _localDb,
        RemoteDbPath = _remoteDb,
        BackupDir = _backupDir,
        KeepBackups = keep,
        BufferSize = 64 * 1024,
    };

    private static byte[] RandomBytes(int n)
    {
        var b = new byte[n];
        new Random(n).NextBytes(b);
        return b;
    }

    [Fact]
    public async Task 성공_복사_검증_백업_교체_수정시각유지()
    {
        var remoteData = RandomBytes(300_000);
        File.WriteAllBytes(_remoteDb, remoteData);
        var remoteTime = new DateTime(2026, 11, 27, 9, 30, 0);
        File.SetLastWriteTime(_remoteDb, remoteTime);
        File.WriteAllBytes(_localDb, RandomBytes(1000)); // 교체될 기존 DB

        var svc = new DbPullService(Options());
        svc.CheckPreconditions();

        var cmp = svc.GetComparison();
        Assert.Equal(300_000, cmp.RemoteSize);
        Assert.Equal(1000, cmp.LocalSize);

        var result = await svc.RunAsync();

        Assert.Equal(DbPullOutcome.Success, result.Outcome);
        Assert.Equal(remoteData, File.ReadAllBytes(_localDb));             // 내용 일치
        Assert.Equal(remoteTime, File.GetLastWriteTime(_localDb));         // 수정 시각 유지
        Assert.NotNull(result.BackupPath);
        Assert.True(File.Exists(result.BackupPath));                       // 기존 DB 백업됨
        Assert.False(File.Exists(_localDb + ".incoming"));                 // 임시 파일 정리
    }

    [Fact]
    public async Task 기존DB_없으면_백업없이_교체()
    {
        File.WriteAllBytes(_remoteDb, RandomBytes(50_000));
        var result = await new DbPullService(Options()).RunAsync();
        Assert.Equal(DbPullOutcome.Success, result.Outcome);
        Assert.Null(result.BackupPath);
        Assert.True(File.Exists(_localDb));
    }

    [Fact]
    public async Task 취소하면_기존DB_그대로_임시파일만_삭제()
    {
        File.WriteAllBytes(_remoteDb, RandomBytes(200_000));
        var original = RandomBytes(1234);
        File.WriteAllBytes(_localDb, original);

        using var cts = new CancellationTokenSource();
        cts.Cancel(); // 시작 전 취소

        var result = await new DbPullService(Options()).RunAsync(ct: cts.Token);

        Assert.Equal(DbPullOutcome.Canceled, result.Outcome);
        Assert.Equal(original, File.ReadAllBytes(_localDb)); // 기존 DB 유지
        Assert.False(File.Exists(_localDb + ".incoming"));
    }

    [Fact]
    public async Task 오래된_백업_정리_보관개수_유지()
    {
        File.WriteAllBytes(_remoteDb, RandomBytes(10_000));
        File.WriteAllBytes(_localDb, RandomBytes(10_000));
        Directory.CreateDirectory(_backupDir);
        // 오래된 백업 3개 생성(수정 시각 다르게)
        for (int i = 0; i < 3; i++)
        {
            var p = Path.Combine(_backupDir, $"DB_2026110{i}_000000.FDB");
            File.WriteAllBytes(p, [1]);
            File.SetLastWriteTime(p, new DateTime(2026, 11, 1).AddDays(i));
        }

        await new DbPullService(Options(keep: 2)).RunAsync();

        var remaining = Directory.GetFiles(_backupDir, "DB_*.FDB");
        Assert.Equal(2, remaining.Length); // 보관 개수 유지
    }

    [Fact]
    public void 메인PC_접근불가면_중단()
    {
        // remote 파일 없음
        File.WriteAllBytes(_localDb, RandomBytes(100));
        var ex = Assert.Throws<DbPullException>(() => new DbPullService(Options()).CheckPreconditions());
        Assert.Contains("메인 PC", ex.Message);
    }

    [Fact]
    public void 메인PC가_응답없으면_몇초안에_중단()
    {
        // 192.0.2.x는 문서용 예약 주소라 응답이 없다 → Windows 기본 대기(수십 초) 대신 연결 확인 시간만 기다려야 함
        File.WriteAllBytes(_localDb, RandomBytes(100));
        var opt = new DbPullOptions
        {
            LocalDbPath = _localDb,
            RemoteDbPath = @"\\192.0.2.1\share\SALE_ACE_DATA.FDB",
            BackupDir = Path.Combine(_root, "backup"),
            ConnectTimeout = TimeSpan.FromSeconds(2),
        };
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var ex = Assert.Throws<DbPullException>(() => new DbPullService(opt).CheckPreconditions());
        Assert.Contains("메인 PC에 연결할 수 없습니다", ex.Message);
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(6), $"{sw.Elapsed.TotalSeconds:N1}초 걸림");
    }
}
