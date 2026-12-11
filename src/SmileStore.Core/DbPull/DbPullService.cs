using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using SmileStore.Core.Logging;

namespace SmileStore.Core.DbPull;

/// <summary>
/// 메인 PC → 사무 PC 판매박사 DB 가져오기. scripts/Pull-DB.ps1을 이식한다.
/// UI와 분리되어 있어 진행률은 IProgress로, 확인은 호출 측(화면)에서 받는다.
/// </summary>
public sealed class DbPullService
{
    private readonly DbPullOptions _opt;
    private readonly AppLog? _log;

    public DbPullService(DbPullOptions options, AppLog? log = null)
    {
        _opt = options;
        _log = log;
    }

    /// <summary>
    /// 1) 사무 PC 판매박사 실행 여부 2) 사무 PC DB 잠금 3) 메인 PC 접근을 확인한다.
    /// 문제가 있으면 DbPullException으로 중단한다.
    /// </summary>
    public void CheckPreconditions()
    {
        _log?.Info($"DB 가져오기 점검: 메인 PC {_opt.RemoteDbPath} → 이 PC {_opt.LocalDbPath}" +
                   (string.IsNullOrWhiteSpace(_opt.ProcessName) ? " (판매박사 실행 확인 안 함)" : $" (판매박사 실행 확인: {_opt.ProcessName})"));
        // 1. 사무 PC 판매박사 프로세스
        if (!string.IsNullOrWhiteSpace(_opt.ProcessName))
        {
            Process[] procs;
            try { procs = Process.GetProcessesByName(_opt.ProcessName); }
            catch { procs = []; }
            if (procs.Length > 0)
            {
                foreach (var p in procs) p.Dispose();
                _log?.Warn($"DB 가져오기 점검 실패: 이 PC에서 판매박사({_opt.ProcessName}) 실행 중 {procs.Length}개");
                throw new DbPullException(
                    "이 PC에서 판매박사가 실행 중입니다.\n판매박사를 종료한 뒤 다시 실행하세요.");
            }
        }

        // 2. 사무 PC DB 파일 잠금
        if (File.Exists(_opt.LocalDbPath) && !IsUnlocked(_opt.LocalDbPath))
        {
            _log?.Warn($"DB 가져오기 점검 실패: 이 PC DB 파일 사용 중 {_opt.LocalDbPath}");
            throw new DbPullException(
                $"이 PC의 DB 파일이 사용 중입니다.\n{_opt.LocalDbPath}");
        }

        // 3. 메인 PC 접근 : 먼저 짧게 연결만 확인한다(꺼진 PC·끊긴 네트워크에서 수십 초 기다리지 않게)
        var sw = Stopwatch.StartNew();
        var server = ExtractServer(_opt.RemoteDbPath);
        if (server is not null && ProbeServer(server) is { } probeFail)
        {
            _log?.Warn($"DB 가져오기 점검 실패: 메인 PC 연결 안 됨 {server} — {probeFail} ({sw.Elapsed.TotalSeconds:N1}초)");
            throw new DbPullException(UnreachableMessage(server));
        }
        if (!RemoteExistsWithinTimeout(out var timedOut))
        {
            var why = timedOut
                ? $"메인 PC가 응답하지 않습니다.\n{_opt.RemoteDbPath}\n\n" +
                  "메인 PC 전원과 Tailscale 연결 상태를 확인하세요."
                : FileMissingMessage();
            _log?.Warn($"DB 가져오기 점검 실패: 메인 PC DB에 접근 못 함 {_opt.RemoteDbPath} — " +
                       $"{(timedOut ? "응답 시간 초과" : "파일 없음/권한 없음")} ({sw.Elapsed.TotalSeconds:N1}초)");
            throw new DbPullException(why);
        }
        _log?.Info("DB 가져오기 점검 통과");
    }

    /// <summary>메인 PC·사무 PC DB 비교 정보를 만든다(교체 확인 화면용).</summary>
    public DbCompareInfo GetComparison()
    {
        var remote = new FileInfo(_opt.RemoteDbPath);
        if (!remote.Exists)
            throw new DbPullException(DescribeRemoteFailure());

        var local = new FileInfo(_opt.LocalDbPath);
        return new DbCompareInfo
        {
            RemoteModified = remote.LastWriteTime,
            RemoteSize = remote.Length,
            LocalModified = local.Exists ? local.LastWriteTime : null,
            LocalSize = local.Exists ? local.Length : null,
        };
    }

