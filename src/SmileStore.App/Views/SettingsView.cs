using SmileStore.Core.Storage;

namespace SmileStore.App.Views;

/// <summary>설정 뷰. 경로·백업·포탈 계정을 편집한다. 비밀번호는 DPAPI로 저장.</summary>
public sealed class SettingsView : UserControl
{
    private readonly AppHost _host;
    private readonly TextBox _panmaeDb = Tb();
    private readonly TextBox _mainShare = Tb();
    private readonly TextBox _process = Tb();
    private readonly TextBox _backupDir = Tb();
    private readonly TextBox _keepBackups = Tb();
    private readonly TextBox _dataRoot = Tb();
    private readonly TextBox _portalId = Tb();
    private readonly TextBox _portalPw = Tb();
    private readonly Label _pwState = new() { AutoSize = true, ForeColor = AppStyle.GrayText, Font = AppStyle.Small() };

    public SettingsView(AppHost host)
    {
        _host = host;
        BackColor = AppStyle.PageBg;
        _portalPw.UseSystemPasswordChar = true;
        Build();
        Load += (_, _) => LoadValues();
    }

    private void Build()
    {
        var title = new Label { Text = "설정", Font = AppStyle.PageTitle(), ForeColor = AppStyle.TextPrimary, Dock = DockStyle.Top, Height = 56 };

        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 2,
            AutoScroll = true,
            Padding = new Padding(2, 4, 2, 4),
        };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 230));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));

        AddRow(layout, "사무 PC 판매박사 DB 경로", _panmaeDb);
        AddRow(layout, "메인 PC 공유 경로(DB 파일)", _mainShare);
        AddRow(layout, "판매박사 실행 파일 이름(.exe 제외)", _process);
        AddRow(layout, "판매박사 DB 백업 폴더", _backupDir);
        AddRow(layout, "백업 보관 개수", _keepBackups);
        AddRow(layout, "자료 폴더(넣는곳·완료 상위)", _dataRoot);
        AddRow(layout, "파트너포탈 아이디", _portalId);
        AddRow(layout, "파트너포탈 비밀번호", _portalPw);
        AddRow(layout, "", _pwState);

        var save = AppStyle.PrimaryButton("저장");
        save.Width = 120;
        save.Click += OnSave;
        var buttons = new FlowLayoutPanel { Dock = DockStyle.Bottom, FlowDirection = FlowDirection.RightToLeft, Height = 62, Padding = new Padding(6) };
        buttons.Controls.Add(save);

        Controls.Add(layout);
        Controls.Add(buttons);
        Controls.Add(title);
    }

    private void LoadValues()
    {
        var s = _host.Settings;
        _panmaeDb.Text = s.Get(SettingsRepository.KeyPanmaeDbPath) ?? "";
        _mainShare.Text = s.Get(SettingsRepository.KeyMainPcSharePath) ?? "";
        _process.Text = s.Get(SettingsRepository.KeyPanmaeProcess) ?? "";
        _backupDir.Text = s.Get(SettingsRepository.KeyBackupDir) ?? "";
        _keepBackups.Text = s.Get(SettingsRepository.KeyKeepBackups) ?? "30";
        _dataRoot.Text = s.Get(SettingsRepository.KeyDataRootDir) ?? _host.DataRootDir;
        _portalId.Text = s.Get(SettingsRepository.KeyPortalId) ?? "";
        _pwState.Text = s.HasPortalPassword()
            ? "비밀번호 저장됨 (바꾸려면 새로 입력, 그대로 두려면 비워 두세요)"
            : "비밀번호가 저장되어 있지 않습니다.";

        if (_host.IsDevelopment)
        {
            _panmaeDb.Text = _host.ResolvePanmaeDbPath() ?? _panmaeDb.Text;
            _panmaeDb.ReadOnly = true;
            _mainShare.Enabled = false;
            _process.Enabled = false;
        }
    }

    private void OnSave(object? sender, EventArgs e)
    {
        Ui.RunSafe(this, _host.Log, "설정 저장", () =>
        {
            var s = _host.Settings;
            var values = new List<KeyValuePair<string, string?>>
            {
                new(SettingsRepository.KeyMainPcSharePath, _mainShare.Text.Trim()),
                new(SettingsRepository.KeyPanmaeProcess, _process.Text.Trim()),
                new(SettingsRepository.KeyBackupDir, _backupDir.Text.Trim()),
                new(SettingsRepository.KeyKeepBackups,
                    int.TryParse(_keepBackups.Text, out var n) && n > 0 ? n.ToString() : "30"),
                new(SettingsRepository.KeyDataRootDir, _dataRoot.Text.Trim()),
                new(SettingsRepository.KeyPortalId, _portalId.Text.Trim()),
            };
            if (!_host.IsDevelopment)
                values.Add(new(SettingsRepository.KeyPanmaeDbPath, _panmaeDb.Text.Trim()));

            // 바뀐 항목만 기록(이전 → 새 값). 비밀번호는 값 없이 '바뀜'만 남긴다.
            var changes = values
                .Where(v => (s.Get(v.Key) ?? "") != (v.Value ?? ""))
                .Select(v => $"{v.Key}: '{s.Get(v.Key)}' → '{v.Value}'")
                .ToList();
            s.SetMany(values);

            if (!string.IsNullOrEmpty(_portalPw.Text))
            {
                s.SetPortalPassword(_portalPw.Text);
                _portalPw.Clear();
                changes.Add("파트너포탈 비밀번호: 새로 저장(값은 기록하지 않음)");
            }
            _host.Log.Info(changes.Count == 0
                ? "설정 저장: 바뀐 항목 없음"
                : $"설정 저장: {string.Join(" / ", changes)}");

            Ui.Info(this, "설정을 저장했습니다.\n자료 폴더 변경은 다음 실행부터 적용됩니다.");
            LoadValues();
        });
    }

    private static TextBox Tb() => new() { Dock = DockStyle.Fill, Margin = new Padding(3, 5, 3, 5), Font = AppStyle.Body() };

    private static void AddRow(TableLayoutPanel layout, string label, Control control)
    {
        layout.Controls.Add(new Label { Text = label, AutoSize = true, Anchor = AnchorStyles.Left, Font = AppStyle.Body(), Margin = new Padding(3, 9, 3, 3) });
        layout.Controls.Add(control);
    }
}
