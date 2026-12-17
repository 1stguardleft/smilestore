using SmileStore.Core.Stats;
using SmileStore.Core.Course;
using SmileStore.App.Controls;
using SmileStore.Core.Firebird;
using SmileStore.Core.Storage;

namespace SmileStore.App.Views;

/// <summary>
/// 설정 뷰. 경로·백업·포탈 계정을 편집한다. 비밀번호는 DPAPI로 저장. 화면은 AntdUI(2026-12-11).
/// UI 점검(2026-12-15) : 판매박사 연결·비상용 사본 칸은 '관리자용 칸 보기'로 접고 펴기, 바꾼 내용 표시·떠날 때 저장 묻기,
/// '전표 넣기'는 켤 때 확인 + 켜져 있으면 빨간 띠, 숫자 칸이 잘못되면 저장하지 않고 알려 줌.
/// </summary>
public sealed class SettingsView : UserControl
{
    private readonly AppHost _host;
    private readonly AntdUI.Input _panmaeDb = Tb();
    private readonly AntdUI.Input _mainShare = Tb();
    private readonly AntdUI.Input _process = Tb();
    private readonly AntdUI.Input _backupDir = Tb("비워 두면 기본 폴더");
    private readonly AntdUI.Input _keepBackups = Tb("30");
    // 출고 계산 : 목표재고 보충 방식 (2026-12-16)
    private readonly AntdUI.Input _raisePct = Tb("10");
    private readonly AntdUI.Input _leftPct = Tb("30");
    private readonly AntdUI.Input _safetyStock = Tb("0");   // 최소 목표재고 (키는 예전 안전재고 그대로)
    private readonly AntdUI.Input _dataRoot = Tb();
    private readonly AntdUI.Input _routeBase = Tb("예: 37.566535, 126.977969");   // 배송 출발·도착(스마일상회) 위도, 경도
    private readonly Dictionary<AntdUI.Input, AntdUI.Button> _browse = new();   // 경로 칸 → [찾아보기]
    // 판매박사 서버 접속 (2026-12-13, 2026-12-15부터 운영은 항상 서버). _useServer는 개발 모드의 시험 서버 접속만
    private readonly AntdUI.Switch _useServer = new() { Size = new Size(52, 28), Margin = new Padding(0, 2, 12, 0) };
    private readonly AntdUI.Switch _slipWrite = new() { Size = new Size(52, 28), Margin = new Padding(0, 2, 12, 0) };
    private readonly AntdUI.Input _svHost = Tb("개발자가 알려 준 주소");
    private readonly AntdUI.Input _svPort = Tb("보통 그대로 두세요");
    private readonly AntdUI.Input _svDb = Tb("개발자가 알려 준 위치");
    private readonly AntdUI.Input _svUser = Tb("보통 그대로 두세요");
    private readonly AntdUI.Input _svPw = Tb("새 비밀번호");
    private readonly AntdUI.Button _svTest = AppStyle.SecondaryButton("연결 시험");
    private readonly Label _svState = new() { AutoSize = true, Font = AppStyle.Font(10f), ForeColor = AppStyle.TextSecondary, Margin = new Padding(12, 12, 0, 0) };
    private readonly AntdUI.Input _portalId = Tb();
    private readonly AntdUI.Input _portalPw = Tb("새 비밀번호");
    private readonly AntdUI.Alert _pwState = new() { Height = 40, Radius = 8, Font = AppStyle.Font(10f) };
    private readonly AntdUI.Button _save = AntdKit.Primary("저장");

    // 바꾼 내용 표시 (UI 점검 2026-12-15 t3) : 화면 맨 위에 붙어 있는 띠 + 같은 [저장]
    private readonly Panel _dirtyBand = new() { Dock = DockStyle.Top, Height = 60, BackColor = AppStyle.AttnBadgeBg, Visible = false, Padding = new Padding(16, 8, 16, 8) };
    private readonly AntdUI.Button _saveTop = AppStyle.PineButton("저장");
    private bool _dirty;
    private bool _loading;
    private bool _loadedOnce;
    private bool _revertingSlip;

    // '관리자용 칸 보기' (t1) : 판매박사 연결·비상용 사본 입력칸을 접고 편다
    private bool _adminOpen = true;
    private readonly List<AntdUI.Button> _adminToggles = new();
    private readonly Label _svSummary = new() { AutoSize = true, Font = AppStyle.Font(10f), Margin = new Padding(14, 11, 0, 0) };

    // '전표 넣기'가 켜져 있으면 보이는 빨간 띠 (t2)
    private readonly NoticeBar _slipNotice = AppStyle.NoticeBand("", "danger");

