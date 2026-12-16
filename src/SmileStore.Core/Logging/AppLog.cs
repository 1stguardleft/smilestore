using System.Text;

namespace SmileStore.Core.Logging;

public enum LogLevel { Info, Warn, Error }

/// <summary>
/// 파일 기반 로거. logs\yyyy-MM-dd.log 에 한 줄씩 기록한다.
/// 모든 작업 단위에서 공용으로 사용하며, 쓰기 실패가 프로그램을 멈추지 않도록 예외를 삼킨다.
/// </summary>
public sealed class AppLog
{
    private readonly string _logDir;
    private readonly object _gate = new();

    public AppLog(string logDirectory)
    {
        _logDir = logDirectory;
        Directory.CreateDirectory(_logDir);
    }

    public void Info(string message) => Write(LogLevel.Info, message, null);
    public void Warn(string message) => Write(LogLevel.Warn, message, null);
    public void Error(string message, Exception? ex = null) => Write(LogLevel.Error, message, ex);

    public void Write(LogLevel level, string message, Exception? ex)
    {
        var now = DateTime.Now;
        var sb = new StringBuilder();
        sb.Append(now.ToString("yyyy-MM-dd HH:mm:ss"))
          .Append("  [").Append(level.ToString().ToUpperInvariant()).Append("]  ")
          .Append(message);
        // 예외는 안쪽 예외(InnerException)·여러 개 묶인 예외까지 모두 남긴다(2026-12-16, 예전엔 바깥 메시지·위치만).
        // 이어지는 줄은 들여써서 문제 기록 화면이 앞 기록의 '자세히'로 붙인다.
        if (ex is not null)
        {
            sb.Append("\n    ").Append(ex.GetType().Name).Append(": ").Append(ex.Message);
            string detail;
            try { detail = ex.ToString(); } catch { detail = ex.StackTrace ?? ""; }
            foreach (var l in detail.Split('\n'))
                if (l.TrimEnd('\r').Length > 0) sb.Append("\n    ").Append(l.TrimEnd('\r'));
        }

        var line = sb.ToString();
        try
        {
            lock (_gate)
            {
                var path = Path.Combine(_logDir, now.ToString("yyyy-MM-dd") + ".log");
                File.AppendAllText(path, line + Environment.NewLine, new UTF8Encoding(false));
            }
        }
        catch
        {
            // 로그 기록 실패가 작업을 중단시키지 않도록 무시한다.
        }
    }

    public string LogDirectory => _logDir;
}
