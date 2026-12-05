using SmileStore.Core.DbPull;
using SmileStore.Core.Storage;

namespace SmileStore.App.Forms;

/// <summary>
/// 판매박사 DB 가져오기 진행 화면(진행률·취소).
/// 별도 메뉴 없이, 일정산 실행 때 메인 PC DB가 더 최신이면 이 창이 떠서 바로 가져온다(요구사항 4·5.3).
/// </summary>
public sealed class DbPullForm : Form
{
    private readonly AppHost _host;
    private readonly ProgressBar _bar = new() { Dock = DockStyle.Top, Height = 28, Minimum = 0, Maximum = 100 };
    private readonly Label _status = new() { Dock = DockStyle.Top, Height = 60, Padding = new Padding(4), Font = new Font("맑은 고딕", 10f) };
    private readonly Button _cancel = new() { Text = "취소", Width = 130, Height = 36, Enabled = false };
    private CancellationTokenSource? _cts;
    private bool _running;

    /// <summary>가져오기(교체)가 끝까지 성공했는지.</summary>
    public bool Succeeded { get; private set; }

    public DbPullForm(AppHost host)
    {
        _host = host;
        Text = Ui.Title + " - 판매박사 DB 가져오기";
        StartPosition = FormStartPosition.CenterParent;
        ClientSize = new Size(520, 200);
        Font = new Font("맑은 고딕", 10f);
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;

        _status.Text = "메인 PC에 더 최신 판매박사 DB가 있어 먼저 가져옵니다.\n잠시 기다려 주세요.";
        _cancel.Click += (_, _) => _cts?.Cancel();

        var buttons = new FlowLayoutPanel { Dock = DockStyle.Bottom, FlowDirection = FlowDirection.RightToLeft, Height = 52, Padding = new Padding(10) };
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
            Ui.Warn(this, "설정에서 판매박사 DB 경로와 메인 PC 공유 경로를 먼저 입력해 주세요.");
            Close();
            return;
        }

        var svc = new DbPullService(opt, _host.Log);

        // 1) 사전 점검 (판매박사 실행 중, DB 사용 중, 메인 PC 연결)
        DbCompareInfo cmp;
        try
        {
            svc.CheckPreconditions();
            cmp = svc.GetComparison();
        }
        catch (DbPullException ex) { Ui.Warn(this, ex.Message); Close(); return; }
        catch (Exception ex) { _host.Log.Error("DB 가져오기 점검", ex); Ui.Error(this, ex.Message); Close(); return; }

        // 이 PC DB가 더 최신이면 덮어쓰기 전에 반드시 확인 (요구사항 4)
        if (cmp.LocalIsNewer)
        {
            var warn = $"메인 PC DB : {cmp.RemoteModified:yyyy-MM-dd HH:mm}\n" +
                       $"이 PC DB   : {cmp.LocalModified:yyyy-MM-dd HH:mm}\n\n" +
                       "[주의] 이 PC의 DB가 더 최신입니다!\n덮어쓰면 이 PC에서 작업한 내용이 사라질 수 있습니다.\n\n그래도 메인 PC DB로 교체할까요?";
            if (!Ui.Confirm(this, warn)) { Close(); return; }
        }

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
                Ui.Info(this, "가져오기를 취소했습니다. 기존 DB는 그대로 있습니다.");
            }
            else
            {
                _bar.Value = 100;
                Succeeded = true;
            }
        }
        catch (DbPullException ex) { Ui.Warn(this, ex.Message); }
        catch (Exception ex) { _host.Log.Error("DB 가져오기", ex); Ui.Error(this, ex.Message); }
        finally
        {
            _running = false;
            _cancel.Enabled = false;
            _cts?.Dispose();
            _cts = null;
        }
        Close();
    }
}