    // 카드 줄 정보 : 카드 높이를 내용에 맞춰 계산하고, 접힌 줄은 숨긴다 (t4)
    private sealed class Row
    {
        public required Control Main { get; init; }
        public Control? Other { get; init; }
        public int? Fixed { get; init; }          // 입력칸 줄처럼 높이가 정해진 줄
        public Func<bool>? Shown { get; init; }   // null이면 항상 보임
    }
    private readonly Dictionary<TableLayoutPanel, List<Row>> _rows = new();
    private readonly List<AntdUI.Panel> _cards = new();
    private readonly Dictionary<Label, int> _wrapLabels = new();   // 줄바꿈 라벨 → 카드 안쪽 폭에서 뺄 너비

    public SettingsView(AppHost host)
    {
        AntdKit.EnsureTheme();
        _host = host;
        _save.Size = new Size(150, AppStyle.BtnBig);
        BackColor = AppStyle.PageBg;
        _portalPw.UseSystemPasswordChar = true;
        _svPw.UseSystemPasswordChar = true;
        _svTest.Click += async (_, _) => await TestServerAsync();
        _save.Click += OnSave;
        _saveTop.Click += OnSave;
        Build();
        HookDirty();
        Load += (_, _) => LoadValues();
        ParentChanged += OnParentChanged;
    }

    private const int MaxW = 980;

    private void Build()
    {
        var root = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoScroll = true };

        var head = AppStyle.PageHead("설정", "처음 한 번만 맞춰 두면 돼요. 바꾼 뒤에는 [저장]을 눌러 주세요.");
        root.Controls.Add(head);

        // 2026-12-15 : 서버 접속이 기본이라 서버 카드를 맨 위에(사용자 결정), 가져오기(비상용 사본) 카드는 그 아래에 (requirement 5.3)
        var server = Section("판매박사 연결",
            "일정산·발주서 등은 판매박사 자료를 메인 PC에서 바로 읽어요. 연결되지 않으면 그때 어떻게 할지 물어요.",
            admin: true,
            ("서버 주소", _svHost, "개발자가 알려 준 주소"),
            ("포트", _svPort, "보통 그대로 두세요"),
            ("자료 위치 (메인 PC 기준)", _svDb, "개발자가 알려 준 위치"),
            ("접속 이름", _svUser, "보통 그대로 두세요"),
            ("비밀번호", _svPw, "저장돼 있으면 비워 두세요"));
        AddTestRow(server);   // [연결 시험]은 입력칸 바로 아래(접혀 있어도 보임)
        if (_host.IsDevelopment)
            AddSwitch(server, _useServer, "시험 서버 접속 (개발 모드)",
                "끄면 db 폴더 파일을 읽어요. 운영 PC는 이 스위치 없이 항상 위 서버에 접속해요.");
        AddSwitch(server, _slipWrite, "발주서에서 판매박사에 전표 넣기 (시험 중)",
            "켜면 [판매박사 전표 미리 보기]에서 위 판매박사 자료에 전표를 넣을 수 있어요. 시험용 복사본을 가리킬 때만 켜 주세요.");
        AddSlipNotice(server);
        root.Controls.Add(server);
        var db = Section("판매박사 자료 (비상용 사본)",
            "평소에는 쓰지 않아요. 판매박사에 연결하지 못할 때만, 메인 PC의 판매박사 자료를 이 PC로 가져와 읽어요.",
            admin: true,
            ("이 PC 판매박사 자료 파일", _panmaeDb, null),
            ("메인 PC 공유 위치 (자료 파일)", _mainShare, null),
            ("판매박사 실행 파일 이름", _process, ".exe는 빼고 적어요"),
            ("자료 백업 폴더", _backupDir, "비워 두면 기본 폴더를 써요"),
            ("백업 보관 개수", _keepBackups, "1 이상 숫자"));
        root.Controls.Add(db);
        root.Controls.Add(Section("자료 폴더", "일정산 결과 엑셀을 두는 완료 폴더가 만들어지는 위치예요. 바꾸면 다음 실행부터 적용돼요.", admin: false,
            ("자료 폴더", _dataRoot, null)));
        root.Controls.Add(Section("파트너포탈", "세븐일레븐 입고 · 반품 자료를 자동으로 내려받을 때 쓰는 계정이에요.", admin: false,
            ("아이디", _portalId, null),
            ("비밀번호", _portalPw, null)));
        var order = Section("발주서", "[출고 채우기] 계산 : 출고 = 목표재고 − 오늘 재고. 목표재고는 지난주 재고 + 지난주 출고에서 시작해, 다 팔렸으면 올리고 많이 남았으면 내려요.", admin: false,
            ("다 팔렸을 때 목표 올리기 (%)", _raisePct, "0~100 · 적어도 1개는 올려요"),
            ("많이 남았다고 보는 기준 (%)", _leftPct, "0~100 · 지난주 목표보다 이만큼 넘게 남으면 넘은 만큼 줄여요"),
            ("최소 목표재고 (품목마다)", _safetyStock, "0~999 · 목표가 이보다 작아지지 않아요"));
        root.Controls.Add(order);
        root.Controls.Add(Section("배송 출발·도착 위치", "통계 › 기사·코스 지도에서 코스가 스마일상회에서 출발해 스마일상회로 돌아오는 길로 그려지고, 거리도 그렇게 세요. 지도 앱에서 스마일상회 위치를 오른쪽 클릭하면 나오는 '위도, 경도'를 그대로 붙여 넣으세요.", admin: false,
            ("스마일상회 위도, 경도", _routeBase, "비우면 첫 매장 → 마지막 매장만 세요")));

