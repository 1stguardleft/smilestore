using SmileStore.App.Controls;
using SmileStore.App.Forms;
using SmileStore.App.Portal;
using SmileStore.Core.DailyClose;
using SmileStore.Core.DbPull;
using SmileStore.Core.Excel;
using SmileStore.Core.Firebird;
using SmileStore.Core.IO;
using SmileStore.Core.Portal;
using SmileStore.Core.Reconcile;
using SmileStore.Core.Storage;

namespace SmileStore.App.Views;

/// <summary>
/// 일정산 준비·실행 화면(사용자 제공 아티팩트 디자인 기준).
/// 모드바 → 큰 날짜 + 이동 → 전표 확인 안내 → 두 자료 준비 카드 → 실행 버튼.
/// 판매박사 전표는 DB, 세븐 입고/반품은 파트너포탈 자동. (엑셀 직접 넣기 링크는 2026-12-06 사용자 요청으로 화면에서 없앰. 읽기 코드는 남겨 둠)
/// 레이아웃은 FlowLayoutPanel/Dock Top + 카드별 2x2 TableLayoutPanel(Anchor=Right) 등 검증된 패턴만 사용.
/// </summary>
public sealed class DailyCloseView : UserControl
{
    private const int MaxW = 1200;   // 큰 화면에서도 너무 퍼지지 않게 최대 폭

    private readonly AppHost _host;
    private readonly MainForm _shell;

    private readonly DateTimePicker _date = new() { Format = DateTimePickerFormat.Custom, CustomFormat = "yyyy-MM-dd", Width = 132, Font = AppStyle.Font(11f) };
    private readonly Label _dateBig = new() { AutoSize = true, Font = AppStyle.Font(26f, true), ForeColor = AppStyle.TextPrimary, Margin = new Padding(0) };
    // 정산 기간 칩 : 기준 출고일 · 판매박사 출고일 · 세븐 입고일
    private readonly InfoChip _chipBase = new(Color.FromArgb(0x1C, 0x6B, 0x4A));   // 초록(프로그램 기본색)
    private readonly InfoChip _chipPan = new(Color.FromArgb(0x2B, 0x6C, 0xB0));    // 파랑
    private readonly InfoChip _chipSev = new(Color.FromArgb(0xE0, 0x7A, 0x1F));    // 주황

    private readonly StatusDot _panCheck = new();
    private readonly StatusDot _sevCheck = new();
    private readonly Pill _panState = new();
    private readonly Pill _sevState = new();
    private readonly Label _panMeta = new() { AutoSize = true, Font = AppStyle.Font(9.5f), ForeColor = AppStyle.Faint, Margin = new Padding(0) };
    private readonly Label _sevMeta = new() { AutoSize = true, Font = AppStyle.Font(9.5f), ForeColor = AppStyle.Faint, Margin = new Padding(0) };
    private readonly Button _connTest = AppStyle.SecondaryButton("연결 테스트");

    private readonly Label _bottomHint = new() { AutoSize = true, Font = AppStyle.Font(10f), ForeColor = AppStyle.TextSecondary };
    private readonly Button _run = AppStyle.PineButton("▶   일정산 실행");

    private bool _useExcel;

    // 진행 상태 카드의 단계 번호
    private const int StepPull = 0, StepPan = 1, StepSev = 2, StepClose = 3;
    private readonly RunProgress _progress = new(
        ["메인 PC DB 가져오기", "판매박사 전표 읽기", "세븐일레븐 자료 내려받기", "대사 · 결과 저장"]) { Margin = new Padding(0, 0, 0, 14) };

    public DailyCloseView(AppHost host, MainForm shell)
    {
        _host = host;
        _shell = shell;
        BackColor = AppStyle.PageBg;
        // 정산 대상일 = 기준 출고일(사용자가 고름). 오늘 전표는 아직 다 안 들어왔으므로 어제까지만 고를 수 있다
        _date.MaxDate = DateTime.Today.AddDays(-1);
        _date.Value = DailyCloseService.DefaultTargetDate().ToDateTime(TimeOnly.MinValue);
        _useExcel = false; // 기본은 자동(DB·포탈). 자동이 안 되면 링크로 엑셀 전환.

        Build();

        _date.ValueChanged += (_, _) => { UpdateHero(); RefreshState(); };
        _connTest.Click += OnConnTest;
        _run.Click += OnRun;

        Load += (_, _) => { UpdateHero(); RefreshState(); };
    }

    private void Build()
    {
        var root = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoScroll = true, Padding = new Padding(0) };

        root.Controls.Add(BuildHero());
        root.Controls.Add(BuildReminder());
        root.Controls.Add(BuildPrepHeader());
        root.Controls.Add(BuildSourceCard(_panCheck, "판매박사 전표",
            "판매박사 DB에서 그달 1일부터 정산 대상일까지 세븐일레븐 판매 전표를 가져옵니다. 실행할 때마다 메인 PC DB를 먼저 가져와요.", _panMeta, _panState, null));
        root.Controls.Add(BuildSourceCard(_sevCheck, "세븐일레븐 입고 · 반품",
            "파트너포탈 [직납 입고 내역 조정]에서 그달 1일부터 오늘까지(그달 말일까지) 입고 · 반품을 자동으로 내려받습니다.", _sevMeta, _sevState, _connTest));
        root.Controls.Add(_progress);   // 실행 중에만 보임(끝난 뒤에는 마지막 상태 유지)
        root.Controls.Add(BuildBottomBar());

