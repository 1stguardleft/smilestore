using SmileStore.Core.Configuration;
using SmileStore.Core.Security;
using SmileStore.Core.Storage;
using Xunit;

namespace SmileStore.Tests;

public sealed class StorageTests : IDisposable
{
    private readonly string _root;

    public StorageTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "smilestore_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_root);
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch { }
    }

    private SmileDatabase NewDb()
    {
        var db = new SmileDatabase(Path.Combine(_root, "app.db"));
        db.EnsureCreated();
        return db;
    }

    [Fact]
    public void 스키마_생성_여러번_호출해도_안전()
    {
        var db = NewDb();
        db.EnsureCreated();
        db.EnsureCreated();
        Assert.True(File.Exists(db.DbPath));
    }

    [Fact]
    public void DB_가져오기_이력_기록_조회()
    {
        var repo = new DbPullLogRepository(NewDb());
        var remote = new DateTime(2026, 12, 6, 9, 30, 0);
        repo.Add(new DbPullLogEntry
        {
            PulledAt = new DateTime(2026, 12, 6, 9, 31, 0),
            RemoteModified = remote, RemoteSize = 1000,
            LocalModified = remote.AddHours(-12), LocalSize = 900,
            Result = DbPullLogRepository.ResultSuccess, Message = "기존 DB 백업: x",
        });
        repo.Add(new DbPullLogEntry
        {
            PulledAt = new DateTime(2026, 12, 6, 10, 0, 0),
            Result = DbPullLogRepository.ResultFailed, Message = "메인 PC에 연결할 수 없습니다.",
        });

        var list = repo.GetRecent();
        Assert.Equal(2, list.Count);
        Assert.Equal(DbPullLogRepository.ResultFailed, list[0].Result); // 최신이 먼저
        Assert.Null(list[0].RemoteModified);
        Assert.Null(list[0].LocalSize);
        Assert.Equal(remote, list[1].RemoteModified);
        Assert.Equal(1000, list[1].RemoteSize);
        Assert.Equal(900, list[1].LocalSize);
        Assert.Equal("기존 DB 백업: x", list[1].Message);
    }

    [Fact]
    public void 설정_저장_조회()
    {
        var repo = new SettingsRepository(NewDb());
        repo.Set(SettingsRepository.KeyPanmaeProcess, "SALEACE");
        repo.Set(SettingsRepository.KeyKeepBackups, "15");
        Assert.Equal("SALEACE", repo.Get(SettingsRepository.KeyPanmaeProcess));
        Assert.Equal(15, repo.GetInt(SettingsRepository.KeyKeepBackups, 30));
        Assert.Equal("기본", repo.Get("없는키", "기본"));
    }

    [Fact]
    public void 포탈_비밀번호_DPAPI_왕복()
    {
        var repo = new SettingsRepository(NewDb());
        Assert.False(repo.HasPortalPassword());
        repo.SetPortalPassword("mySecret!@#");
        Assert.True(repo.HasPortalPassword());
        Assert.Equal("mySecret!@#", repo.GetPortalPassword());
        // 저장된 값은 평문이 아니어야 함
        Assert.NotEqual("mySecret!@#", repo.Get(SettingsRepository.KeyPortalPassword));
    }

    [Fact]
    public void 비밀번호_복호화_실패시_null()
    {
        Assert.Null(SecretProtector.TryUnprotect("이건유효한암호문이아님"));
        Assert.Null(SecretProtector.TryUnprotect(null));
    }

    [Fact]
    public void 날짜별_백업_생성_및_오래된것_정리()
    {
        var db = NewDb();
        var backupDir = Path.Combine(_root, "backup");
        var path = db.BackupDaily(backupDir, keepDays: 30);
        Assert.NotNull(path);
        Assert.True(File.Exists(path));

        // 40일 지난 가짜 백업은 정리되어야 함
        var old = Path.Combine(backupDir, "app_20260101.db");
        File.WriteAllBytes(old, [1]);
        File.SetLastWriteTime(old, DateTime.Now.AddDays(-40));
        db.BackupDaily(backupDir, keepDays: 30);
        Assert.False(File.Exists(old));
    }

    [Fact]
    public void appsettings_없으면_운영_기본값()
    {
        var cfg = AppConfigLoader.Load(Path.Combine(_root, "none.json"));
        Assert.Equal(SmileStore.Core.AppEnvironment.Production, cfg.Environment);
        Assert.False(cfg.IsDevelopment);
    }

    [Fact]
    public void appsettings_개발환경_읽기()
    {
        var json = """
            { "Environment": "Development", "Development": { "PanmaeDbPath": "db/SALE_ACE_DATA.FDB" } }
            """;
        var p = Path.Combine(_root, "appsettings.json");
        File.WriteAllText(p, json);
        var cfg = AppConfigLoader.Load(p);
        Assert.True(cfg.IsDevelopment);
        Assert.Equal("db/SALE_ACE_DATA.FDB", cfg.Development.PanmaeDbPath);
    }
}
