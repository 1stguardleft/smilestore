using SmileStore.Core.DbPull;
using SmileStore.Core.Storage;

namespace SmileStore.App.Forms;

/// <summary>
/// 판매박사 DB 가져오기 진행 화면(진행률·취소).
/// 별도 메뉴 없이 일정산 실행 때마다 이 창이 떠서 메인 PC DB를 무조건 가져온다(요구사항 4·5.3).
/// 가져오지 못하면 일정산은 실패로 끝난다(설정 옵션이 켜져 있으면 물어본 뒤 이 PC DB로 계속) — 실패 사유는 <see cref="ErrorMessage"/>로 넘기고 화면 안내는 호출 측이 한다.
/// </summary>
public sealed class DbPullForm : Form
{
    private readonly AppHost _host;
    private readonly ProgressBar _bar = new() { Dock = DockStyle.Top, Height = 10, Minimum = 0, Maximum = 100 };
    private readonly Label _status = new() { Dock = DockStyle.Top, Height = 64, Font = AppStyle.Font(10.5f), ForeColor = AppStyle.TextPrimary };
    private readonly AntdUI.Button _cancel = AppStyle.SecondaryButton("취소");
    private CancellationTokenSource? _cts;
    private bool _running;
    private DbCompareInfo? _cmp; // 점검에서 얻은 메인 PC·사무 PC DB 정보(이력 기록용)

    /// <summary>가져오기(교체)가 끝까지 성공했는지.</summary>
    public bool Succeeded { get; private set; }

    /// <summary>실패·취소 사유(쉬운 말). 성공이면 null.</summary>
    public string? ErrorMessage { get; private set; }

    public DbPullForm(AppHost host)
    {
        _host = host;
        Text = Ui.Title + " - 판매박사 DB 가져오기";
        if (AppStyle.AppIcon is { } icon) Icon = icon;
        StartPosition = FormStartPosition.CenterParent;
        ClientSize = new Size(540, 196);
        Font = AppStyle.Body();
        BackColor = Color.White;
        Padding = new Padding(24, 20, 24, 12);
        _cancel.Width = 110; _cancel.Enabled = false;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;

        _status.Text = "메인 PC에서 판매박사 DB를 가져옵니다.\n잠시 기다려 주세요.";
        _cancel.Click += (_, _) => _cts?.Cancel();

        var buttons = new FlowLayoutPanel { Dock = DockStyle.Bottom, FlowDirection = FlowDirection.RightToLeft, Height = 50, Padding = new Padding(0, 8, 0, 0) };
        buttons.Controls.Add(_cancel);

        Controls.Add(_status);
        Controls.Add(_bar);
        Controls.Add(buttons);

        Shown += async (_, _) => await RunPullAsync();
        // 복사 중에 창을 닫으면 취소로 처리
        FormClosing += (_, e) => { if (_running) { _cts?.Cancel(); e.Cancel = true; } };
    }

    /// <summary>설정에서 가져오기 옵션을 만든다. 경로가 비어 있으면 null.</summary>
    public static DbPullOptions? BuildOptions(AppHost host)
    {
        var s = host.Settings;
        var local = s.Get(SettingsRepository.KeyPanmaeDbPath);
        var remote = s.Get(SettingsRepository.KeyMainPcSharePath);
        if (string.IsNullOrWhiteSpace(local) || string.IsNullOrWhiteSpace(remote)) return null;
        return new DbPullOptions
        {
            ProcessName = s.Get(SettingsRepository.KeyPanmaeProcess),
            LocalDbPath = local,
            RemoteDbPath = remote,
            BackupDir = s.Get(SettingsRepository.KeyBackupDir) is { Length: > 0 } b
                ? b : Path.Combine(host.BaseDir, "data", "db_backup"),
            KeepBackups = s.GetInt(SettingsRepository.KeyKeepBackups, 30),
        };
    }

