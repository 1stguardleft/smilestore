using SmileStore.Core.DbPull;
using SmileStore.Core.Storage;

namespace SmileStore.App.Forms;

/// <summary>
/// 판매박사 DB 가져오기 진행 화면(진행률·취소). 비상용 (2026-12-15, requirement 5.3) :
/// 판매박사 서버에 접속하지 못했을 때 비상 창(<see cref="PanmaeGate"/>)에서 [메인 PC에서 가져오기]를 고르면 뜬다.
/// 실패 사유는 <see cref="ErrorMessage"/>, 사용자가 그만뒀으면 <see cref="Canceled"/>로 넘기고 화면 안내는 호출 측이 한다.
/// </summary>
public sealed class DbPullForm : Form
{
    private readonly AppHost _host;
    private readonly AntdUI.Progress _bar = new() { Dock = DockStyle.Top, Height = 16, Shape = AntdUI.TShapeProgress.Round, Fill = AppStyle.Pine, Back = AppStyle.Subtle, ForeColor = AppStyle.TextSecondary };   // AntdUI 진행 막대 (2026-12-17)
    private readonly Label _status = new() { Dock = DockStyle.Top, Height = 64, Font = AppStyle.Font(10.5f), ForeColor = AppStyle.TextPrimary };
    private readonly AntdUI.Button _cancel = AppStyle.SecondaryButton("그만두기");
    private CancellationTokenSource? _cts;
    private bool _running;
    private DbCompareInfo? _cmp; // 점검에서 얻은 메인 PC·사무 PC DB 정보(이력 기록용)

    /// <summary>가져오기(교체)가 끝까지 성공했는지.</summary>
    public bool Succeeded { get; private set; }

    /// <summary>실패·취소 사유(쉬운 말). 성공이면 null.</summary>
    public string? ErrorMessage { get; private set; }

    /// <summary>사용자가 [그만두기]를 눌러 그만뒀는지(실패가 아님).</summary>
    public bool Canceled { get; private set; }

    public DbPullForm(AppHost host)
    {
        _host = host;
        Text = Ui.Title + " - 판매박사 자료 가져오기";
        if (AppStyle.AppIcon is { } icon) Icon = icon;
        StartPosition = FormStartPosition.CenterParent;
        ClientSize = new Size(540, 196);
        Font = AppStyle.Body();
        BackColor = Color.White;
        Padding = new Padding(24, 20, 24, 12);
        _cancel.Height = AppStyle.BtnNormal; AppStyle.FitWidth(_cancel, 40, 110); _cancel.Enabled = false;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;

        _status.Text = "메인 PC에서 판매박사 자료를 가져와요.\n잠시 기다려 주세요.";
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
            Fail("설정에 메인 PC 판매박사 자료 위치가 비어 있어요.\n설정에서 먼저 입력해 주세요.");
            return;
        }

        var svc = new DbPullService(opt, _host.Log);

        // 1) 사전 점검 (판매박사 실행 중, DB 사용 중, 메인 PC 연결)
        // 메인 PC가 꺼졌거나 네트워크가 끊겨도 화면이 멈추지 않게 따로 확인한다(연결 확인은 몇 초만 기다림)
        _status.Text = "메인 PC 연결을 확인하는 중이에요...\n잠시 기다려 주세요.";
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
        catch (Exception ex) { _host.Log.Error("DB 가져오기 점검", ex); Fail(UnknownFailure); return; }
        _cmp = cmp;

        _host.Log.Info($"DB 가져오기 시작: 메인 PC {cmp.RemoteModified:yyyy-MM-dd HH:mm} / 이 PC {cmp.LocalModified:yyyy-MM-dd HH:mm}");
        _status.Text = $"메인 PC 판매박사 자료({cmp.RemoteModified:M월 d일 HH:mm} 기준)를 가져오는 중이에요...\n큰 파일이라 몇 분 걸릴 수 있어요.";

        // 2) 복사 실행
        _running = true;
        _cancel.Enabled = true;
        _cts = new CancellationTokenSource();
        var progress = new Progress<DbPullProgress>(p =>
        {
            _bar.Value = (float)Math.Clamp(p.Percent / 100.0, 0, 1);
            _status.Text = $"메인 PC에서 판매박사 자료를 가져오는 중이에요...  {p.Percent:N0}%\n" +
                           "큰 파일이라 몇 분 걸릴 수 있어요.";
        });

        try
        {
            var result = await svc.RunAsync(progress, _cts.Token);
            if (result.Outcome == DbPullOutcome.Canceled)
            {
                Canceled = true;
                ErrorMessage = "가져오기를 그만뒀어요.";
                RecordHistory(DbPullLogRepository.ResultCanceled, ErrorMessage);
            }
            else
            {
                _bar.Value = 1f;
                Succeeded = true;
                RecordHistory(DbPullLogRepository.ResultSuccess,
                    result.BackupPath is { } bp ? $"기존 DB 백업: {bp}" : null);
            }
        }
        catch (DbPullException ex) { ErrorMessage = ex.Message; RecordHistory(DbPullLogRepository.ResultFailed, ex.Message); }
        catch (Exception ex) { _host.Log.Error("DB 가져오기", ex); ErrorMessage = UnknownFailure; RecordHistory(DbPullLogRepository.ResultFailed, ex.Message); }
        finally
        {
            _running = false;
            _cancel.Enabled = false;
            _cts?.Dispose();
            _cts = null;
        }
        Close();
    }

    // 알 수 없는 오류 : 원문은 로그에만, 사무원에게는 쉬운 말
    private const string UnknownFailure = "뜻밖의 문제로 가져오지 못했어요. [문제 기록] 화면을 사진 찍어 보내 주세요.";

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