        var buttons = new FlowLayoutPanel { Height = 64, FlowDirection = FlowDirection.RightToLeft, WrapContents = false, Margin = new Padding(0, 4, 0, 0) };
        _save.Margin = new Padding(0, 6, 0, 0);
        buttons.Controls.Add(_save);
        root.Controls.Add(buttons);

        void Fit()
        {
            int w = Math.Min(MaxW, root.ClientSize.Width - (root.VerticalScroll.Visible ? 4 : 0) - 2);
            foreach (Control c in root.Controls) if (c != head) c.Width = w - c.Margin.Horizontal;
            RelayoutAll();
        }
        root.Resize += (_, _) => Fit();
        Controls.Add(root);

        // 맨 위 '바꾼 내용이 있어요' 띠 (스크롤해도 늘 보이게 root 바깥에 둔다)
        var bandText = new Label { Text = "바꾼 내용이 있어요. [저장]을 눌러야 적용돼요.", AutoSize = true, Font = AppStyle.Font(11f, true), ForeColor = AppStyle.Attn, Anchor = AnchorStyles.Left, Margin = new Padding(0) };
        _saveTop.Height = AppStyle.BtnNormal; _saveTop.Width = 120; _saveTop.Anchor = AnchorStyles.Right; _saveTop.Margin = new Padding(0);
        var bandLayout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, Margin = new Padding(0), BackColor = AppStyle.AttnBadgeBg };
        bandLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        bandLayout.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        bandLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        bandLayout.Controls.Add(bandText, 0, 0);
        bandLayout.Controls.Add(_saveTop, 1, 0);
        _dirtyBand.Controls.Add(bandLayout);
        Controls.Add(_dirtyBand);
    }

    private const int RowH = 56;

    private void AddRow(TableLayoutPanel layout, Control main, Control? other = null, int? fix = null, Func<bool>? shown = null, bool span = false)
    {
        int r = layout.RowStyles.Count;
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, fix ?? 30));
        layout.Controls.Add(main, 0, r);
        if (span) layout.SetColumnSpan(main, 2);
        if (other is not null) layout.Controls.Add(other, 1, r);
        if (!_rows.TryGetValue(layout, out var list)) _rows[layout] = list = new List<Row>();
        list.Add(new Row { Main = main, Other = other, Fixed = fix, Shown = shown });
    }

    /// <summary>둥근 카드(AntdUI.Panel) 한 장에 제목·설명과 '이름 | 입력칸' 줄을 넣는다. 높이는 내용에 맞춰 <see cref="Relayout"/>에서 정한다.</summary>
    private AntdUI.Panel Section(string title, string desc, bool admin, params (string label, AntdUI.Input box, string? hint)[] rows)
    {
        var card = AntdKit.Card(200, new Padding(26, 20, 26, 14));
        var layout = AntdKit.CardLayout(2);
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 260));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));

        var t = new Label { Text = title, AutoSize = true, Font = AppStyle.Section(), ForeColor = AppStyle.TextPrimary, Margin = new Padding(0, 0, 0, 4) };
        var d = new Label { Text = desc, AutoSize = true, Font = AppStyle.Font(10f), ForeColor = AppStyle.Faint, Margin = new Padding(0, 0, 0, 10) };
        _wrapLabels[d] = 0;
        AddRow(layout, t, span: true);
        AddRow(layout, d, span: true);

        Func<bool>? shown = admin ? () => _adminOpen : null;
        if (admin) AddAdminToggle(layout, withSummary: rows.Any(r => r.box == _svHost));

        foreach (var (label, box, hint) in rows)
        {
            var names = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false, Anchor = AnchorStyles.Left, Margin = new Padding(0) };
            names.Controls.Add(new Label { Text = label, AutoSize = true, Font = AppStyle.Font(10.5f), ForeColor = AppStyle.TextPrimary, Margin = new Padding(0) });
            if (hint is not null)
                names.Controls.Add(new Label { Text = hint, AutoSize = true, Font = AppStyle.Font(10f), ForeColor = AppStyle.Faint, Margin = new Padding(0, 1, 0, 0) });
            box.Dock = DockStyle.Fill;
            box.Margin = new Padding(0, 4, 0, 4);
            Control input = box;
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
                input = cell;
            }
            AddRow(layout, names, input, fix: RowH, shown: shown);
            if (box == _portalPw)
            {
                _pwState.Dock = DockStyle.Fill;
                _pwState.Margin = new Padding(6, 4, 6, 4); // Alert는 테두리를 바깥쪽으로 조금 넓게 그려서 양옆을 줄여 입력칸과 맞춤
                AddRow(layout, new Panel { Width = 1, Height = 1, Margin = new Padding(0) }, _pwState, fix: 48);
            }
        }
        card.Controls.Add(layout);
        _cards.Add(card);
        return card;
    }

    /// <summary>'관리자용 칸 보기' 줄 (판매박사 연결 카드에는 지금 상태 한 줄도 같이).</summary>
    private void AddAdminToggle(TableLayoutPanel layout, bool withSummary)
    {
        var row = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.LeftToRight, WrapContents = false, Margin = new Padding(0, 0, 0, 8) };
        var toggle = AppStyle.SecondaryButton("관리자용 칸 보기 ▼");
        toggle.Height = AppStyle.BtnNormal; toggle.Margin = new Padding(0);
        AppStyle.FitWidth(toggle, 36, 170);
        toggle.Click += (_, _) => { _adminOpen = !_adminOpen; UpdateAdminState(); };
        _adminToggles.Add(toggle);
        row.Controls.Add(toggle);
        if (withSummary) row.Controls.Add(_svSummary);
        AddRow(layout, row, span: true);
    }

    private void UpdateAdminState()
    {
        foreach (var b in _adminToggles)
        {
            b.Text = _adminOpen ? "관리자용 칸 접기 ▲" : "관리자용 칸 보기 ▼";
            AppStyle.FitWidth(b, 36, 170);
        }
        bool filled = _svHost.Text.Trim().Length > 0 && _svDb.Text.Trim().Length > 0;
        _svSummary.Text = filled ? "✓ 연결 정보가 들어 있어요" : "연결 정보가 비어 있어요 · 개발자에게 채워 달라고 해 주세요";
        _svSummary.ForeColor = filled ? AppStyle.OkGreenText : AppStyle.Attn;
        RelayoutAll();
    }

    /// <summary>카드 안 줄 높이를 내용에 맞춰 다시 정하고, 접힌 줄은 숨기고, 카드 높이를 맞춘다.</summary>
    private void Relayout(AntdUI.Panel card)
    {
        if (card.Controls.Count == 0 || card.Controls[0] is not TableLayoutPanel layout || !_rows.TryGetValue(layout, out var rows)) return;
        int inner = Math.Max(300, card.Width - card.Padding.Horizontal);
        foreach (var (lbl, minus) in _wrapLabels)
            if (lbl.Parent is not null && IsInside(lbl, layout)) lbl.MaximumSize = new Size(Math.Max(200, inner - minus - lbl.Margin.Horizontal), 0);
        _slipNotice.MaximumSize = new Size(inner, 0);

        layout.SuspendLayout();
        int total = 0;
        for (int i = 0; i < rows.Count; i++)
        {
            var row = rows[i];
            bool show = row.Shown?.Invoke() ?? true;
            row.Main.Visible = show;
            if (row.Other is not null) row.Other.Visible = show;
            int h = !show ? 0
                : row.Fixed ?? row.Main.GetPreferredSize(new Size(inner - row.Main.Margin.Horizontal, 0)).Height + row.Main.Margin.Vertical;
            layout.RowStyles[i] = new RowStyle(SizeType.Absolute, h);
            total += h;
        }
        layout.ResumeLayout();
        card.Height = total + card.Padding.Vertical + 4;
    }

    private static bool IsInside(Control c, Control container)
    {
        for (var p = c.Parent; p is not null; p = p.Parent) if (p == container) return true;
        return false;
    }

    private void RelayoutAll()
    {
        foreach (var c in _cards) Relayout(c);
    }

    /// <summary>서버 접속 카드에 [연결 시험] + 결과 한 줄을 붙인다.</summary>
    private void AddTestRow(AntdUI.Panel card)
    {
        var layout = (TableLayoutPanel)card.Controls[0];
        var row = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0, 6, 0, 6) };
        _svTest.Height = AppStyle.BtnNormal; AppStyle.FitWidth(_svTest, 40); _svTest.Margin = new Padding(0);
        row.Controls.Add(_svTest);
        row.Controls.Add(_svState);
        AddRow(layout, row, span: true);
    }

    /// <summary>
    /// 지금 화면에 적힌 서버 정보로 접속해 본다(저장 전에도 가능, 읽기만). 비밀번호 칸이 비어 있으면 저장된 비밀번호를 쓴다.
    /// </summary>
    private async Task TestServerAsync()
    {
        var sv = ServerFromInputs();
        if (sv.Host.Length == 0 || sv.Database.Length == 0)
        {
            Ui.Warn(this, "연결 정보(서버 주소·자료 위치)가 비어 있어요.\n[관리자용 칸 보기]를 눌러 채우거나, 개발자에게 알려 주세요.");
            return;
        }
        _svTest.Enabled = false;
        _svState.ForeColor = AppStyle.TextSecondary;
        _svState.Text = "연결하는 중...";
        const string failMsg = "판매박사 서버에 연결하지 못했어요.\n메인 PC가 켜져 있는지 확인하고, 계속 안 되면 개발자에게 알려 주세요.";
        try
        {
            var opt = AppHost.ServerOptions(sv);
            var (last, n) = await Task.Run(() => PanmaeDbTester.Test(opt));
            _svState.ForeColor = AppStyle.OkGreenText;
            _svState.Text = $"✓ 연결됨 · 전표 {n:N0}장 · 마지막 전표 {(last is { } d ? d.ToString("yyyy-MM-dd") : "없음")}";
            _host.Log.Info($"판매박사 서버 접속 시험 성공: {sv} (사용자 {sv.User}), 전표 {n}장, 마지막 {last:yyyy-MM-dd}");
        }
        catch (PanmaeReadException ex)
        {
            _svState.ForeColor = AppStyle.CheckRedText;
            _svState.Text = "✗ 연결하지 못했어요";
            _host.Log.Warn($"판매박사 서버 접속 시험 실패: {sv} (사용자 {sv.User}) - {ex.Message.Replace('\n', ' ')} / {ex.InnerException?.Message}");
            Ui.Warn(this, failMsg);
        }
        catch (Exception ex)
        {
            _svState.ForeColor = AppStyle.CheckRedText;
            _svState.Text = "✗ 연결하지 못했어요";
            _host.Log.Error($"판매박사 서버 접속 시험: {sv}", ex);
            Ui.Warn(this, failMsg);
        }
        finally { _svTest.Enabled = true; }
    }

    private PanmaeServer ServerFromInputs() => new(
        _svHost.Text.Trim(),
        int.TryParse(_svPort.Text.Trim(), out var p) && p is > 0 and < 65536 ? p : 3050,
        _svDb.Text.Trim(),
        _svUser.Text.Trim().Length == 0 ? "SYSDBA" : _svUser.Text.Trim(),
        _svPw.Text.Length > 0 ? _svPw.Text : _host.Settings.GetPanmaeServerPassword() ?? "");

    /// <summary>카드에 '스위치 + 설명' 한 줄을 붙인다(관리자용 칸 : 접으면 숨김).</summary>
    private void AddSwitch(AntdUI.Panel card, AntdUI.Switch sw, string text, string hint)
    {
        var layout = (TableLayoutPanel)card.Controls[0];
        var row = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.LeftToRight, WrapContents = false, Margin = new Padding(0, 10, 0, 6) };
        var texts = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false, Margin = new Padding(0) };
        var title = new Label { Text = text, AutoSize = true, Font = AppStyle.Font(10.5f), ForeColor = AppStyle.TextPrimary, Margin = new Padding(0, 3, 0, 0), Cursor = Cursors.Hand };
        title.Click += (_, _) => { if (sw.Enabled) sw.Checked = !sw.Checked; };
        texts.Controls.Add(title);
        var hintLabel = new Label { Text = hint, AutoSize = true, Font = AppStyle.Font(10f), ForeColor = AppStyle.Faint, Margin = new Padding(0, 2, 0, 0) };
        _wrapLabels[hintLabel] = sw.Width + sw.Margin.Horizontal + 8;
        texts.Controls.Add(hintLabel);
        row.Controls.Add(sw);
        row.Controls.Add(texts);
        AddRow(layout, row, span: true, shown: () => _adminOpen);
    }

    /// <summary>'전표 넣기'가 켜져 있을 때만 보이는 빨간 띠 (접혀 있어도 보임).</summary>
    private void AddSlipNotice(AntdUI.Panel card)
    {
        var layout = (TableLayoutPanel)card.Controls[0];
        _slipNotice.Margin = new Padding(0, 4, 0, 8);
        AddRow(layout, _slipNotice, span: true, shown: () => _slipWrite.Checked);
    }

    private string SlipTargetText()
    {
        var host = _svHost.Text.Trim();
        var path = _svDb.Text.Trim();
        return $"{(host.Length == 0 ? "(서버 주소 비어 있음)" : host)} / {(path.Length == 0 ? "(자료 위치 비어 있음)" : path)}";
    }

    private void UpdateSlipNotice()
    {
        _slipNotice.Text = $"켜져 있어요 — 판매박사에 전표를 넣을 수 있어요 (넣을 곳 : {SlipTargetText()})";
        foreach (var c in _cards) if (IsInside(_slipNotice, c)) Relayout(c);
    }

    /// <summary>'전표 넣기'를 켤 때 넣을 곳을 보여 주고 한 번 더 묻는다. 아니면 도로 끈다 (t2).</summary>
    private void OnSlipWriteChanged()
    {
        if (_loading || _revertingSlip) return;
        MarkDirty();
        UpdateSlipNotice();
        if (!_slipWrite.Checked) return;
        // 스위치 그리기·이벤트가 끝난 뒤 묻는다
        BeginInvoke(() =>
        {
            if (!_slipWrite.Checked || IsDisposed) return;
            bool ok = Ui.ConfirmDanger(this, "판매박사에 전표 넣기 켜기",
                $"켜면 발주서에서 판매박사 DB에 전표를 넣을 수 있어요.\n지금 넣을 곳 : {SlipTargetText()}\n시험용 복사본을 가리킬 때만 켜 주세요.", "켜기");
            if (!ok)
            {
                _revertingSlip = true;
                try { _slipWrite.Checked = false; }
                finally { _revertingSlip = false; }
            }
            _host.Log.Info(ok ? $"설정: '판매박사에 전표 넣기' 켬(저장 전) - 넣을 곳 {SlipTargetText()}" : "설정: '판매박사에 전표 넣기' 켜기 취소");
            UpdateSlipNotice();
        });
    }

    // ---- 바꾼 내용 표시 (t3) ----

    private void HookDirty()
    {
        foreach (var box in new[] { _panmaeDb, _mainShare, _process, _backupDir, _keepBackups, _safetyStock, _raisePct, _leftPct, _dataRoot,
                     _svHost, _svPort, _svDb, _svUser, _svPw, _portalId, _portalPw, _routeBase })
            box.TextChanged += (_, _) => MarkDirty();
        _svHost.TextChanged += (_, _) => { if (!_loading) { UpdateSlipNotice(); UpdateAdminState(); } };
        _svDb.TextChanged += (_, _) => { if (!_loading) { UpdateSlipNotice(); UpdateAdminState(); } };
        _useServer.CheckedChanged += (_, _) => MarkDirty();
        _slipWrite.CheckedChanged += (_, _) => OnSlipWriteChanged();
    }

    private void MarkDirty()
    {
        if (_loading || _dirty) return;
        _dirty = true;
        _dirtyBand.Visible = true;
    }

    private void ClearDirty()
    {
        _dirty = false;
        _dirtyBand.Visible = false;
    }

    /// <summary>화면을 떠날 때(셸이 다른 화면으로 바꾸면 부모가 없어짐) 바꾼 내용이 있으면 저장할지 묻는다.</summary>
    private void OnParentChanged(object? sender, EventArgs e)
    {
        if (Parent is not null || !_dirty || Disposing || IsDisposed) return;
        var form = Form.ActiveForm;
        if (form is null || form.IsDisposed || form.Disposing || !form.IsHandleCreated) return;
        try
        {
            // 다른 화면이 다 바뀐 뒤 묻는다
            form.BeginInvoke(() =>
            {
                if (!_dirty || IsDisposed || Parent is not null) return;   // 그새 설정 화면으로 다시 왔으면 묻지 않음
                if (Ui.Confirm(form, "바꾼 설정을 저장할까요?\n[아니요]를 누르면 바꾼 내용은 버려요."))
                    SaveValues(form);
                else
                {
                    _host.Log.Info("설정: 바꾼 내용을 저장하지 않고 떠남(버림)");
                    LoadValues();
                }
            });
        }
        catch (InvalidOperationException) { /* 창이 닫히는 중 */ }
    }

    private void LoadValues()
    {
        _loading = true;
        try
        {
            var s = _host.Settings;
            _panmaeDb.Text = s.Get(SettingsRepository.KeyPanmaeDbPath) ?? "";
            _mainShare.Text = s.Get(SettingsRepository.KeyMainPcSharePath) ?? "";
            _process.Text = s.Get(SettingsRepository.KeyPanmaeProcess) ?? "";
            _backupDir.Text = s.Get(SettingsRepository.KeyBackupDir) ?? "";
            _keepBackups.Text = s.Get(SettingsRepository.KeyKeepBackups) ?? "30";
            _safetyStock.Text = s.GetInt(SettingsRepository.KeyOrderSafetyStock, 0).ToString();
            var rule = OrderFill.ReadTargetRule(s);
            _raisePct.Text = rule.RaisePercent.ToString();
            _leftPct.Text = rule.LeftPercent.ToString();
            _dataRoot.Text = s.Get(SettingsRepository.KeyDataRootDir) ?? _host.DataRootDir;
            _routeBase.Text = s.Get(SettingsRepository.KeyRouteBase) ?? "";
            _useServer.Checked = s.Get(SettingsRepository.KeyPanmaeDevServer) == "server";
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
                _pwState.Text = "비밀번호가 저장되어 있지 않아요.";
            }

            if (_host.IsDevelopment)
            {
                _panmaeDb.Text = _host.ResolvePanmaeDbPath() ?? _panmaeDb.Text;
                _panmaeDb.ReadOnly = true;
                if (_browse.TryGetValue(_panmaeDb, out var b)) { b.Enabled = false; _panmaeDb.Cursor = Cursors.Default; }   // 개발 모드는 db 폴더 고정
                _mainShare.Enabled = false;
                _process.Enabled = false;
            }

            // 처음 열 때 : 연결 정보가 다 차 있으면 관리자용 칸을 접고, 비어 있으면 펴 둔다
            if (!_loadedOnce)
            {
                _loadedOnce = true;
                _adminOpen = _svHost.Text.Trim().Length == 0 || _svDb.Text.Trim().Length == 0;
            }
        }
        finally
        {
            _loading = false;
        }
        ClearDirty();
        UpdateSlipNotice();
        UpdateAdminState();
    }

    private void OnSave(object? sender, EventArgs e) => SaveValues(FindForm());

    /// <summary>숫자 칸 읽기 : 비어 있으면 기본값, 잘못 적었으면 null.</summary>
    private static string? ReadNumber(AntdUI.Input box, int min, int max, int empty)
    {
        var t = box.Text.Trim();
        if (t.Length == 0) return empty.ToString();
        return int.TryParse(t, out var n) && n >= min && n <= max ? n.ToString() : null;
    }

    /// <summary>설정을 저장한다. 숫자 칸이 잘못되면 어느 칸인지 알려 주고 저장하지 않는다(t5). 저장했으면 true.</summary>
    private bool SaveValues(IWin32Window? owner)
    {
        var keep = ReadNumber(_keepBackups, 1, 9999, 30);
        var safety = ReadNumber(_safetyStock, 0, 999, 0);
        var raisePct = ReadNumber(_raisePct, 0, 100, 10);
        var leftPct = ReadNumber(_leftPct, 0, 100, 30);
        var port = ReadNumber(_svPort, 1, 65535, 3050);
        var wrong = new List<string>();
        if (port is null) wrong.Add("· 판매박사 연결 › 포트 (1~65535 숫자, 보통 3050)");
        if (keep is null) wrong.Add("· 비상용 사본 › 백업 보관 개수 (1 이상 숫자)");
        if (raisePct is null) wrong.Add("· 발주서 › 다 팔렸을 때 목표 올리기 (0~100 숫자)");
        if (leftPct is null) wrong.Add("· 발주서 › 많이 남았다고 보는 기준 (0~100 숫자)");
        if (safety is null) wrong.Add("· 발주서 › 최소 목표재고 (0~999 숫자)");
        string routeBase = "";
        if (_routeBase.Text.Trim().Length > 0)
        {
            if (DriverCoursePayload.TryParseLatLng(_routeBase.Text, out var bLat, out var bLng))
                routeBase = string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{bLat},{bLng}");
            else
                wrong.Add("· 배송 출발·도착 위치 (위도, 경도 숫자 두 개, 예: 37.566535, 126.977969)");
        }
        if (wrong.Count > 0)
        {
            if (port is null && !_adminOpen) { _adminOpen = true; UpdateAdminState(); }
            Ui.Warn(owner, "숫자를 잘못 적은 칸이 있어 저장하지 않았어요.\n\n" + string.Join("\n", wrong) + "\n\n고친 뒤 다시 [저장]을 눌러 주세요.");
            return false;
        }

        bool saved = false;
        Ui.RunSafe(owner, _host.Log, "설정 저장", () =>
        {
            var s = _host.Settings;
            var oldDataRoot = (s.Get(SettingsRepository.KeyDataRootDir) ?? _host.DataRootDir).Trim();
            var values = new List<KeyValuePair<string, string?>>
            {
                new(SettingsRepository.KeyMainPcSharePath, _mainShare.Text.Trim()),
                new(SettingsRepository.KeyPanmaeProcess, _process.Text.Trim()),
                new(SettingsRepository.KeyBackupDir, _backupDir.Text.Trim()),
                new(SettingsRepository.KeyKeepBackups, keep),
                new(SettingsRepository.KeyOrderSafetyStock, safety),
                new(SettingsRepository.KeyOrderRaisePct, raisePct),
                new(SettingsRepository.KeyOrderLeftPct, leftPct),
                new(SettingsRepository.KeyDataRootDir, _dataRoot.Text.Trim()),
                new(SettingsRepository.KeyRouteBase, routeBase),
                new(SettingsRepository.KeyPortalId, _portalId.Text.Trim()),
                new(SettingsRepository.KeyPanmaeSlipWrite, _slipWrite.Checked ? "1" : "0"),
                new(SettingsRepository.KeyPanmaeServerHost, _svHost.Text.Trim()),
                new(SettingsRepository.KeyPanmaeServerPort, port),
                new(SettingsRepository.KeyPanmaeServerDb, _svDb.Text.Trim()),
                new(SettingsRepository.KeyPanmaeServerUser, _svUser.Text.Trim().Length == 0 ? "SYSDBA" : _svUser.Text.Trim()),
            };
            if (!_host.IsDevelopment)
                values.Add(new(SettingsRepository.KeyPanmaeDbPath, _panmaeDb.Text.Trim()));
            else
                values.Add(new(SettingsRepository.KeyPanmaeDevServer, _useServer.Checked ? "server" : "file"));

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
            bool serverUsed = !_host.IsDevelopment || _useServer.Checked;
            if (serverUsed && (_svHost.Text.Trim().Length == 0 || _svDb.Text.Trim().Length == 0))
                Ui.Warn(owner, "판매박사 연결 정보(서버 주소나 자료 위치)가 비어 있어요.\n비어 있으면 판매박사 자료를 읽을 때마다 비상 방법을 물어요. 개발자에게 채워 달라고 해 주세요.");
            else if (_slipWrite.Checked && !serverUsed)
                Ui.Warn(owner, "'판매박사에 전표 넣기'는 판매박사 서버에 접속할 때만 쓸 수 있어요.\n(개발 모드는 시험 서버 접속을 켜 주세요)");
            if (!string.IsNullOrEmpty(_portalPw.Text))
            {
                s.SetPortalPassword(_portalPw.Text);
                changes.Add("파트너포탈 비밀번호: 새로 저장(값은 기록하지 않음)");
            }
            _host.Log.Info(changes.Count == 0
                ? "설정 저장: 바뀐 항목 없음"
                : $"설정 저장: {string.Join(" / ", changes)}");

            bool dataRootChanged = !string.Equals(oldDataRoot, _dataRoot.Text.Trim(), StringComparison.OrdinalIgnoreCase);
            LoadValues();
            saved = true;
            // 창 위쪽에 잠깐 떴다 사라지는 알림
            var form = owner as Form ?? FindForm() ?? Form.ActiveForm;
            if (form is not null)
                AntdUI.Message.success(form,
                    dataRootChanged ? "설정을 저장했어요. 자료 폴더는 다음 실행부터 바뀌어요." : "설정을 저장했어요.",
                    AppStyle.Font(10.5f), dataRootChanged ? 5 : 3);
        });
        return saved;
    }

    /// <summary>경로 칸이면 선택 창을 여는 동작, 아니면 null.</summary>
    private Action? BrowseFor(AntdUI.Input box)
    {
        if (box == _panmaeDb) return () => PickFile(_panmaeDb);
        if (box == _dataRoot) return () => PickFolder(_dataRoot, "일정산 자료를 둘 폴더를 고르세요");
        return null;
    }

    /// <summary>판매박사 자료 파일(.FDB) 고르기. 지금 경로의 폴더에서 시작.</summary>
    private void PickFile(AntdUI.Input box)
    {
        using var dlg = new OpenFileDialog
        {
            Title = "이 PC의 판매박사 자료 파일을 고르세요",
            Filter = "판매박사 자료 (*.fdb)|*.fdb|모든 파일 (*.*)|*.*",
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
