using SmileStore.App.Controls;
using SmileStore.Core.Firebird;
using SmileStore.Core.Storage;

namespace SmileStore.App.Views;

/// <summary>설정 뷰. 경로·백업·포탈 계정을 편집한다. 비밀번호는 DPAPI로 저장. 화면은 AntdUI(2026-12-11).</summary>
public sealed class SettingsView : UserControl
{
    private readonly AppHost _host;
    private readonly AntdUI.Input _panmaeDb = Tb();
    private readonly AntdUI.Input _mainShare = Tb();
    private readonly AntdUI.Input _process = Tb();
    private readonly AntdUI.Input _backupDir = Tb("비워 두면 기본 폴더");
    private readonly AntdUI.Input _keepBackups = Tb("30");
    private readonly AntdUI.Input _safetyStock = Tb("0");
    private readonly AntdUI.Switch _useLocalOnFail = new() { Size = new Size(52, 28), Margin = new Padding(0, 2, 12, 0) };
    private readonly AntdUI.Input _dataRoot = Tb();
    private readonly Dictionary<AntdUI.Input, AntdUI.Button> _browse = new();   // 경로 칸 → [찾아보기]
    // 판매박사 서버 접속 (2026-12-13)
    private readonly AntdUI.Switch _useServer = new() { Size = new Size(52, 28), Margin = new Padding(0, 2, 12, 0) };
    private readonly AntdUI.Switch _slipWrite = new() { Size = new Size(52, 28), Margin = new Padding(0, 2, 12, 0) };
    private readonly AntdUI.Input _svHost = Tb("예: 100.x.x.x (Tailscale IP) 또는 PC 이름");
    private readonly AntdUI.Input _svPort = Tb("3050");
    private readonly AntdUI.Input _svDb = Tb("서버 PC 기준 경로, 예: C:\\한국데이터베이스\\...\\SALE_ACE_DATA.FDB");
    private readonly AntdUI.Input _svUser = Tb("SYSDBA");
    private readonly AntdUI.Input _svPw = Tb("새 비밀번호");
    private readonly AntdUI.Button _svTest = AppStyle.SecondaryButton("접속 시험");
    private readonly Label _svState = new() { AutoSize = true, Font = AppStyle.Font(9.5f), ForeColor = AppStyle.TextSecondary, Margin = new Padding(12, 12, 0, 0) };
    private readonly AntdUI.Input _portalId = Tb();
    private readonly AntdUI.Input _portalPw = Tb("새 비밀번호");
    private readonly AntdUI.Alert _pwState = new() { Height = 40, Radius = 8, Font = AppStyle.Font(9.5f) };
    private readonly AntdUI.Button _save = AntdKit.Primary("저장");

    public SettingsView(AppHost host)
    {
        AntdKit.EnsureTheme();
        _host = host;
        _save.Size = new Size(150, 48);
        BackColor = AppStyle.PageBg;
        _portalPw.UseSystemPasswordChar = true;
        _svPw.UseSystemPasswordChar = true;
        _svTest.Click += async (_, _) => await TestServerAsync();
        _save.Click += OnSave;
        Build();
        Load += (_, _) => LoadValues();
    }

    private const int MaxW = 980;

    private void Build()
    {
        var root = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoScroll = true };

