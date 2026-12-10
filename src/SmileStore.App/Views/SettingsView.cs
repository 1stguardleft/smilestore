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
    private readonly CheckBox _useLocalOnFail = new()
    {
        Text = "메인 PC DB를 못 가져오면 물어본 뒤 이 PC DB로 정산하기",
        AutoSize = true, Font = AppStyle.Font(10.5f), ForeColor = AppStyle.TextPrimary, Margin = new Padding(0, 8, 0, 0),
    };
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

    private const int MaxW = 980;   // 입력칸이 너무 길어지지 않게 최대 폭

    private void Build()
    {
        var root = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoScroll = true };

        var head = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false, Margin = new Padding(0, 0, 0, 12) };
        head.Controls.Add(new Label { Text = "설정", AutoSize = true, Font = AppStyle.PageTitle(), ForeColor = AppStyle.TextPrimary, Margin = new Padding(0, 0, 0, 4) });
        head.Controls.Add(new Label { Text = "처음 한 번만 맞춰 두면 됩니다. 바꾼 뒤에는 아래 [저장]을 눌러 주세요.", AutoSize = true, Font = AppStyle.Font(10f), ForeColor = AppStyle.TextSecondary, Margin = new Padding(1, 0, 0, 0) });
        root.Controls.Add(head);

        root.Controls.Add(Section("판매박사 DB", "일정산 때마다 메인 PC의 판매박사 DB를 이 PC로 가져와 읽습니다.",
            ("이 PC 판매박사 DB 경로", _panmaeDb, null),
            ("메인 PC 공유 경로 (DB 파일)", _mainShare, null),
            ("판매박사 실행 파일 이름", _process, ".exe는 빼고 적어요"),
            ("DB 백업 폴더", _backupDir, "비워 두면 기본 폴더를 써요"),
            ("백업 보관 개수", _keepBackups, null)));
        AddOption((Card)root.Controls[^1], _useLocalOnFail,
            "보통은 꺼 두세요. 켜면 메인 PC가 꺼져 있을 때도 이 PC의 (오래됐을 수 있는) DB로 정산할 수 있어요.");
        root.Controls.Add(Section("자료 폴더", "넣는곳 · 완료 폴더가 만들어지는 위치입니다. 바꾸면 다음 실행부터 적용돼요.",
            ("자료 폴더", _dataRoot, null)));
        root.Controls.Add(Section("파트너포탈", "세븐일레븐 입고 · 반품 자료를 자동으로 내려받을 때 쓰는 계정입니다.",
            ("아이디", _portalId, null),
            ("비밀번호", _portalPw, null)));
        _pwState.Margin = new Padding(0);

        var save = AppStyle.PineButton("저장");
        save.AutoSize = false; save.Width = 140; save.Height = 44; save.Font = AppStyle.Font(11f, true);
        save.Click += OnSave;
        var buttons = new FlowLayoutPanel { Height = 54, FlowDirection = FlowDirection.RightToLeft, WrapContents = false, Margin = new Padding(0, 4, 0, 0) };
        save.Margin = new Padding(0, 6, 0, 0);
        buttons.Controls.Add(save);
        root.Controls.Add(buttons);

        // 화면 폭에 맞춰 늘어나되 MaxW를 넘지 않게
        void Fit()
        {
            int w = Math.Min(MaxW, root.ClientSize.Width - (root.VerticalScroll.Visible ? 4 : 0) - 2);
            foreach (Control c in root.Controls) if (c != head) c.Width = w - c.Margin.Horizontal;
        }
        root.Resize += (_, _) => Fit();
        Controls.Add(root);
    }

    /// <summary>제목·설명이 있는 카드 한 장에 '이름 | 입력칸' 줄을 넣는다.</summary>
    private Card Section(string title, string desc, params (string label, TextBox box, string? hint)[] rows)
    {
        const int rowH = 48;
        bool hasPw = rows.Any(r => r.box == _portalPw);
        int height = 20 + 30 + 28 + rows.Length * rowH + (hasPw ? 22 : 0) + 14;
        var card = new Card { Height = height, Margin = new Padding(0, 0, 0, 14), Padding = new Padding(24, 20, 24, 14) };

        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, Margin = new Padding(0) };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 260));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));

        var t = new Label { Text = title, AutoSize = true, Font = AppStyle.Section(), ForeColor = AppStyle.TextPrimary, Margin = new Padding(0, 0, 0, 4) };
        var d = new Label { Text = desc, AutoSize = true, Font = AppStyle.Font(9.5f), ForeColor = AppStyle.Faint, Margin = new Padding(0, 0, 0, 10) };
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 30));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 28));
        layout.Controls.Add(t, 0, 0); layout.SetColumnSpan(t, 2);
        layout.Controls.Add(d, 0, 1); layout.SetColumnSpan(d, 2);

        int r = 2;
        foreach (var (label, box, hint) in rows)
        {
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, rowH));
            var names = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false, Anchor = AnchorStyles.Left, Margin = new Padding(0) };
            names.Controls.Add(new Label { Text = label, AutoSize = true, Font = AppStyle.Font(10.5f), ForeColor = AppStyle.TextPrimary, Margin = new Padding(0) });
            if (hint is not null)
                names.Controls.Add(new Label { Text = hint, AutoSize = true, Font = AppStyle.Font(8.5f), ForeColor = AppStyle.Faint, Margin = new Padding(0, 1, 0, 0) });
            layout.Controls.Add(names, 0, r);
            var input = new InputBox(box) { Dock = DockStyle.Fill, Margin = new Padding(0, 6, 0, 6) };
            layout.Controls.Add(input, 1, r);
            r++;
            if (box == _portalPw)
            {
                layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 22));
                layout.Controls.Add(_pwState, 1, r++);
            }
        }
        card.Controls.Add(layout);
        return card;
    }

    /// <summary>카드 맨 아래에 체크 옵션 한 줄(설명 포함)을 붙이고 카드 높이를 늘린다.</summary>
    private static void AddOption(Card card, CheckBox box, string hint)
    {
        const int optH = 62;
        var layout = (TableLayoutPanel)card.Controls[0];
        var panel = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false, Margin = new Padding(0) };
        panel.Controls.Add(box);
        panel.Controls.Add(new Label { Text = hint, AutoSize = true, Font = AppStyle.Font(8.5f), ForeColor = AppStyle.Faint, Margin = new Padding(20, 1, 0, 0) });
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, optH));
        layout.Controls.Add(panel, 0, layout.RowStyles.Count - 1);
        layout.SetColumnSpan(panel, 2);
        card.Height += optH;
    }

    private void LoadValues()
    {
        var s = _host.Settings;
        _panmaeDb.Text = s.Get(SettingsRepository.KeyPanmaeDbPath) ?? "";
        _mainShare.Text = s.Get(SettingsRepository.KeyMainPcSharePath) ?? "";
        _process.Text = s.Get(SettingsRepository.KeyPanmaeProcess) ?? "";
        _backupDir.Text = s.Get(SettingsRepository.KeyBackupDir) ?? "";
        _keepBackups.Text = s.Get(SettingsRepository.KeyKeepBackups) ?? "30";
        _useLocalOnFail.Checked = s.Get(SettingsRepository.KeyUseLocalDbOnPullFail) == "1";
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
            _useLocalOnFail.Enabled = false; // 개발 모드는 가져오기를 하지 않음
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
                new(SettingsRepository.KeyUseLocalDbOnPullFail, _useLocalOnFail.Checked ? "1" : "0"),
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

    private static TextBox Tb() => new() { Font = AppStyle.Body() };
}
