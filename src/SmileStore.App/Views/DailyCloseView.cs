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
        _date.Value = DailyCloseService.DefaultSettleDate().ToDateTime(TimeOnly.MinValue);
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
            "판매박사 DB에서 그달 1일부터 기준 출고일까지 세븐일레븐 판매 전표를 가져옵니다. 실행할 때마다 메인 PC DB를 먼저 가져와요.", _panMeta, _panState, null));
        root.Controls.Add(BuildSourceCard(_sevCheck, "세븐일레븐 입고 · 반품",
            "파트너포탈 [직납 입고 내역 조정]에서 그달 1일부터 정산일까지 입고 · 반품을 자동으로 내려받습니다.", _sevMeta, _sevState, _connTest));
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
        left.Controls.Add(new Label { Text = "정산일 (기본은 오늘)", AutoSize = true, Font = AppStyle.Font(10f), ForeColor = AppStyle.TextSecondary, Margin = new Padding(2, 0, 0, 0) });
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
        next.Click += (_, _) => _date.Value = _date.Value.AddDays(1);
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

        // 기준 출고일은 실행할 때 판매박사 전표로 정해지므로, 여기서는 정산일 전날을 기준으로 예상 기간만 보여 준다
        var (from, to) = ExpectedSevRange(d);
        _chipBase.Set("기준 출고일", "실행할 때 정해져요", pending: true);
        _chipPan.Set("판매박사 출고일", $"{from:M/d} ~ 기준 출고일");
        _chipSev.Set("세븐 입고일", $"{from:M/d} ~ {to:M/d}");
    }

    /// <summary>실행 뒤 실제 정산 기간으로 칩을 채운다.</summary>
    private void ShowPeriod(ClosePeriod p)
    {
        _chipBase.Set("기준 출고일", $"{p.BaseShipDate:M/d} ({DowText(p.BaseShipDate)})");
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

    /// <summary>정산일 전날이 기준 출고일이라고 가정한 세븐 조회 기간(연결 테스트·화면 안내용).</summary>
    private static (DateOnly from, DateOnly to) ExpectedSevRange(DateOnly settle)
    {
        var p = new ClosePeriod(settle, settle.AddDays(-1));
        return (p.SevFrom, p.SevTo);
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
    /// 파트너포탈에서 정산일 기준 세븐 기간(그달 1일 ~ 정산일) 자료를 실제로 내려받아 본다(판매박사 DB 없이 포탈만 확인).
    /// 받은 엑셀은 정산일 전날 날짜의 완료 폴더에 저장된다(일정산 때는 기준 출고일 폴더).
    /// </summary>
    private async void OnConnTest(object? sender, EventArgs e)
    {
        var id = _host.Settings.Get(SettingsRepository.KeyPortalId);
        if (string.IsNullOrWhiteSpace(id) || !_host.Settings.HasPortalPassword())
        {
            Ui.Warn(this, "설정에서 파트너포탈 아이디와 비밀번호를 먼저 입력해 주세요.");
            return;
        }

        var settle = DateOnly.FromDateTime(_date.Value.Date);
        var (from, to) = ExpectedSevRange(settle);
        var folderDate = settle.AddDays(-1);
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
    /// </summary>
    private bool PullFromMainPc(out string? error)
    {
        bool ok;
        using (var f = new DbPullForm(_host))
        {
            f.ShowDialog(this);
            ok = f.Succeeded;
            error = f.ErrorMessage;
        }
        RefreshState();
        if (ok) return true;

        _host.Log.Warn($"일정산 실패 - 메인 PC DB 가져오기 실패: {error}");
        Ui.Warn(this,
            "메인 PC에서 판매박사 DB를 가져오지 못해 일정산을 할 수 없습니다.\n\n" +
            $"{error}\n\n" +
            "문제를 해결한 뒤 다시 실행해 주세요.");
        return false;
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
        var settle = DateOnly.FromDateTime(_date.Value.Date);
        var mode = _useExcel ? "엑셀 직접 넣기" : _host.IsDevelopment ? "자동(개발 모드)" : "자동";
        _host.Log.Info($"===== 일정산 실행 버튼: 정산일 {settle:yyyy-MM-dd}({settle.DayOfWeek}), 방식 {mode} =====");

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
            _host.Log.Warn($"일정산 중단 (정산일 {settle:yyyy-MM-dd}, 단계 {current + 1}): {reason}");
        }

        try
        {
            // 1) 판매박사 DB를 읽기 전에 메인 PC DB를 무조건 가져온다. 못 가져오면 일정산 실패.
            //    (개발 모드는 메인 PC가 없으므로 db 폴더 파일 사용, 엑셀 직접 넣기는 DB를 읽지 않음)
            if (_useExcel) _progress.Skip(StepPull, "엑셀 직접 넣기라 건너뜀");
            else if (_host.IsDevelopment) _progress.Skip(StepPull, "개발 모드라 건너뜀 (db 폴더 파일 사용)");
            else
            {
                Begin(StepPull, "메인 PC에서 판매박사 DB를 가져오는 중...");
                if (!PullFromMainPc(out var pullError))
                {
                    Stop("메인 PC DB를 가져오지 못했어요", FirstLine(pullError));
                    return;
                }
                _progress.Done(StepPull, "메인 PC DB 가져옴");
            }

            // 2) 판매박사 전표 : 기준 출고일을 찾고 그달 1일 ~ 기준 출고일 전표를 읽는다
            Begin(StepPan, _useExcel ? "넣는곳의 판매박사 엑셀을 읽는 중..." : "판매박사 DB에서 기준 출고일과 전표를 찾는 중...");
            var (period, pan, panmaeTime, gapInfo) = await Task.Run(() => GatherPan(settle));
            _host.Log.Info($"정산 기간: {period.Describe()}");
            // 기준 출고일이 정산일보다 많이 앞서면(연휴 또는 오래된 DB) 사용자에게 확인
            if (gapInfo is not null)
            {
                _progress.Detail(StepPan, $"기준 출고일 {period.BaseShipDate:M/d} — 계속할지 확인 중");
                if (!Ui.Confirm(this, gapInfo))
                {
                    _host.Log.Info("기준 출고일 확인 안내에서 사용자가 정산 취소");
                    Stop("기준 출고일 확인에서 정산을 취소했어요", $"기준 출고일 {period.BaseShipDate:M/d} — 사용자가 취소");
                    return;
                }
                _host.Log.Info("기준 출고일 확인 안내에서 사용자가 계속 진행 선택");
            }
            int panSeven = pan.Count(p => ReconcileEngine.IncludeVendor(p.Vendor));
            _progress.Done(StepPan,
                $"기준 출고일 {period.BaseShipDate:M/d} · 출고일 {period.PanFrom:M/d}~{period.PanTo:M/d} 전표 {panSeven}건");
            ShowPeriod(period);

            // 덮어쓸 결과·포탈 엑셀이 열려 있으면 오래 기다리기 전에 바로 안내
            var resultPaths = new DailyCloseService(_host.Db, _host.DataRootDir, _host.Log).ResultExcelPaths(period);
            var portalPath = PlaywrightSevenDownloader.PortalExcelPath(_host.DataRootDir, period.BaseShipDate, period.SevFrom, period.SevTo);
            if (!CheckFilesClosed(_useExcel ? [.. resultPaths] : [.. resultPaths, portalPath]))
            {
                Stop("열려 있는 엑셀을 닫은 뒤 다시 실행해 주세요");
                return;
            }

            // 3) 세븐 입고·반품 : 그달 1일 ~ 정산일(그달 말일을 넘지 않음)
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

    /// <summary>기준 출고일이 정산일보다 이만큼(일) 넘게 앞서면 확인을 받는다(연휴·오래된 DB 대비).</summary>
    private const int BaseGapConfirmDays = 4;

    /// <returns>정산 기간, 전표(그달 1일 ~ 기준 출고일), DB 수정 시각, 확인 문구(필요 없으면 null).</returns>
    private (ClosePeriod period, IReadOnlyList<PanRow> pan, DateTime? time, string? gapInfo) GatherPan(DateOnly settle)
    {
        ClosePeriod period;
        IReadOnlyList<PanRow> rows;
        DateTime? modified;
        string source;

        if (!_useExcel)
        {
            var dbPath = _host.ResolvePanmaeDbPath();
            if (string.IsNullOrWhiteSpace(dbPath) || !File.Exists(dbPath))
                throw new PanmaeReadException("판매박사 DB 경로가 설정되어 있지 않거나 파일이 없습니다.\n설정 화면에서 판매박사 DB 경로를 확인해 주세요.");
            var fbembed = Path.Combine(_host.BaseDir, "fbembed.dll");
            if (!File.Exists(fbembed))
                throw new PanmaeReadException(
                    "판매박사 DB를 여는 데 필요한 파일(fbembed.dll)이 프로그램 폴더에 없습니다.\n" +
                    "프로그램을 다시 설치하거나 개발자에게 알려 주세요.\n" +
                    "(logs 폴더의 기록도 함께 전달해 주세요.)");
            var reader = new PanmaeDbReader(new PanmaeDbOptions
            {
                SourceDbPath = dbPath,
                ClientLibrary = fbembed,
            }, _host.Log);
            // DB를 열면 Firebird가 내부 정보를 기록해 파일 수정 시각이 바뀌므로, 읽기 전에 기준 시각을 잡는다
            modified = reader.GetSourceModified();
            (period, rows) = reader.ReadForClose(settle);
            source = $"읽은 DB : {reader.SourceDbPath}\nDB 수정 시각 : {modified:yyyy-MM-dd HH:mm}";
        }
        else
        {
            var scan = ScanInbox();
            _host.Log.Info($"넣는곳 판매박사 엑셀 {scan.pan.Count}개: {string.Join(", ", scan.pan.Select(Path.GetFileName))}");
            if (scan.pan.Count == 0)
                throw new ReconcileException("넣는곳에 판매박사 자료 엑셀이 없습니다.\n판매박사 전표 목록을 넣어 주세요.");
            if (scan.pan.Count > 1)
                throw new ReconcileException("판매박사 자료 엑셀이 여러 개입니다.\n이번 정산 대상 1개만 남겨 주세요.");
            var all = ExcelInputReader.ReadPan(scan.pan[0]);
            _host.Log.Info($"넣는곳 판매박사 엑셀 읽음: {all.Count}행");
            var seven = all.Where(r => !string.IsNullOrWhiteSpace(r.StoreName) && ReconcileEngine.IncludeVendor(r.Vendor));
            if (ClosePeriod.FindBaseShipDate(seven.Select(r => r.Date), settle) is not { } b)
                throw new ReconcileException(
                    $"판매박사 엑셀에 정산일({settle:M월 d일}) 전의 세븐일레븐 전표가 없습니다.\n" +
                    "그달 1일부터 정산일 전날까지의 전표 목록을 넣어 주세요.");
            period = new ClosePeriod(settle, b);
            rows = all.Where(r => period.InPan(r.Date)).ToList();
            modified = File.GetLastWriteTime(scan.pan[0]);
            source = $"읽은 엑셀 : {Path.GetFileName(scan.pan[0])}";
        }

        string? gapInfo = null;
        int gap = settle.DayNumber - period.BaseShipDate.DayNumber;
        if (gap > BaseGapConfirmDays)
        {
            gapInfo =
                $"판매박사 전표가 있는 마지막 날(기준 출고일)이 {period.BaseShipDate:M월 d일}로, 정산일보다 {gap}일 앞섭니다.\n\n" +
                $"{source}\n\n" +
                "연휴가 아니라면 오래된 판매박사 자료를 읽은 것일 수 있습니다.\n" +
                $"그래도 {period.BaseShipDate:M월 d일} 기준으로 정산할까요?";
        }
        return (period, rows, modified, gapInfo);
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