    private async Task RunPullAsync()
    {
        var opt = BuildOptions(_host);
        if (opt is null)
        {
            Fail("설정에 판매박사 DB 경로 또는 메인 PC 공유 경로가 없습니다.\n설정에서 먼저 입력해 주세요.");
            return;
        }

        var svc = new DbPullService(opt, _host.Log);

        // 1) 사전 점검 (판매박사 실행 중, DB 사용 중, 메인 PC 연결)
        // 메인 PC가 꺼졌거나 네트워크가 끊겨도 화면이 멈추지 않게 따로 확인한다(연결 확인은 몇 초만 기다림)
        _status.Text = "메인 PC 연결을 확인하는 중입니다...\n잠시 기다려 주세요.";
        DbCompareInfo cmp;
        try
        {
            cmp = await Task.Run(() =>
            {
                svc.CheckPreconditions();
                return svc.GetComparison();
            });
        }
        catch (DbPullException ex) { Fail(ex.Message); return; }
        catch (Exception ex) { _host.Log.Error("DB 가져오기 점검", ex); Fail(ex.Message); return; }
        _cmp = cmp;

        _host.Log.Info($"DB 가져오기 시작: 메인 PC {cmp.RemoteModified:yyyy-MM-dd HH:mm} / 이 PC {cmp.LocalModified:yyyy-MM-dd HH:mm}");
        _status.Text = $"메인 PC DB({cmp.RemoteModified:M월 d일 HH:mm})를 가져오는 중입니다...\n기존 DB는 백업 폴더에 보관됩니다.";

        // 2) 복사 실행
        _running = true;
        _cancel.Enabled = true;
        _cts = new CancellationTokenSource();
        var progress = new Progress<DbPullProgress>(p =>
        {
            _bar.Value = Math.Min(100, (int)p.Percent);
            _status.Text = $"메인 PC에서 판매박사 DB를 가져오는 중...  {p.Percent:N0}%\n" +
                           $"({p.CopiedBytes / 1024.0 / 1024.0:N1} / {p.TotalBytes / 1024.0 / 1024.0:N1} MB)";
        });

        try
        {
            var result = await svc.RunAsync(progress, _cts.Token);
            if (result.Outcome == DbPullOutcome.Canceled)
            {
                ErrorMessage = "DB 가져오기를 취소했습니다.";
                RecordHistory(DbPullLogRepository.ResultCanceled, ErrorMessage);
            }
            else
            {
                _bar.Value = 100;
                Succeeded = true;
                RecordHistory(DbPullLogRepository.ResultSuccess,
                    result.BackupPath is { } bp ? $"기존 DB 백업: {bp}" : null);
            }
        }
        catch (DbPullException ex) { ErrorMessage = ex.Message; RecordHistory(DbPullLogRepository.ResultFailed, ex.Message); }
        catch (Exception ex) { _host.Log.Error("DB 가져오기", ex); ErrorMessage = ex.Message; RecordHistory(DbPullLogRepository.ResultFailed, ex.Message); }
        finally
        {
            _running = false;
            _cancel.Enabled = false;
            _cts?.Dispose();
            _cts = null;
        }
        Close();
    }

    private void Fail(string message)
    {
        ErrorMessage = message;
        RecordHistory(DbPullLogRepository.ResultFailed, message);
        Close();
    }

    /// <summary>
    /// 가져오기 결과를 db_pull_log에 남긴다. 사무 PC 정보는 '가져오기 전' 값이다.
    /// 기록 실패가 일정산을 막지 않도록 예외는 로그만 남기고 넘어간다.
    /// </summary>
    private void RecordHistory(string result, string? message)
    {
        try
        {
            new DbPullLogRepository(_host.Db).Add(new DbPullLogEntry
            {
                PulledAt = DateTime.Now,
                RemoteModified = _cmp?.RemoteModified,
                RemoteSize = _cmp?.RemoteSize,
                LocalModified = _cmp?.LocalModified,
                LocalSize = _cmp?.LocalSize,
                Result = result,
                Message = message,
            });
        }
        catch (Exception ex)
        {
            _host.Log.Warn($"DB 가져오기 이력 기록 실패: {ex.Message}");
        }
    }
}