    /// <summary>
    /// 메인 PC 파일을 잠근 채 복사 → SHA256 검증 → 기존 DB 백업 → 교체 → 수정 시각 유지 →
    /// 오래된 백업 정리. 취소하면 임시 파일만 지우고 기존 DB는 그대로 둔다.
    /// </summary>
    public async Task<DbPullResult> RunAsync(
        IProgress<DbPullProgress>? progress = null,
        CancellationToken ct = default)
    {
        var remoteInfo = new FileInfo(_opt.RemoteDbPath);
        if (!remoteInfo.Exists)
            throw new DbPullException(DescribeRemoteFailure());

        Directory.CreateDirectory(_opt.BackupDir);
        var localDir = Path.GetDirectoryName(Path.GetFullPath(_opt.LocalDbPath));
        if (!string.IsNullOrEmpty(localDir)) Directory.CreateDirectory(localDir);

        var temp = _opt.LocalDbPath + ".incoming";
        long total = remoteInfo.Length;

        _log?.Info($"DB 가져오기 시작: {_opt.RemoteDbPath} ({total / 1024.0 / 1024.0:N1} MB, 메인 PC 수정 {remoteInfo.LastWriteTime:yyyy-MM-dd HH:mm})");
        var sw = Stopwatch.StartNew();

        byte[] remoteHash;
        try
        {
            // 메인 PC 파일을 FileShare.Read로 열어 복사 중 다른 프로그램이 쓰지 못하게 잠금.
            FileStream src;
            try
            {
                src = new FileStream(_opt.RemoteDbPath, FileMode.Open, FileAccess.Read,
                    FileShare.Read, _opt.BufferSize, FileOptions.SequentialScan);
            }
            catch (IOException ex)
            {
                _log?.Warn($"메인 PC DB 열기 실패(판매박사 실행 중 추정): {ex.Message}");
                throw new DbPullException(
                    "메인 PC에서 판매박사가 실행 중인 것 같습니다.\n" +
                    "메인 PC의 판매박사를 종료한 뒤 다시 실행하세요.");
            }

            await using (src)
            await using (var dst = new FileStream(temp, FileMode.Create, FileAccess.Write,
                FileShare.None, _opt.BufferSize, FileOptions.SequentialScan))
            using (var sha = SHA256.Create())
            {
                var buffer = new byte[_opt.BufferSize];
                long copied = 0;
                int read;
                // 복사하면서 원본 해시를 함께 계산(네트워크 1회 읽기).
                while ((read = await src.ReadAsync(buffer.AsMemory(0, buffer.Length), ct)) > 0)
                {
                    sha.TransformBlock(buffer, 0, read, null, 0);
                    await dst.WriteAsync(buffer.AsMemory(0, read), ct);
                    copied += read;
                    progress?.Report(new DbPullProgress { CopiedBytes = copied, TotalBytes = total });
                }
                sha.TransformFinalBlock([], 0, 0);
                remoteHash = sha.Hash!;
            }
        }
        catch (OperationCanceledException)
        {
            TryDelete(temp);
            _log?.Info($"DB 가져오기 취소됨 ({sw.Elapsed.TotalSeconds:N0}초 경과)");
            return new DbPullResult { Outcome = DbPullOutcome.Canceled };
        }
        catch (DbPullException)
        {
            TryDelete(temp);
            throw;
        }

        // 복사본 해시 검증(복사본만 다시 읽음).
        var tempHash = await ComputeFileHashAsync(temp, ct);
        if (!remoteHash.AsSpan().SequenceEqual(tempHash))
        {
            TryDelete(temp);
            _log?.Error($"해시 불일치로 중단 (복사본 {new FileInfo(temp).Length:N0} bytes / 원본 {total:N0} bytes)");
            throw new DbPullException("복사본이 원본과 일치하지 않습니다. 다시 시도하세요.");
        }
        var secs = Math.Max(sw.Elapsed.TotalSeconds, 0.1);
        _log?.Info($"복사·검증 완료 ({secs:N1}초, {total / 1024.0 / 1024.0 / secs:N1} MB/초)");

        // 기존 DB 백업 후 교체.
        string? backupPath = null;
        if (File.Exists(_opt.LocalDbPath))
        {
            var name = Path.GetFileNameWithoutExtension(_opt.LocalDbPath);
            var ext = Path.GetExtension(_opt.LocalDbPath);
            backupPath = Path.Combine(_opt.BackupDir,
                $"{name}_{DateTime.Now:yyyyMMdd_HHmmss}{ext}");
            File.Copy(_opt.LocalDbPath, backupPath, overwrite: false);
            _log?.Info($"기존 DB 백업: {backupPath}");
        }

        File.Move(temp, _opt.LocalDbPath, overwrite: true);
        File.SetLastWriteTime(_opt.LocalDbPath, remoteInfo.LastWriteTime); // 원본 수정 시각 유지
        _log?.Info($"교체 완료: {_opt.LocalDbPath}");

        CleanupOldBackups();

        return new DbPullResult
        {
            Outcome = DbPullOutcome.Success,
            BackupPath = backupPath,
            RemoteModified = remoteInfo.LastWriteTime,
            Bytes = total,
        };
    }