        var head = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false, Margin = new Padding(0, 0, 0, 12) };
        head.Controls.Add(new Label { Text = "설정", AutoSize = true, Font = AppStyle.PageTitle(), ForeColor = AppStyle.TextPrimary, Margin = new Padding(0, 0, 0, 4) });
        head.Controls.Add(new Label { Text = "처음 한 번만 맞춰 두면 됩니다. 바꾼 뒤에는 아래 [저장]을 눌러 주세요.", AutoSize = true, Font = AppStyle.Font(10f), ForeColor = AppStyle.TextSecondary, Margin = new Padding(1, 0, 0, 0) });
        root.Controls.Add(head);

        var db = Section("판매박사 DB", "일정산 때마다 메인 PC의 판매박사 DB를 이 PC로 가져와 읽습니다.",
            ("이 PC 판매박사 DB 경로", _panmaeDb, null),
            ("메인 PC 공유 경로 (DB 파일)", _mainShare, null),
            ("판매박사 실행 파일 이름", _process, ".exe는 빼고 적어요"),
            ("DB 백업 폴더", _backupDir, "비워 두면 기본 폴더를 써요"),
            ("백업 보관 개수", _keepBackups, null));
        AddSwitch(db, _useLocalOnFail, "메인 PC DB를 못 가져오면 물어본 뒤 이 PC DB로 정산하기",
            "보통은 꺼 두세요. 켜면 메인 PC가 꺼져 있을 때도 이 PC의 (오래됐을 수 있는) DB로 정산할 수 있어요.");
        root.Controls.Add(db);
        var server = Section("판매박사 서버 접속",
            "판매박사 PC에 Firebird 서버를 두고 쓰는 경우, DB를 가져오지 않고 그 서버에서 바로 읽습니다. 보통은 꺼 두세요.",
            ("서버 주소", _svHost, null),
            ("포트", _svPort, "보통 3050"),
            ("DB 경로 (서버 PC 기준)", _svDb, "서버 PC에서 보이는 경로"),
            ("사용자", _svUser, "보통 SYSDBA"),
            ("비밀번호", _svPw, "저장돼 있으면 비워 두세요"));
        AddSwitch(server, _useServer, "판매박사 서버에 바로 접속하기",
            "켜면 일정산 때 메인 PC DB를 가져오지 않고 위 서버에서 바로 읽어요. [접속 시험]으로 먼저 확인하세요.");
        AddSwitch(server, _slipWrite, "발주서에서 판매박사에 전표 넣기 (시험 중)",
            "켜면 [판매박사 전표 미리 보기]에서 위 서버 DB에 전표를 넣을 수 있어요. 지금은 시험용 복사본 DB를 가리킬 때만 켜세요.");
        AddTestRow(server);
        root.Controls.Add(server);
        root.Controls.Add(Section("자료 폴더", "일정산 결과 엑셀을 두는 완료 폴더가 만들어지는 위치입니다. 바꾸면 다음 실행부터 적용돼요.",
            ("자료 폴더", _dataRoot, null)));
        root.Controls.Add(Section("파트너포탈", "세븐일레븐 입고 · 반품 자료를 자동으로 내려받을 때 쓰는 계정입니다.",
            ("아이디", _portalId, null),
            ("비밀번호", _portalPw, null)));
        root.Controls.Add(Section("발주서", "[출고 채우기] 계산 : 지난주·전전주 판매량 평균 + 안전재고 − 오늘 재고.",
            ("안전재고 (품목마다 더할 개수)", _safetyStock, "0이면 판매량만큼만 채워요")));

        var buttons = new FlowLayoutPanel { Height = 60, FlowDirection = FlowDirection.RightToLeft, WrapContents = false, Margin = new Padding(0, 4, 0, 0) };
        _save.Margin = new Padding(0, 6, 0, 0);
        buttons.Controls.Add(_save);
        root.Controls.Add(buttons);

        void Fit()
        {
            int w = Math.Min(MaxW, root.ClientSize.Width - (root.VerticalScroll.Visible ? 4 : 0) - 2);
            foreach (Control c in root.Controls) if (c != head) c.Width = w - c.Margin.Horizontal;
        }
        root.Resize += (_, _) => Fit();
        Controls.Add(root);
    }

    private const int RowH = 52;

    /// <summary>둥근 카드(AntdUI.Panel) 한 장에 제목·설명과 '이름 | 입력칸' 줄을 넣는다.</summary>
    private AntdUI.Panel Section(string title, string desc, params (string label, AntdUI.Input box, string? hint)[] rows)
    {
        bool hasPw = rows.Any(r => r.box == _portalPw);
        int height = 22 + 30 + 30 + rows.Length * RowH + (hasPw ? 48 : 0) + 18;
        var card = AntdKit.Card(height, new Padding(26, 20, 26, 14));
        var layout = AntdKit.CardLayout(2);
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 260));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));

        var t = new Label { Text = title, AutoSize = true, Font = AppStyle.Section(), ForeColor = AppStyle.TextPrimary, Margin = new Padding(0, 0, 0, 4) };
        var d = new Label { Text = desc, AutoSize = true, Font = AppStyle.Font(9.5f), ForeColor = AppStyle.Faint, Margin = new Padding(0, 0, 0, 10) };
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 30));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 30));
        layout.Controls.Add(t, 0, 0); layout.SetColumnSpan(t, 2);
        layout.Controls.Add(d, 0, 1); layout.SetColumnSpan(d, 2);

        int r = 2;
        foreach (var (label, box, hint) in rows)
        {
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, RowH));
            var names = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false, Anchor = AnchorStyles.Left, Margin = new Padding(0) };
            names.Controls.Add(new Label { Text = label, AutoSize = true, Font = AppStyle.Font(10.5f), ForeColor = AppStyle.TextPrimary, Margin = new Padding(0) });
            if (hint is not null)
                names.Controls.Add(new Label { Text = hint, AutoSize = true, Font = AppStyle.Font(8.5f), ForeColor = AppStyle.Faint, Margin = new Padding(0, 1, 0, 0) });
            layout.Controls.Add(names, 0, r);
            box.Dock = DockStyle.Fill;
            box.Margin = new Padding(0, 4, 0, 4);
            if (BrowseFor(box) is { } browse)
            {
                // 경로 칸 : 직접 적지 않고 [찾아보기]로 고름 (2026-12-13 사용자 요청). 칸을 눌러도 선택 창이 열림
                box.ReadOnly = true;
                box.Cursor = Cursors.Hand;
                var btn = AppStyle.SecondaryButton("찾아보기");
                _browse[box] = btn;
                box.Click += (_, _) => { if (btn.Enabled) browse(); };
                btn.Height = 42; AppStyle.FitWidth(btn, 32); btn.Dock = DockStyle.Right; btn.Margin = new Padding(0);
                btn.Click += (_, _) => browse();
                var cell = new Panel { Dock = DockStyle.Fill, Margin = new Padding(0, 4, 0, 4), Padding = new Padding(0) };
                box.Margin = new Padding(0);
                cell.Controls.Add(box);
                cell.Controls.Add(new Panel { Dock = DockStyle.Right, Width = 8 });
                cell.Controls.Add(btn);
                layout.Controls.Add(cell, 1, r);
            }
            else layout.Controls.Add(box, 1, r);
            r++;
            if (box == _portalPw)
            {
                layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 48));
                _pwState.Dock = DockStyle.Fill;
                _pwState.Margin = new Padding(6, 4, 6, 4); // Alert는 테두리를 바깥쪽으로 조금 넓게 그려서 양옆을 줄여 입력칸과 맞춤
                layout.Controls.Add(_pwState, 1, r++);
            }
        }
        card.Controls.Add(layout);
        return card;
    }

    /// <summary>서버 접속 카드 맨 아래에 [접속 시험] + 결과 한 줄을 붙인다.</summary>
    private void AddTestRow(AntdUI.Panel card)
    {
        const int h = 60;
        var layout = (TableLayoutPanel)card.Controls[0];
        var row = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0, 6, 0, 0) };
        _svTest.Height = 44; AppStyle.FitWidth(_svTest, 40); _svTest.Margin = new Padding(0);
        row.Controls.Add(_svTest);
        row.Controls.Add(_svState);
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, h));
        layout.Controls.Add(row, 0, layout.RowStyles.Count - 1);
        layout.SetColumnSpan(row, 2);
        card.Height += h;
    }

    /// <summary>
    /// 지금 화면에 적힌 서버 정보로 접속해 본다(저장 전에도 가능, 읽기만). 비밀번호 칸이 비어 있으면 저장된 비밀번호를 쓴다.
    /// </summary>
    private async Task TestServerAsync()
    {
        var sv = ServerFromInputs();
        if (sv.Host.Length == 0 || sv.Database.Length == 0)
        {
            Ui.Warn(this, "서버 주소와 DB 경로를 먼저 적어 주세요.");
            return;
        }
        _svTest.Enabled = false;
        _svState.ForeColor = AppStyle.TextSecondary;
        _svState.Text = "접속하는 중...";
        try
        {
            var opt = AppHost.ServerOptions(sv);
            var (last, n) = await Task.Run(() => PanmaeDbTester.Test(opt));
            _svState.ForeColor = AppStyle.OkGreenText;
            _svState.Text = $"✓ 접속됨 · 전표 {n:N0}장 · 마지막 전표 {(last is { } d ? d.ToString("yyyy-MM-dd") : "없음")}";
            _host.Log.Info($"판매박사 서버 접속 시험 성공: {sv} (사용자 {sv.User}), 전표 {n}장, 마지막 {last:yyyy-MM-dd}");
        }
        catch (PanmaeReadException ex)
        {
            _svState.ForeColor = AppStyle.CheckRedText;
            _svState.Text = "✗ 접속하지 못했어요";
            _host.Log.Warn($"판매박사 서버 접속 시험 실패: {sv} (사용자 {sv.User}) - {ex.InnerException?.Message ?? ex.Message}");
            Ui.Warn(this, ex.Message);
        }
        catch (Exception ex)
        {
            _svState.ForeColor = AppStyle.CheckRedText;
            _svState.Text = "✗ 접속하지 못했어요";
            _host.Log.Error($"판매박사 서버 접속 시험: {sv}", ex);
            Ui.Warn(this, $"판매박사 서버에 접속하지 못했습니다.\n서버 주소·포트가 맞는지, 서버 PC 방화벽에서 포트가 열려 있는지 확인해 주세요.\n\n오류 : {ex.Message}");
        }
        finally { _svTest.Enabled = true; }
    }

    private PanmaeServer ServerFromInputs() => new(
        _svHost.Text.Trim(),
        int.TryParse(_svPort.Text.Trim(), out var p) && p is > 0 and < 65536 ? p : 3050,
        _svDb.Text.Trim(),
        _svUser.Text.Trim().Length == 0 ? "SYSDBA" : _svUser.Text.Trim(),
        _svPw.Text.Length > 0 ? _svPw.Text : _host.Settings.GetPanmaeServerPassword() ?? "");

    /// <summary>카드 맨 아래에 '스위치 + 설명' 한 줄을 붙이고 카드 높이를 늘린다.</summary>
    private static void AddSwitch(AntdUI.Panel card, AntdUI.Switch sw, string text, string hint)
    {
        const int optH = 70;
        var layout = (TableLayoutPanel)card.Controls[0];
        var row = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.LeftToRight, WrapContents = false, Margin = new Padding(0, 10, 0, 0) };
        var texts = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false, Margin = new Padding(0) };
        var title = new Label { Text = text, AutoSize = true, Font = AppStyle.Font(10.5f), ForeColor = AppStyle.TextPrimary, Margin = new Padding(0, 3, 0, 0), Cursor = Cursors.Hand };
        title.Click += (_, _) => { if (sw.Enabled) sw.Checked = !sw.Checked; };
        texts.Controls.Add(title);
        texts.Controls.Add(new Label { Text = hint, AutoSize = true, Font = AppStyle.Font(8.5f), ForeColor = AppStyle.Faint, Margin = new Padding(0, 2, 0, 0) });
        row.Controls.Add(sw);
        row.Controls.Add(texts);
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, optH));
        layout.Controls.Add(row, 0, layout.RowStyles.Count - 1);
        layout.SetColumnSpan(row, 2);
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
        _safetyStock.Text = s.GetInt(SettingsRepository.KeyOrderSafetyStock, 0).ToString();
        _useLocalOnFail.Checked = s.Get(SettingsRepository.KeyUseLocalDbOnPullFail) == "1";
        _dataRoot.Text = s.Get(SettingsRepository.KeyDataRootDir) ?? _host.DataRootDir;
        _useServer.Checked = _host.UsesPanmaeServer;
        _slipWrite.Checked = s.Get(SettingsRepository.KeyPanmaeSlipWrite) == "1";
        _svHost.Text = s.Get(SettingsRepository.KeyPanmaeServerHost) ?? "";
        _svPort.Text = s.Get(SettingsRepository.KeyPanmaeServerPort) ?? "3050";
        _svDb.Text = s.Get(SettingsRepository.KeyPanmaeServerDb) ?? "";
        _svUser.Text = s.Get(SettingsRepository.KeyPanmaeServerUser) ?? "SYSDBA";
        _svPw.Text = "";
        _svPw.PlaceholderText = s.HasPanmaeServerPassword() ? "저장됨 · 바꿀 때만 입력" : "새 비밀번호";
        _svState.Text = "";
        _portalId.Text = s.Get(SettingsRepository.KeyPortalId) ?? "";
        _portalPw.Text = "";
        if (s.HasPortalPassword())
        {
            _pwState.Icon = AntdUI.TType.Success;
            _pwState.Text = "비밀번호 저장됨 · 바꾸려면 새로 입력하고, 그대로 두려면 비워 두세요.";
        }
        else
        {
            _pwState.Icon = AntdUI.TType.Warn;
            _pwState.Text = "비밀번호가 저장되어 있지 않습니다.";
        }

        if (_host.IsDevelopment)
        {
            _panmaeDb.Text = _host.ResolvePanmaeDbPath() ?? _panmaeDb.Text;
            _panmaeDb.ReadOnly = true;
            if (_browse.TryGetValue(_panmaeDb, out var b)) { b.Enabled = false; _panmaeDb.Cursor = Cursors.Default; }   // 개발 모드는 db 폴더 고정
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
                new(SettingsRepository.KeyOrderSafetyStock,
                    int.TryParse(_safetyStock.Text.Trim(), out var ss) && ss >= 0 && ss <= 999 ? ss.ToString() : "0"),
                new(SettingsRepository.KeyUseLocalDbOnPullFail, _useLocalOnFail.Checked ? "1" : "0"),
                new(SettingsRepository.KeyDataRootDir, _dataRoot.Text.Trim()),
                new(SettingsRepository.KeyPortalId, _portalId.Text.Trim()),
                new(SettingsRepository.KeyPanmaeConnMode, _useServer.Checked ? "server" : "file"),
                new(SettingsRepository.KeyPanmaeSlipWrite, _slipWrite.Checked ? "1" : "0"),
                new(SettingsRepository.KeyPanmaeServerHost, _svHost.Text.Trim()),
                new(SettingsRepository.KeyPanmaeServerPort,
                    int.TryParse(_svPort.Text.Trim(), out var port) && port is > 0 and < 65536 ? port.ToString() : "3050"),
                new(SettingsRepository.KeyPanmaeServerDb, _svDb.Text.Trim()),
                new(SettingsRepository.KeyPanmaeServerUser, _svUser.Text.Trim().Length == 0 ? "SYSDBA" : _svUser.Text.Trim()),
            };
            if (!_host.IsDevelopment)
                values.Add(new(SettingsRepository.KeyPanmaeDbPath, _panmaeDb.Text.Trim()));

            // 바뀐 항목만 기록(이전 → 새 값). 비밀번호는 값 없이 '바뀜'만 남긴다.
            var changes = values
                .Where(v => (s.Get(v.Key) ?? "") != (v.Value ?? ""))
                .Select(v => $"{v.Key}: '{s.Get(v.Key)}' → '{v.Value}'")
                .ToList();
            s.SetMany(values);

            if (!string.IsNullOrEmpty(_svPw.Text))
            {
                s.SetPanmaeServerPassword(_svPw.Text);
                changes.Add("판매박사 서버 비밀번호: 새로 저장(값은 기록하지 않음)");
            }
            if (_useServer.Checked && (_svHost.Text.Trim().Length == 0 || _svDb.Text.Trim().Length == 0))
                Ui.Warn(this, "판매박사 서버 접속을 켰는데 서버 주소나 DB 경로가 비어 있어요.\n채운 뒤 다시 저장해 주세요.");
            else if (_slipWrite.Checked && !_useServer.Checked)
                Ui.Warn(this, "'판매박사에 전표 넣기'는 판매박사 서버 접속을 켰을 때만 쓸 수 있어요.\n(이 PC로 가져온 DB에 넣으면 메인 PC 판매박사에는 전표가 생기지 않아요)");
            if (!string.IsNullOrEmpty(_portalPw.Text))
            {
                s.SetPortalPassword(_portalPw.Text);
                changes.Add("파트너포탈 비밀번호: 새로 저장(값은 기록하지 않음)");
            }
            _host.Log.Info(changes.Count == 0
                ? "설정 저장: 바뀐 항목 없음"
                : $"설정 저장: {string.Join(" / ", changes)}");

            LoadValues();
            // 창 위쪽에 잠깐 떴다 사라지는 알림(5초)
            if (FindForm() is { } form)
                AntdUI.Message.success(form, "설정을 저장했습니다. 자료 폴더 변경은 다음 실행부터 적용됩니다.", AppStyle.Font(10.5f), 5);
        });
    }

    /// <summary>경로 칸이면 선택 창을 여는 동작, 아니면 null.</summary>
    private Action? BrowseFor(AntdUI.Input box)
    {
        if (box == _panmaeDb) return () => PickFile(_panmaeDb);
        if (box == _dataRoot) return () => PickFolder(_dataRoot, "일정산 자료를 둘 폴더를 고르세요");
        return null;
    }

    /// <summary>판매박사 DB 파일(.FDB) 고르기. 지금 경로의 폴더에서 시작.</summary>
    private void PickFile(AntdUI.Input box)
    {
        using var dlg = new OpenFileDialog
        {
            Title = "이 PC의 판매박사 DB 파일을 고르세요",
            Filter = "판매박사 DB (*.fdb)|*.fdb|모든 파일 (*.*)|*.*",
            CheckFileExists = true,
            RestoreDirectory = true,
        };
        var cur = box.Text.Trim();
        try
        {
            if (cur.Length > 0 && Directory.Exists(Path.GetDirectoryName(cur)))
            {
                dlg.InitialDirectory = Path.GetDirectoryName(cur);
                dlg.FileName = Path.GetFileName(cur);
            }
        }
        catch (ArgumentException) { }   // 잘못된 경로 글자면 기본 위치에서 시작
        if (dlg.ShowDialog(FindForm()) == DialogResult.OK) box.Text = dlg.FileName;
    }

    /// <summary>폴더 고르기. 지금 폴더에서 시작.</summary>
    private void PickFolder(AntdUI.Input box, string title)
    {
        using var dlg = new FolderBrowserDialog { Description = title, UseDescriptionForTitle = true, ShowNewFolderButton = true };
        var cur = box.Text.Trim();
        if (cur.Length > 0 && Directory.Exists(cur)) dlg.InitialDirectory = cur;
        if (dlg.ShowDialog(FindForm()) == DialogResult.OK) box.Text = dlg.SelectedPath;
    }

    private static AntdUI.Input Tb(string? placeholder = null) => new()
    {
        Font = AppStyle.Body(), Radius = 8, Height = 42, PlaceholderText = placeholder ?? "",
    };
}