        // 화면 폭에 맞춰 늘어나되 MaxW를 넘지 않게
        void Fit()
        {
            int w = Math.Min(MaxW, root.ClientSize.Width - (root.VerticalScroll.Visible ? 4 : 0) - 2);
            foreach (Control c in root.Controls) c.Width = w - c.Margin.Horizontal;
        }
        root.Resize += (_, _) => Fit();
        root.ControlAdded += (_, _) => Fit();
        _progress.VisibleChanged += (_, _) => Fit();

        Controls.Add(root);
    }

    private Control BuildHero()
    {
        var hero = new TableLayoutPanel { Height = 124, ColumnCount = 2, RowCount = 1, Margin = new Padding(0, 0, 0, 10) };
        hero.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        hero.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

        var left = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false, Anchor = AnchorStyles.Left | AnchorStyles.Bottom, Margin = new Padding(0) };
        left.Controls.Add(new Label { Text = "정산 대상일 (기본은 어제)", AutoSize = true, Font = AppStyle.Font(10f), ForeColor = AppStyle.TextSecondary, Margin = new Padding(2, 0, 0, 0) });
        left.Controls.Add(_dateBig);
        var chips = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.LeftToRight, WrapContents = false, Margin = new Padding(0, 8, 0, 0) };
        _chipBase.Margin = new Padding(0, 0, 8, 0);
        _chipPan.Margin = new Padding(0, 0, 8, 0);
        _chipSev.Margin = new Padding(0);
        chips.Controls.Add(_chipBase);
        chips.Controls.Add(_chipPan);
        chips.Controls.Add(_chipSev);
        left.Controls.Add(chips);
        hero.Controls.Add(left, 0, 0);

        var nav = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.LeftToRight, WrapContents = false, Anchor = AnchorStyles.Right | AnchorStyles.Bottom, Margin = new Padding(0, 0, 0, 10) };
        var prev = AppStyle.SecondaryButton(((char)0xE76B).ToString()); prev.Width = 38; prev.Height = 34; prev.Font = AppStyle.IconFont(10f); prev.Margin = new Padding(0, 0, 8, 0);
        var next = AppStyle.SecondaryButton(((char)0xE76C).ToString()); next.Width = 38; next.Height = 34; next.Font = AppStyle.IconFont(10f); next.Margin = new Padding(8, 0, 0, 0);
        prev.Click += (_, _) => _date.Value = _date.Value.AddDays(-1);
        next.Click += (_, _) => { if (_date.Value.Date < _date.MaxDate.Date) _date.Value = _date.Value.AddDays(1); };
        _date.Margin = new Padding(0, 4, 0, 0);
        nav.Controls.Add(prev);
        nav.Controls.Add(_date);
        nav.Controls.Add(next);
        hero.Controls.Add(nav, 1, 0);
        return hero;
    }

    private Control BuildReminder()
    {
        var card = new Card { Height = 70, Margin = new Padding(0, 0, 0, 22), Padding = new Padding(18, 12, 18, 12), Radius = 10 };
        card.FillColor = AppStyle.AttnBg;
        card.EdgeColor = AppStyle.AttnBorder;
        var grid = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 2, Margin = new Padding(0) };
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 30));
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        grid.RowStyles.Add(new RowStyle(SizeType.Percent, 50));
        grid.RowStyles.Add(new RowStyle(SizeType.Percent, 50));
        var icon = new Label { Text = ((char)0xE7BA).ToString(), Font = AppStyle.IconFont(13f), ForeColor = AppStyle.Attn, Dock = DockStyle.Fill, TextAlign = ContentAlignment.TopLeft, Margin = new Padding(0, 2, 0, 0) };
        grid.Controls.Add(icon, 0, 0);
        grid.SetRowSpan(icon, 2);
        grid.Controls.Add(new Label { Text = "시작 전에 확인하세요", Dock = DockStyle.Fill, TextAlign = ContentAlignment.BottomLeft, Font = AppStyle.Font(10.5f, true), ForeColor = AppStyle.Attn, Margin = new Padding(0) }, 1, 0);
        grid.Controls.Add(new Label { Text = "수정된 거래명세서대로 메인 PC 판매박사 전표를 먼저 고쳐 두셨나요? 고친 다음에 정산해야 결과가 맞습니다.", Dock = DockStyle.Fill, TextAlign = ContentAlignment.TopLeft, AutoEllipsis = true, Font = AppStyle.Font(10f), ForeColor = AppStyle.TextSecondary, Margin = new Padding(0, 2, 0, 0) }, 1, 1);
        card.Controls.Add(grid);
        return card;
    }

    private Control BuildPrepHeader() =>
        new Label { Text = "자료 준비", AutoSize = true, Font = AppStyle.Section(), ForeColor = AppStyle.TextPrimary, Margin = new Padding(2, 0, 0, 10) };

    private Control BuildSourceCard(StatusDot check, string title, string desc, Label meta, Pill state, Button? action)
    {
        var card = new Card { Height = 104, Margin = new Padding(0, 0, 0, 12), Padding = new Padding(18, 14, 18, 14) };

        var grid = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 3, RowCount = 3, Margin = new Padding(0) };
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 52));   // 상태 아이콘
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));   // 본문
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));       // 상태/버튼
        grid.RowStyles.Add(new RowStyle(SizeType.Absolute, 28));
        grid.RowStyles.Add(new RowStyle(SizeType.Absolute, 24));
        grid.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        check.Anchor = AnchorStyles.Left;
        check.Margin = new Padding(0);
        grid.Controls.Add(check, 0, 0);
        grid.SetRowSpan(check, 3);

        grid.Controls.Add(new Label { Text = title, AutoSize = true, Font = AppStyle.Font(12f, true), ForeColor = AppStyle.TextPrimary, Anchor = AnchorStyles.Left, Margin = new Padding(0) }, 1, 0);
        grid.Controls.Add(new Label { Text = desc, Dock = DockStyle.Fill, AutoEllipsis = true, TextAlign = ContentAlignment.MiddleLeft, Font = AppStyle.Font(10f), ForeColor = AppStyle.TextSecondary, Margin = new Padding(0) }, 1, 1);
        meta.Anchor = AnchorStyles.Left | AnchorStyles.Top;
        meta.Margin = new Padding(0, 2, 0, 0);
        grid.Controls.Add(meta, 1, 2);

        state.Anchor = AnchorStyles.Right;
        state.Margin = new Padding(12, 0, 0, 0);
        grid.Controls.Add(state, 2, 0);
        if (action is not null)
        {
            action.AutoSize = false; action.Width = 120; action.Height = 34; action.Anchor = AnchorStyles.Right; action.Margin = new Padding(12, 4, 0, 0);
            grid.Controls.Add(action, 2, 1);
            grid.SetRowSpan(action, 2);
        }

        card.Controls.Add(grid);
        return card;
    }

    private Control BuildBottomBar()
    {
        var grid = new TableLayoutPanel { Height = 76, ColumnCount = 2, RowCount = 1, Margin = new Padding(0, 6, 0, 0) };
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        grid.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        var left = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false, Anchor = AnchorStyles.Left, Margin = new Padding(2, 0, 0, 0) };
        _bottomHint.Text = ""; // 처음에는 비워 두고, 실행 중 진행 상황·결과만 보여 준다
        _bottomHint.Margin = new Padding(0, 0, 0, 6);
        left.Controls.Add(_bottomHint);
        grid.Controls.Add(left, 0, 0);

        _run.AutoSize = false; _run.Width = 220; _run.Height = 52; _run.Font = AppStyle.Font(12f, true); _run.Anchor = AnchorStyles.Right; _run.Margin = new Padding(0);
        grid.Controls.Add(_run, 1, 0);
        return grid;
    }

    private void UpdateHero()
    {
        var d = DateOnly.FromDateTime(_date.Value.Date);
        var dow = d.DayOfWeek switch
        {
            DayOfWeek.Monday => "월", DayOfWeek.Tuesday => "화", DayOfWeek.Wednesday => "수",
            DayOfWeek.Thursday => "목", DayOfWeek.Friday => "금", DayOfWeek.Saturday => "토", _ => "일",
        };
        _dateBig.Text = $"{d.Month}월 {d.Day}일 ({dow})";

        // 고른 날짜가 곧 기준 출고일. 그 날 전표가 없으면 실행할 때 마지막 전표 날로 바꿀지 묻는다
        var p = ExpectedPeriod(d);
        var today = DateOnly.FromDateTime(DateTime.Today);
        _chipBase.Set("정산하는 날", $"{today:M/d} ({DowText(today)}) 오늘");
        _chipPan.Set("판매박사 출고일", $"{p.PanFrom:M/d} ~ {p.PanTo:M/d}");
        _chipSev.Set("세븐 입고일", $"{p.SevFrom:M/d} ~ {p.SevTo:M/d}");
    }

    /// <summary>실행 뒤 실제 정산 기간으로 칩을 채운다.</summary>
    private void ShowPeriod(ClosePeriod p)
    {
        _chipBase.Set("정산 대상일", $"{p.BaseShipDate:M/d} ({DowText(p.BaseShipDate)})");
        _chipPan.Set("판매박사 출고일", $"{p.PanFrom:M/d} ~ {p.PanTo:M/d}");
        _chipSev.Set("세븐 입고일", $"{p.SevFrom:M/d} ~ {p.SevTo:M/d}");
    }

    private static string DowText(DateOnly d) => d.DayOfWeek switch
    {
        DayOfWeek.Monday => "월", DayOfWeek.Tuesday => "화", DayOfWeek.Wednesday => "수",
        DayOfWeek.Thursday => "목", DayOfWeek.Friday => "금", DayOfWeek.Saturday => "토", _ => "일",
    };

    /// <summary>
    /// 정산 기간 칩 : 둥근 테두리 상자 안에 색 점 + 항목 이름(회색) + 값(굵게).
    /// pending이면 값을 흐리게 보여 준다(실행 전이라 아직 모르는 값).
    /// </summary>
    private sealed class InfoChip : Control
    {
        private readonly Color _accent;
        private string _caption = "", _value = "";
        private bool _pending;
        private static readonly Font CaptionFont = AppStyle.Font(9.5f);
        private static readonly Font ValueFont = AppStyle.Font(10.5f, true);

        public InfoChip(Color accent)
        {
            _accent = accent;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint
                | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            Height = 32;
        }

        public void Set(string caption, string value, bool pending = false)
        {
            _caption = caption; _value = value; _pending = pending;
            var cw = TextRenderer.MeasureText(caption, CaptionFont).Width;
            var vw = TextRenderer.MeasureText(value, pending ? CaptionFont : ValueFont).Width;
            Width = 14 + 8 + 6 + cw + 4 + vw + 12;
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            g.Clear(AppStyle.BackOf(Parent));
            var box = new Rectangle(0, 0, Width - 1, Height - 1);
            using (var path = AppStyle.RoundedPath(box, Height / 2))
            {
                using (var b = new SolidBrush(AppStyle.CardBg)) g.FillPath(b, path);
                using (var p = new Pen(AppStyle.CardBorder)) g.DrawPath(p, path);
            }
            using (var dot = new SolidBrush(_accent)) g.FillEllipse(dot, 14, Height / 2 - 4, 8, 8);
            int x = 14 + 8 + 6;
            var cw = TextRenderer.MeasureText(g, _caption, CaptionFont).Width;
            TextRenderer.DrawText(g, _caption, CaptionFont, new Rectangle(x, 0, cw + 2, Height), AppStyle.TextSecondary,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine);
            x += cw + 4;
            TextRenderer.DrawText(g, _value, _pending ? CaptionFont : ValueFont, new Rectangle(x, 0, Width - x - 8, Height),
                _pending ? AppStyle.Faint : AppStyle.TextPrimary,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine);
        }
    }

    /// <summary>오늘 고른 대상일을 정산할 때의 기간(연결 테스트·화면 안내용). 대상일이 오늘 이후면 어제로 본다.</summary>
    private static ClosePeriod ExpectedPeriod(DateOnly target)
    {
        var today = DateOnly.FromDateTime(DateTime.Today);
        return new ClosePeriod(today, target < today ? target : today.AddDays(-1));
    }

    private void RefreshState()
    {
        if (_useExcel)
        {
            SetState(_panCheck, _panState, SourceState.Excel, "엑셀 사용");
            _panMeta.Text = "넣는곳 폴더의 판매박사 엑셀을 사용합니다.";
            SetState(_sevCheck, _sevState, SourceState.Excel, "엑셀 사용");
            _sevMeta.Text = "넣는곳 폴더의 세븐일레븐 엑셀을 사용합니다.";
        }
        else
        {
            var dbPath = _host.ResolvePanmaeDbPath();
            bool dbOk = !string.IsNullOrWhiteSpace(dbPath) && File.Exists(dbPath);
            SetState(_panCheck, _panState, dbOk ? SourceState.Ready : SourceState.Problem, dbOk ? "준비됨" : "설정 필요");
            _panMeta.Text = dbOk
                ? $"DB 수정 {File.GetLastWriteTime(dbPath!):M월 d일 HH:mm} · {Path.GetFileName(dbPath)}"
                : "판매박사 DB 경로가 없습니다. 설정에서 확인하세요.";

            var id = _host.Settings.Get(SettingsRepository.KeyPortalId);
            bool sevOk = !string.IsNullOrWhiteSpace(id) && _host.Settings.HasPortalPassword();
            SetState(_sevCheck, _sevState, sevOk ? SourceState.Ready : SourceState.Problem, sevOk ? "준비됨" : "설정 필요");
            _sevMeta.Text = sevOk ? $"저장된 계정으로 자동 로그인 · 아이디 {id}" : "포탈 아이디/비밀번호가 없습니다. 설정에서 입력하세요.";
        }
    }

    private enum SourceState { Ready, Problem, Excel }

    private static void SetState(StatusDot check, Pill state, SourceState s, string text)
    {
        switch (s)
        {
            case SourceState.Ready:
                check.Set(0xE73E, AppStyle.OkGreenText, AppStyle.OkGreenBg);
                state.Set(text, AppStyle.OkGreenText, AppStyle.OkGreenBg);
                break;
            case SourceState.Problem:
                check.Set(0xE783, AppStyle.CheckRedText, AppStyle.CheckRedBg);
                state.Set(text, AppStyle.CheckRedText, AppStyle.CheckRedBg);
                break;
            default:
                check.Set(0xE8A5, AppStyle.TextSecondary, AppStyle.Subtle);
                state.Set(text, AppStyle.TextSecondary, AppStyle.Subtle);
                break;
        }
    }

    /// <summary>자료 카드 왼쪽의 둥근 상태 아이콘(연한 원 + 아이콘 글자).</summary>
    private sealed class StatusDot : Control
    {
        private string _glyph = "";
        private Color _fill = AppStyle.Subtle;

        public StatusDot()
        {
            Size = new Size(38, 38);
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint
                | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        }

        public void Set(int codePoint, Color fore, Color fill)
        {
            _glyph = ((char)codePoint).ToString(); ForeColor = fore; _fill = fill; Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            g.Clear(AppStyle.BackOf(Parent));
            using (var b = new SolidBrush(_fill)) g.FillEllipse(b, 0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
            using var f = AppStyle.IconFont(12f);
            TextRenderer.DrawText(g, _glyph, f, ClientRectangle, ForeColor,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
        }
    }

    /// <summary>
    /// 파트너포탈에서 정산 대상일 기준 세븐 기간(그달 1일 ~ 오늘, 그달 말일까지) 자료를 실제로 내려받아 본다(판매박사 DB 없이 포탈만 확인).
    /// 받은 엑셀은 정산 대상일 날짜의 완료 폴더에 저장된다(일정산 때와 같은 폴더).
    /// </summary>
    private async void OnConnTest(object? sender, EventArgs e)
    {
        var id = _host.Settings.Get(SettingsRepository.KeyPortalId);
        if (string.IsNullOrWhiteSpace(id) || !_host.Settings.HasPortalPassword())
        {
            Ui.Warn(this, "설정에서 파트너포탈 아이디와 비밀번호를 먼저 입력해 주세요.");
            return;
        }

        var expected = ExpectedPeriod(DateOnly.FromDateTime(_date.Value.Date));
        var (from, to) = (expected.SevFrom, expected.SevTo);
        var folderDate = expected.BaseShipDate;
        var portalPath = PlaywrightSevenDownloader.PortalExcelPath(_host.DataRootDir, folderDate, from, to);
        if (!CheckFilesClosed(portalPath)) return;
        var oldText = _connTest.Text;
        _connTest.Enabled = false;
        _run.Enabled = false;
        _connTest.Text = "확인 중...";
        _bottomHint.Text = $"파트너포탈에서 {from:M월 d일} ~ {to:M월 d일} 자료를 받는 중입니다... (30초~1분)";
        try
        {
            _host.Log.Info($"===== 포탈 연결 테스트 버튼: 입고일 {from:yyyy-MM-dd} ~ {to:yyyy-MM-dd} =====");
            var downloader = new PlaywrightSevenDownloader(_host.Settings, _host.DataRootDir, _host.Log)
            {
                Progress = new Progress<string>(s => _bottomHint.Text = $"파트너포탈 · {s}..."),
                FolderDate = folderDate,
            };
            var rows = await Task.Run(() => downloader.GetAsync(from, to));
            int inCnt = rows.Count(r => r.PurchaseKind == "입고");
            int rtCnt = rows.Count(r => r.PurchaseKind == "반품");
            _bottomHint.Text = $"포탈 연결 성공 — 입고 {inCnt}건, 반품 {rtCnt}건";
            Ui.Info(this,
                $"파트너포탈에서 {from:M월 d일} ~ {to:M월 d일} 자료를 받았습니다.\n\n" +
                $"입고 {inCnt}건 (합계 {rows.Where(r => r.PurchaseKind == "입고").Sum(r => r.Amount):N0}원)\n" +
                $"반품 {rtCnt}건 (합계 {rows.Where(r => r.PurchaseKind == "반품").Sum(r => r.Amount):N0}원)\n\n" +
                $"받은 엑셀 : 완료\\{folderDate:yyyy-MM-dd}\\ 폴더");
        }
        catch (SevenDataException ex)
        {
            _bottomHint.Text = "포탈 연결 확인 실패";
            Ui.Warn(this, ex.Message);
        }
        catch (Exception ex)
        {
            _host.Log.Error("포탈 연결 테스트", ex);
            _bottomHint.Text = "포탈 연결 확인 중 오류";
            Ui.Error(this, $"포탈 연결 확인 중 문제가 발생했습니다.\n\n{ex.Message}\n\n문제가 계속되면 개발자에게 logs 폴더의 기록을 전달해 주세요.");
        }
        finally
        {
            _connTest.Text = oldText;
            _connTest.Enabled = true;
            _run.Enabled = true;
        }
    }

    /// <summary>
    /// 판매박사 DB를 읽기 전에 메인 PC DB를 무조건 가져온다(요구사항 5.3).
    /// 가져오지 못하면(설정 없음·연결 안 됨·판매박사 실행 중·복사 실패·취소) 일정산은 실패 — 안내 후 false.
    /// 단, 설정 옵션 "못 가져오면 이 PC DB로 계속"이 켜져 있으면 물어본 뒤 이 PC DB로 계속할 수 있다
    /// (<paramref name="usedLocal"/> = true).
    /// </summary>
    private bool PullFromMainPc(out string? error, out bool usedLocal)
    {
        usedLocal = false;
        bool ok;
        using (var f = new DbPullForm(_host))
        {
            f.ShowDialog(this);
            ok = f.Succeeded;
            error = f.ErrorMessage;
        }
        RefreshState();
        if (ok) return true;

        if (AskUseLocalDb(error))
        {
            usedLocal = true;
            return true;
        }

        _host.Log.Warn($"일정산 실패 - 메인 PC DB 가져오기 실패: {error}");
        Ui.Warn(this,
            "메인 PC에서 판매박사 DB를 가져오지 못해 일정산을 할 수 없습니다.\n\n" +
            $"{error}\n\n" +
            "문제를 해결한 뒤 다시 실행해 주세요.");
        return false;
    }

    /// <summary>
    /// 설정 옵션이 켜져 있고 이 PC에 판매박사 DB 파일이 있으면, 가져오기 실패 사유와 이 PC DB 수정 시각을 보여 주고
    /// 이 PC DB로 정산할지 묻는다. 옵션이 꺼져 있거나 파일이 없거나 사용자가 [아니요]면 false.
    /// </summary>
    private bool AskUseLocalDb(string? error)
    {
        if (_host.Settings.Get(SettingsRepository.KeyUseLocalDbOnPullFail) != "1") return false;

        var local = _host.ResolvePanmaeDbPath();
        if (string.IsNullOrWhiteSpace(local) || !File.Exists(local))
        {
            _host.Log.Warn($"메인 PC DB 가져오기 실패 - 이 PC DB 파일도 없어 계속할 수 없음: {local}");
            return false;
        }

        var modified = File.GetLastWriteTime(local);
        _host.Log.Info($"메인 PC DB 가져오기 실패 - 이 PC DB로 계속할지 물음 (이 PC DB 수정 시각 {modified:yyyy-MM-dd HH:mm}): {error}");
        bool yes = Ui.Confirm(this,
            "메인 PC에서 판매박사 DB를 가져오지 못했어요.\n\n" +
            $"{error}\n\n" +
            $"이 PC에 있는 판매박사 DB로 정산할까요?\n" +
            $"이 PC DB 수정 시각 : {modified:M월 d일 HH:mm}\n\n" +
            "(메인 PC보다 오래된 자료라 최근 전표가 빠졌을 수 있어요.\n" +
            " [아니요]를 누르면 정산을 멈춰요.)");
        _host.Log.Warn(yes
            ? $"메인 PC DB를 가져오지 못해 이 PC DB로 일정산 계속: {local}"
            : "메인 PC DB 가져오기 실패 - 사용자가 이 PC DB로 계속하지 않음");
        return yes;
    }

    /// <summary>
    /// 이번 실행에서 덮어쓸 엑셀(포탈 자료·일정산 결과)이 엑셀에 열려 있는지 확인한다.
    /// 열려 있으면 쉬운 말로 안내하고 false.
    /// </summary>
    private bool CheckFilesClosed(params string[] paths)
    {
        var open = paths.FirstOrDefault(FileGuard.IsLocked);
        if (open is null) return true;
        _host.Log.Warn($"엑셀이 열려 있어 실행하지 않음: {open}");
        Ui.Warn(this, FileGuard.OpenFileMessage(open));
        return false;
    }

    private async void OnRun(object? sender, EventArgs e)
    {
        var target = DateOnly.FromDateTime(_date.Value.Date);
        var today = DateOnly.FromDateTime(DateTime.Today);   // 정산일 = 실행하는 날
        var mode = _useExcel ? "엑셀 직접 넣기" : _host.IsDevelopment ? "자동(개발 모드)" : "자동";
        _host.Log.Info($"===== 일정산 실행 버튼: 정산 대상일 {target:yyyy-MM-dd}({target.DayOfWeek}), 정산일(오늘) {today:yyyy-MM-dd}, 방식 {mode} =====");
        if (target >= today)
        {
            // 프로그램을 켜 둔 채 자정이 지난 경우 등
            Ui.Warn(this, "정산 대상일은 어제까지 고를 수 있어요.\n날짜를 다시 골라 주세요.");
            _date.MaxDate = DateTime.Today.AddDays(-1);
            return;
        }

        _run.Enabled = false;
        _connTest.Enabled = false;
        var runText = _run.Text;
        _run.Text = "처리 중...";
        _progress.Start();
        int current = StepPull; // 실패 표시용: 지금 진행 중인 단계
        void Begin(int step, string detail)
        {
            current = step;
            _progress.Begin(step, detail);
            _bottomHint.Text = detail;
        }
        void Stop(string reason, string? stepDetail = null)
        {
            _progress.Fail(current, stepDetail ?? reason);
            _progress.Finish(false, $"일정산을 끝내지 못했어요 — {reason}");
            _bottomHint.Text = $"중단 — {reason}";
            _host.Log.Warn($"일정산 중단 (정산 대상일 {target:yyyy-MM-dd}, 단계 {current + 1}): {reason}");
        }

        try
        {
            // 1) 판매박사 DB를 읽기 전에 메인 PC DB를 무조건 가져온다. 못 가져오면 일정산 실패
            //    (설정 옵션이 켜져 있으면 물어본 뒤 이 PC DB로 계속).
            //    (개발 모드는 메인 PC가 없으므로 db 폴더 파일 사용, 엑셀 직접 넣기는 DB를 읽지 않음)
            if (_useExcel) _progress.Skip(StepPull, "엑셀 직접 넣기라 건너뜀");
            else if (_host.IsDevelopment) _progress.Skip(StepPull, "개발 모드라 건너뜀 (db 폴더 파일 사용)");
            else
            {
                Begin(StepPull, "메인 PC에서 판매박사 DB를 가져오는 중...");
                if (!PullFromMainPc(out var pullError, out var usedLocal))
                {
                    Stop("메인 PC DB를 가져오지 못했어요", FirstLine(pullError));
                    return;
                }
                _progress.Done(StepPull, usedLocal
                    ? $"메인 PC DB를 못 가져와 이 PC DB로 진행 — {FirstLine(pullError)}"
                    : "메인 PC DB 가져옴");
            }

            // 2) 판매박사 전표 : 그달 1일 ~ 정산 대상일 전표를 읽는다. 대상일에 세븐 전표가 없으면 마지막 전표 날로 바꿀지 묻는다
            Begin(StepPan, _useExcel ? "넣는곳의 판매박사 엑셀을 읽는 중..." : "판매박사 DB에서 전표를 읽는 중...");
            var (allPan, lastShip, panmaeTime, source) = await Task.Run(() => GatherPan(target));
            var baseDate = target;
            if (lastShip != target)
            {
                _progress.Detail(StepPan, $"{target:M/d}에 전표 없음 — {lastShip:M/d}로 바꿀지 확인 중");
                _host.Log.Info($"정산 대상일 {target:yyyy-MM-dd}에 세븐 전표 없음, 마지막 전표 날 {lastShip:yyyy-MM-dd}");
                if (!Ui.Confirm(this,
                        $"{target:M월 d일}({DowText(target)})에는 판매박사 세븐일레븐 전표가 없어요.\n\n" +
                        $"전표가 있는 마지막 날은 {lastShip:M월 d일}({DowText(lastShip)})이에요.\n" +
                        $"{source}\n\n" +
                        $"{lastShip:M월 d일} 기준으로 정산할까요?\n" +
                        "(연휴가 아닌데 날짜가 많이 앞서면 오래된 판매박사 자료일 수 있어요)"))
                {
                    _host.Log.Info("정산 대상일 변경 안내에서 사용자가 정산 취소");
                    Stop("정산 대상일 확인에서 정산을 취소했어요", $"{target:M/d} 전표 없음 — 사용자가 취소");
                    return;
                }
                _host.Log.Info($"정산 대상일을 {lastShip:yyyy-MM-dd}로 바꿔 진행");
                baseDate = lastShip;
            }
            var period = new ClosePeriod(today, baseDate);
            var pan = allPan.Where(r => period.InPan(r.Date)).ToList();
            _host.Log.Info($"정산 기간: {period.Describe()} · 판매박사 전표 {pan.Count}건, 합계 {pan.Sum(r => r.Amount):N0}원");
            int panSeven = pan.Count(p => ReconcileEngine.IncludeVendor(p.Vendor));
            _progress.Done(StepPan,
                $"정산 대상일 {period.BaseShipDate:M/d} · 출고일 {period.PanFrom:M/d}~{period.PanTo:M/d} 전표 {panSeven}건");
            ShowPeriod(period);

            // 덮어쓸 결과·포탈 엑셀이 열려 있으면 오래 기다리기 전에 바로 안내
            var resultPaths = new DailyCloseService(_host.Db, _host.DataRootDir, _host.Log).ResultExcelPaths(period);
            var portalPath = PlaywrightSevenDownloader.PortalExcelPath(_host.DataRootDir, period.BaseShipDate, period.SevFrom, period.SevTo);
            if (!CheckFilesClosed(_useExcel ? [.. resultPaths] : [.. resultPaths, portalPath]))
            {
                Stop("열려 있는 엑셀을 닫은 뒤 다시 실행해 주세요");
                return;
            }

            // 3) 세븐 입고·반품 : 그달 1일 ~ 오늘(그달 말일을 넘지 않음)
            Begin(StepSev, _useExcel ? "넣는곳의 세븐일레븐 엑셀을 읽는 중..." : "파트너포탈 준비 중...");
            var portalStep = new Progress<string>(s =>
            {
                _progress.Detail(StepSev, $"파트너포탈 · {s}...");
                _bottomHint.Text = $"세븐일레븐 자료 · {s}...";
            });
            var sev = await Task.Run(() => GatherSev(period, portalStep));
            int inCnt = sev.Count(r => r.PurchaseKind == "입고"), rtCnt = sev.Count(r => r.PurchaseKind == "반품");
            _progress.Done(StepSev, $"입고일 {period.SevFrom:M/d}~{period.SevTo:M/d} · 입고 {inCnt}건 · 반품 {rtCnt}건");

            // 4) 대사 · 결과 저장
            Begin(StepClose, "판매박사와 세븐 금액을 행 단위로 맞춰 보고 결과 엑셀을 만드는 중...");
            var output = await Task.Run(() =>
                new DailyCloseService(_host.Db, _host.DataRootDir, _host.Log).Run(period, pan, sev, panmaeTime));
            var sum = output.Result.Summary;
            _progress.Done(StepClose, $"전체 {sum.Total}건 · 확인 필요 {sum.CheckCount}건");
            _progress.Finish(true, "일정산을 마쳤어요");
            _bottomHint.Text = $"완료 — 확인 필요 {sum.CheckCount}건";
            _shell.ShowDailyCloseResult(period.BaseShipDate, output);
        }
        catch (ReconcileException ex) { Stop(FirstLine(ex.Message)); Ui.Warn(this, ex.Message); }
        catch (PanmaeReadException ex) { Stop(FirstLine(ex.Message)); Ui.Warn(this, ex.Message); }
        catch (SevenDataException ex) { Stop(FirstLine(ex.Message)); Ui.Warn(this, ex.Message); }
        catch (Exception ex)
        {
            _host.Log.Error($"일정산 실행 (단계 {current + 1})", ex);
            Stop("예상치 못한 오류", ex.Message);
            Ui.Error(this, $"일정산 중 문제가 발생했습니다.\n\n{ex.Message}\n\n문제가 계속되면 개발자에게 logs 폴더의 기록을 전달해 주세요.");
        }
        finally
        {
            _run.Enabled = true;
            _connTest.Enabled = true;
            _run.Text = runText;
        }
    }

    private static string FirstLine(string? text) =>
        string.IsNullOrWhiteSpace(text) ? "알 수 없는 이유" : text.Split('\n')[0].Trim();

    /// <returns>판매박사 전표(대상일 전 약 95일 ~ 대상일, 기간은 호출 측이 거름), 대상일까지 세븐 전표가 있는 마지막 날,
    /// DB 수정 시각, 읽은 자료 설명.</returns>
    private (IReadOnlyList<PanRow> rows, DateOnly lastShip, DateTime? time, string source) GatherPan(DateOnly target)
    {
        if (!_useExcel)
        {
            var reader = new PanmaeDbReader(_host.CreatePanmaeOptions(), _host.Log);
            // DB를 열면 Firebird가 내부 정보를 기록해 파일 수정 시각이 바뀌므로, 읽기 전에 기준 시각을 잡는다
            var modified = reader.GetSourceModified();
            var (rows, last) = reader.ReadForClose(target);
            return (rows, last, modified, $"읽은 DB : {reader.SourceDbPath}\nDB 수정 시각 : {modified:yyyy-MM-dd HH:mm}");
        }

        var scan = ScanInbox();
        _host.Log.Info($"넣는곳 판매박사 엑셀 {scan.pan.Count}개: {string.Join(", ", scan.pan.Select(Path.GetFileName))}");
        if (scan.pan.Count == 0)
            throw new ReconcileException("넣는곳에 판매박사 자료 엑셀이 없습니다.\n판매박사 전표 목록을 넣어 주세요.");
        if (scan.pan.Count > 1)
            throw new ReconcileException("판매박사 자료 엑셀이 여러 개입니다.\n이번 정산 대상 1개만 남겨 주세요.");
        var all = ExcelInputReader.ReadPan(scan.pan[0]);
        _host.Log.Info($"넣는곳 판매박사 엑셀 읽음: {all.Count}행");
        var seven = all.Where(r => !string.IsNullOrWhiteSpace(r.StoreName) && ReconcileEngine.IncludeVendor(r.Vendor));
        if (ClosePeriod.LastShipDateOnOrBefore(seven.Select(r => r.Date), target) is not { } b)
            throw new ReconcileException(
                $"판매박사 엑셀에 정산 대상일({target:M월 d일})까지의 세븐일레븐 전표가 없습니다.\n" +
                "그달 1일부터 정산 대상일까지의 전표 목록을 넣어 주세요.");
        return (all, b, File.GetLastWriteTime(scan.pan[0]), $"읽은 엑셀 : {Path.GetFileName(scan.pan[0])}");
    }

    private IReadOnlyList<SevRow> GatherSev(ClosePeriod period, IProgress<string>? progress = null)
    {
        if (!_useExcel)
        {
            var downloader = new PlaywrightSevenDownloader(_host.Settings, _host.DataRootDir, _host.Log)
            {
                Progress = progress,
                FolderDate = period.BaseShipDate,
            };
            return downloader.GetAsync(period.SevFrom, period.SevTo).GetAwaiter().GetResult();
        }

        var scan = ScanInbox();
        _host.Log.Info($"넣는곳 세븐일레븐 엑셀 {scan.sev.Count}개: {string.Join(", ", scan.sev.Select(Path.GetFileName))}");
        if (scan.sev.Count == 0)
            throw new SevenDataException("넣는곳에 세븐일레븐 자료 엑셀이 없습니다.\n파트너포탈 [직납 입고 내역 조정] › [조회] 탭에서 내려받은 엑셀을 넣어 주세요.");
        var rows = new ManualSevenProvider(scan.sev).GetAsync(period.SevFrom, period.SevTo).GetAwaiter().GetResult();
        _host.Log.Info($"넣는곳 세븐일레븐 엑셀 읽음: 입고일 {period.SevFrom:M/d}~{period.SevTo:M/d} {rows.Count}행");
        return rows;
    }

    private (List<string> pan, List<string> sev) ScanInbox()
    {
        var pan = new List<string>();
        var sev = new List<string>();
        if (!Directory.Exists(_host.InboxDir)) return (pan, sev);
        foreach (var f in Directory.EnumerateFiles(_host.InboxDir))
        {
            var ext = Path.GetExtension(f).ToLowerInvariant();
            if (ext is not (".xlsx" or ".xls" or ".xlsm")) continue;
            if (Path.GetFileName(f).StartsWith("~$")) continue;
            try
            {
                switch (ExcelInputReader.Detect(f))
                {
                    case InputKind.Pan: pan.Add(f); break;
                    case InputKind.Sev:
                    case InputKind.SevStore: sev.Add(f); break;
                }
            }
            catch { /* 무시 */ }
        }
        return (pan, sev);
    }

}