    private void CleanupOldBackups()
    {
        var name = Path.GetFileNameWithoutExtension(_opt.LocalDbPath);
        var ext = Path.GetExtension(_opt.LocalDbPath);
        var backups = Directory
            .EnumerateFiles(_opt.BackupDir, $"{name}_*{ext}")
            .Select(f => new FileInfo(f))
            .OrderByDescending(f => f.LastWriteTime)
            .Skip(_opt.KeepBackups)
            .ToList();
        foreach (var f in backups)
        {
            try { f.Delete(); _log?.Info($"오래된 백업 삭제: {f.Name}"); }
            catch (Exception ex) { _log?.Warn($"오래된 백업 삭제 실패(무시): {f.Name} — {ex.Message}"); }
        }
    }

    private string DescribeRemoteFailure()
    {
        // 원인을 나눠 안내 (plan 3.1). 연결 확인은 짧은 시간만 기다린다.
        var server = ExtractServer(_opt.RemoteDbPath);
        if (server is not null && ProbeServer(server) is not null)
            return UnreachableMessage(server);
        return FileMissingMessage();
    }

    private static string UnreachableMessage(string server) =>
        $"메인 PC에 연결할 수 없습니다.\n({server})\n\n" +
        "메인 PC 전원과 Tailscale 연결 상태를 확인하세요.";

    private string FileMissingMessage() =>
        $"메인 PC의 DB 파일에 접근할 수 없습니다.\n{_opt.RemoteDbPath}\n\n" +
        "공유 폴더 설정과 파일 위치를 확인하세요.";

    private static string? ExtractServer(string uncPath)
    {
        // \\server\share\... → server  (\\server@SSL\... 같은 WebDAV 경로는 확인하지 않음)
        if (!uncPath.StartsWith(@"\\")) return null;
        var rest = uncPath[2..];
        int slash = rest.IndexOf('\\');
        var server = slash > 0 ? rest[..slash] : rest;
        return server.Length == 0 || server.Contains('@') || server is "." or "?" ? null : server;
    }

    /// <summary>
    /// 메인 PC 파일 공유 포트(445)에 <see cref="DbPullOptions.ConnectTimeout"/> 안에 연결되는지 본다.
    /// 되면 null, 안 되면 로그용 사유.
    /// </summary>
    private string? ProbeServer(string server)
    {
        try
        {
            using var cts = new CancellationTokenSource(_opt.ConnectTimeout);
            var task = Task.Run(async () =>
            {
                var addrs = IPAddress.TryParse(server, out var ip)
                    ? [ip]
                    : await Dns.GetHostAddressesAsync(server, cts.Token).ConfigureAwait(false);
                if (addrs.Length == 0) return "이름을 찾을 수 없음";
                using var tcp = new TcpClient(addrs[0].AddressFamily);
                await tcp.ConnectAsync(addrs, 445, cts.Token).ConfigureAwait(false);
                return null;
            });
            // 이름 찾기가 취소를 무시하고 오래 걸려도 정해진 시간만 기다린다
            if (!task.Wait(_opt.ConnectTimeout + TimeSpan.FromSeconds(1)))
                return $"{_opt.ConnectTimeout.TotalSeconds:N0}초 안에 응답 없음";
            return task.Result;
        }
        catch (AggregateException ae) when (ae.InnerException is OperationCanceledException)
        {
            return $"{_opt.ConnectTimeout.TotalSeconds:N0}초 안에 응답 없음";
        }
        catch (Exception ex)
        {
            var inner = ex is AggregateException { InnerException: { } ie } ? ie : ex;
            return inner.Message;
        }
    }

    /// <summary>메인 PC DB 파일이 있는지 정해진 시간 안에 확인한다. 시간을 넘기면 timedOut=true.</summary>
    private bool RemoteExistsWithinTimeout(out bool timedOut)
    {
        var path = _opt.RemoteDbPath;
        var task = Task.Run(() => File.Exists(path));
        timedOut = !task.Wait(_opt.FileCheckTimeout);
        return !timedOut && task.Result;
    }

    private static bool IsUnlocked(string path)
    {
        try
        {
            using var s = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            return true;
        }
        catch { return false; }
    }

    private static async Task<byte[]> ComputeFileHashAsync(string path, CancellationToken ct)
    {
        await using var fs = new FileStream(path, FileMode.Open, FileAccess.Read,
            FileShare.Read, 1024 * 1024, FileOptions.SequentialScan);
        using var sha = SHA256.Create();
        return await sha.ComputeHashAsync(fs, ct);
    }

    private static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch { /* 무시 */ }
    }
}
