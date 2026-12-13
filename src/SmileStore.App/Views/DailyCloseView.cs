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
/// 제목 → ① 정산할 날짜(+정산 기간 표) → ② 시작 전 확인 → ③ 자료 확인 → 진행 순서 → 실행 버튼 (UI 정리안 2026-12-11).
/// 판매박사 전표는 DB, 세븐 입고/반품은 파트너포탈 자동. (엑셀 직접 넣기 링크는 2026-12-06 사용자 요청으로 화면에서 없앰. 읽기 코드는 남겨 둠)
/// 레이아웃은 FlowLayoutPanel/Dock Top + 카드별 2x2 TableLayoutPanel(Anchor=Right) 등 검증된 패턴만 사용.
/// 2026-12-11 : 카드·날짜 고르기·버튼·상태 배지·체크를 AntdUI로 바꿈(AntdKit). 진행 단계(RunProgress)와 안내 창(Ui)은 그대로.
/// </summary>
public sealed class DailyCloseView : UserControl
{
    private const int MaxW = 1200;   // 큰 화면에서도 너무 퍼지지 않게 최대 폭

    private readonly AppHost _host;
    private readonly MainForm _shell;

    // AntdUI 날짜 고르기(2026-12-11). 값이 비면(지우기) 직전 날짜로 되돌린다 → SelectedDate
    private readonly AntdUI.DatePicker _date = new()
    {
        Format = "yyyy-MM-dd", Size = new Size(160, 40), Font = AppStyle.Font(11f), Radius = 8, ShowButtonToDay = false,
    };
    private DateTime _lastDate;
    private readonly Label _dateBig = new() { AutoSize = true, Font = AppStyle.Font(24f, true), ForeColor = AppStyle.TextPrimary, Margin = new Padding(0) };
    // 정산 기간 표 : 판매박사 출고일 · 세븐 입고일 · 정산하는 날(실행 뒤에는 정산 대상일)
    private readonly PeriodTable _period = new();
    private bool _running;
    private readonly AntdUI.Tag _panState = AntdKit.Tag();
    private readonly AntdUI.Tag _sevState = AntdKit.Tag();
    private readonly Label _panMeta = new() { AutoSize = true, Font = AppStyle.Font(9.5f), ForeColor = AppStyle.Faint, Margin = new Padding(0) };
    private readonly Label _sevMeta = new() { AutoSize = true, Font = AppStyle.Font(9.5f), ForeColor = AppStyle.Faint, Margin = new Padding(0) };
    private readonly AntdUI.Button _connTest = AntdKit.Secondary("연결 테스트");

    private readonly Label _bottomHint = new() { AutoSize = true, Font = AppStyle.Font(10f), ForeColor = AppStyle.TextSecondary };
    private readonly AntdUI.Button _run = AntdKit.Primary("일정산 실행");

    private bool _useExcel;

    // 진행 상태 카드의 단계 번호
    private const int StepPull = 0, StepPan = 1, StepSev = 2, StepClose = 3, StepDetail = 4;
    private readonly RunProgress _progress = new(
        ["메인 PC DB 가져오기", "판매박사 전표 읽기", "세븐일레븐 자료 내려받기", "대사 · 결과 저장", "확인 필요 건 품목 저장"]) { Margin = new Padding(0, 0, 0, 14) };

    public DailyCloseView(AppHost host, MainForm shell)
    {
        AntdKit.EnsureTheme();
        _host = host;
        _shell = shell;
        BackColor = AppStyle.PageBg;
        // 정산 대상일 = 기준 출고일(사용자가 고름). 오늘 전표는 아직 다 안 들어왔으므로 어제까지만 고를 수 있다
        _date.MaxDate = DateTime.Today.AddDays(-1);
        _date.Value = _lastDate = DailyCloseService.DefaultTargetDate().ToDateTime(TimeOnly.MinValue);
        _useExcel = false; // 기본은 자동(DB·포탈). 자동이 안 되면 링크로 엑셀 전환.

        Build();

        _date.ValueChanged += (_, _) =>
        {
            if (_date.Value is { } v) _lastDate = v.Date;
            else _date.Value = _lastDate; // 날짜를 지우면 직전 날짜로 되돌림
            UpdateHero(); RefreshState();
        };
        _connTest.Click += OnConnTest;
        _run.Click += OnRun;

        Load += (_, _) => { _progress.ShowPlan("실행하면 이 순서로 진행돼요"); UpdateHero(); RefreshState(); };
    }

    private void Build()
    {
        var root = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoScroll = true, Padding = new Padding(0) };

        // 위에서 아래로 ① 날짜 → ② 시작 전 확인 → ③ 자료 확인 → 진행 순서 → 실행 (UI 정리안 2026-12-11)
        root.Controls.Add(BuildHeader());
        root.Controls.Add(BuildDateCard());
        root.Controls.Add(BuildReminder());
        root.Controls.Add(BuildSourcesCard());
        root.Controls.Add(_progress);   // 실행 전에는 진행 순서를, 실행 중·후에는 단계별 상태를 보여 줌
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

    private static Control BuildHeader()
    {
        var flow = new FlowLayoutPanel { Height = 70, FlowDirection = FlowDirection.TopDown, WrapContents = false, Margin = new Padding(0, 0, 0, 8) };
        flow.Controls.Add(new Label { Text = "세븐일레븐 입고와 판매박사 전표를 맞춰 봐요", AutoSize = true, Font = AppStyle.Font(10f), ForeColor = AppStyle.TextSecondary, Margin = new Padding(0, 0, 0, 2) });
        flow.Controls.Add(new Label { Text = "일정산 수행", AutoSize = true, Font = AppStyle.PageTitle(), ForeColor = AppStyle.TextPrimary, Margin = new Padding(0) });
        return flow;
    }

    /// <summary>① 정산할 날짜 : 큰 날짜 + 이동 버튼, 아래에 정산 기간 표(판매박사 출고일 · 세븐 입고일 · 정산하는 날).</summary>
    private Control BuildDateCard()
    {
        var card = AntdKit.Card(178, new Padding(22, 16, 22, 18));
        var grid = AntdKit.CardLayout(3, 2);
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 46));
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        grid.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        grid.RowStyles.Add(new RowStyle(SizeType.Absolute, 62));

        grid.Controls.Add(new StepBadge(1) { Anchor = AnchorStyles.Left }, 0, 0);

        var left = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false, Anchor = AnchorStyles.Left, Margin = new Padding(0) };
        left.Controls.Add(new Label { Text = "정산할 날짜 (기본은 어제)", AutoSize = true, Font = AppStyle.Font(10f), ForeColor = AppStyle.TextSecondary, Margin = new Padding(2, 0, 0, 0) });
        left.Controls.Add(_dateBig);
        grid.Controls.Add(left, 1, 0);

        var nav = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.LeftToRight, WrapContents = false, Anchor = AnchorStyles.Right, Margin = new Padding(0) };
        var prev = AntdKit.Secondary(((char)0xE76B).ToString()); prev.Size = new Size(44, 40); prev.Font = AppStyle.IconFont(10f); prev.Margin = new Padding(0, 0, 8, 0);
        var next = AntdKit.Secondary(((char)0xE76C).ToString()); next.Size = new Size(44, 40); next.Font = AppStyle.IconFont(10f); next.Margin = new Padding(8, 0, 0, 0);
        prev.Click += (_, _) => _date.Value = SelectedDate.AddDays(-1);
        next.Click += (_, _) => { if (SelectedDate < MaxTarget) _date.Value = SelectedDate.AddDays(1); };
        _date.Margin = new Padding(0);
        nav.Controls.Add(prev);
        nav.Controls.Add(_date);
        nav.Controls.Add(next);
        grid.Controls.Add(nav, 2, 0);

        _period.Dock = DockStyle.Fill;
        _period.Margin = new Padding(0, 4, 0, 0);
        grid.Controls.Add(_period, 1, 1);
        grid.SetColumnSpan(_period, 2);

        card.Controls.Add(grid);
        return card;
    }

    /// <summary>② 시작 전 확인 : 체크 항목 모양의 안내(실행을 막지는 않음).</summary>
    private Control BuildReminder()
    {
        var card = AntdKit.Card(96, new Padding(22, 14, 22, 12));
        var grid = AntdKit.CardLayout(2, 2);
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 46));
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        grid.RowStyles.Add(new RowStyle(SizeType.Absolute, 36));   // AntdUI 체크는 글자보다 키가 커서 칸을 넉넉히
        grid.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        var badge = new StepBadge(2) { Anchor = AnchorStyles.Left };
        grid.Controls.Add(badge, 0, 0);
        grid.SetRowSpan(badge, 2);
        var check = new AntdUI.Checkbox
        {
            Text = "메인 PC 판매박사 전표를 먼저 고쳐 두었어요", AutoSize = true, Anchor = AnchorStyles.Left | AnchorStyles.Bottom,
            Font = AppStyle.Font(11.5f, true), ForeColor = AppStyle.TextPrimary, Margin = new Padding(0), Cursor = Cursors.Hand,
        };
        grid.Controls.Add(check, 1, 0);
        grid.Controls.Add(new Label
        {
            Text = "수정된 거래명세서대로 고친 다음에 정산해야 결과가 맞아요.", Dock = DockStyle.Fill, TextAlign = ContentAlignment.TopLeft,
            AutoEllipsis = true, Font = AppStyle.Font(10f), ForeColor = AppStyle.TextSecondary, Padding = new Padding(28, 2, 0, 0), Margin = new Padding(0),
        }, 1, 1);
        card.Controls.Add(grid);
        return card;
    }

    /// <summary>③ 자료 확인 : 판매박사 전표 · 세븐 입고·반품 두 줄(상태 배지, 연결 테스트).</summary>
    private Control BuildSourcesCard()
    {
        var card = AntdKit.Card(228, new Padding(22, 14, 22, 8));
        var grid = AntdKit.CardLayout(2, 4);
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 46));
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        grid.RowStyles.Add(new RowStyle(SizeType.Absolute, 40));
        grid.RowStyles.Add(new RowStyle(SizeType.Percent, 50));
        grid.RowStyles.Add(new RowStyle(SizeType.Absolute, 1));
        grid.RowStyles.Add(new RowStyle(SizeType.Percent, 50));

        grid.Controls.Add(new StepBadge(3) { Anchor = AnchorStyles.Left }, 0, 0);
        var head = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.LeftToRight, WrapContents = false, Anchor = AnchorStyles.Left, Margin = new Padding(0) };
        head.Controls.Add(new Label { Text = "자료 확인", AutoSize = true, Font = AppStyle.Section(), ForeColor = AppStyle.TextPrimary, Margin = new Padding(0) });
        head.Controls.Add(new Label { Text = "실행하면 자동으로 가져와요", AutoSize = true, Font = AppStyle.Font(10f), ForeColor = AppStyle.TextSecondary, Margin = new Padding(10, 3, 0, 0) });
        grid.Controls.Add(head, 1, 0);

        grid.Controls.Add(SourceRow("판매박사 전표",
            "판매박사 DB에서 그달 1일부터 정산할 날짜까지 세븐일레븐 전표를 읽어요. 실행할 때마다 메인 PC DB를 먼저 가져와요.",
            _panMeta, _panState, null), 1, 1);
        grid.Controls.Add(new Panel { Dock = DockStyle.Fill, BackColor = AppStyle.Divider, Margin = new Padding(0) }, 1, 2);
        grid.Controls.Add(SourceRow("세븐일레븐 입고 · 반품",
            "파트너포탈 [직납 입고 내역 조정]에서 그달 1일부터 오늘까지(그달 말일까지) 입고 · 반품을 내려받아요.",
            _sevMeta, _sevState, _connTest), 1, 3);

        card.Controls.Add(grid);
        return card;
    }

    private static Control SourceRow(string title, string desc, Label meta, AntdUI.Tag state, AntdUI.Button? action)
    {
        var grid = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 3, RowCount = 3, Margin = new Padding(0), Padding = new Padding(0, 8, 0, 8), BackColor = AppStyle.CardBg };
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));   // 연결 테스트
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));   // 상태 배지
        grid.RowStyles.Add(new RowStyle(SizeType.Absolute, 26));
        grid.RowStyles.Add(new RowStyle(SizeType.Absolute, 22));
        grid.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        grid.Controls.Add(new Label { Text = title, AutoSize = true, Font = AppStyle.Font(12f, true), ForeColor = AppStyle.TextPrimary, Anchor = AnchorStyles.Left, Margin = new Padding(0) }, 0, 0);
        grid.Controls.Add(new Label { Text = desc, Dock = DockStyle.Fill, AutoEllipsis = true, TextAlign = ContentAlignment.MiddleLeft, Font = AppStyle.Font(10f), ForeColor = AppStyle.TextSecondary, Margin = new Padding(0) }, 0, 1);
        meta.Anchor = AnchorStyles.Left | AnchorStyles.Top;
        meta.Margin = new Padding(0, 2, 0, 0);
        grid.Controls.Add(meta, 0, 2);

        if (action is not null)
        {
            action.AutoSize = false; action.Size = new Size(120, 40); action.Anchor = AnchorStyles.Right; action.Margin = new Padding(12, 0, 0, 0);
            grid.Controls.Add(action, 1, 0);
            grid.SetRowSpan(action, 3);
        }
        state.Anchor = AnchorStyles.Right;
        state.Margin = new Padding(12, 0, 0, 0);
        grid.Controls.Add(state, 2, 0);
        grid.SetRowSpan(state, 3);
        return grid;
    }

    private Control BuildBottomBar()
    {
        var grid = new TableLayoutPanel { Height = 76, ColumnCount = 2, RowCount = 1, Margin = new Padding(0, 0, 0, 0) };
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        grid.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        var left = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false, Anchor = AnchorStyles.Left, Margin = new Padding(2, 0, 0, 0) };
        _bottomHint.Text = ""; // 날짜 안내, 실행 중 진행 상황·결과를 보여 준다
        _bottomHint.Margin = new Padding(0, 0, 0, 6);
        left.Controls.Add(_bottomHint);
        grid.Controls.Add(left, 0, 0);

        _run.IconSvg = PlaySvg;
        _run.AutoSize = false; _run.Size = new Size(230, 56); _run.Font = AppStyle.Font(13f, true); _run.Anchor = AnchorStyles.Right; _run.Margin = new Padding(0);
        grid.Controls.Add(_run, 1, 0);
        return grid;
    }

    /// <summary>고른 정산 대상일(날짜만). 값이 비어 있으면 직전에 고른 날짜.</summary>
    private DateTime SelectedDate => (_date.Value ?? _lastDate).Date;

    /// <summary>고를 수 있는 마지막 날(어제).</summary>
    private DateTime MaxTarget => (_date.MaxDate ?? DateTime.Today.AddDays(-1)).Date;

    /// <summary>실행 버튼의 재생 모양 아이콘(AntdUI는 글자색으로 칠함).</summary>
    private const string PlaySvg = "<svg viewBox=\"0 0 24 24\"><path d=\"M7 4.5v15l12.5-7.5z\"/></svg>";

    private void UpdateHero()
    {
        var d = DateOnly.FromDateTime(SelectedDate);
        _dateBig.Text = $"{d.Month}월 {d.Day}일 ({DowText(d)})";

        // 고른 날짜가 곧 기준 출고일. 그 날 전표가 없으면 실행할 때 마지막 전표 날로 바꿀지 묻는다
        var p = ExpectedPeriod(d);
        var today = DateOnly.FromDateTime(DateTime.Today);
        _period.Set(0, "판매박사 출고일", $"{p.PanFrom:M/d} ~ {p.PanTo:M/d}");
        _period.Set(1, "세븐 입고일", $"{p.SevFrom:M/d} ~ {p.SevTo:M/d}");
        _period.Set(2, "정산하는 날", $"{today:M/d} ({DowText(today)}) 오늘");
        if (!_running) _bottomHint.Text = $"{d.Month}월 {d.Day}일 기준으로 정산해요. 끝나면 결과 화면이 열려요.";
    }

    /// <summary>실행 뒤 실제 정산 기간으로 표를 채운다(마지막 전표 날로 바꿨을 수 있음).</summary>
    private void ShowPeriod(ClosePeriod p)
    {
        _period.Set(0, "판매박사 출고일", $"{p.PanFrom:M/d} ~ {p.PanTo:M/d}");
        _period.Set(1, "세븐 입고일", $"{p.SevFrom:M/d} ~ {p.SevTo:M/d}");
        _period.Set(2, "정산 대상일", $"{p.BaseShipDate:M/d} ({DowText(p.BaseShipDate)})");
    }

    private static string DowText(DateOnly d) => d.DayOfWeek switch
    {
        DayOfWeek.Monday => "월", DayOfWeek.Tuesday => "화", DayOfWeek.Wednesday => "수",
        DayOfWeek.Thursday => "목", DayOfWeek.Friday => "금", DayOfWeek.Saturday => "토", _ => "일",
    };

    /// <summary>단계 번호(초록 원 안 흰 숫자).</summary>
    private sealed class StepBadge : Control
    {
        private readonly int _n;
        public StepBadge(int n)
        {
            _n = n;
            Size = new Size(30, 30);
            Margin = new Padding(0);
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint
                | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            g.Clear(AppStyle.BackOf(Parent));
            using (var b = new SolidBrush(AppStyle.Pine)) g.FillEllipse(b, 0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
            TextRenderer.DrawText(g, _n.ToString(), AppStyle.Font(10.5f, true), ClientRectangle, Color.White,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
        }
    }

    /// <summary>
    /// 정산 기간 표 : 옅은 회색 바탕의 둥근 상자를 세 칸으로 나눠 항목 이름(회색)과 값(굵게)을 보여 준다.
    /// (전에는 색 점이 붙은 칩 세 개였음 — 무채색 한 줄로 정리)
    /// </summary>
    private sealed class PeriodTable : Control
    {
        private readonly (string Caption, string Value)[] _cells = [("", ""), ("", ""), ("", "")];
        private static readonly Font CaptionFont = AppStyle.Font(9.5f);
        private static readonly Font ValueFont = AppStyle.Font(12f, true);

        public PeriodTable()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint
                | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        }

        public void Set(int index, string caption, string value)
        {
            _cells[index] = (caption, value);
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            g.Clear(AppStyle.BackOf(Parent));
            var box = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
            using (var path = AppStyle.RoundedPath(box, 10))
            {
                using (var b = new SolidBrush(Color.FromArgb(0xFA, 0xFB, 0xFA))) g.FillPath(b, path);
                using (var p = new Pen(AppStyle.Divider)) g.DrawPath(p, path);
            }
            float cw = (Width - 1) / 3f;
            using var line = new Pen(AppStyle.Divider);
            for (int i = 0; i < 3; i++)
            {
                int x = (int)(i * cw);
                if (i > 0) g.DrawLine(line, x, 1, x, Height - 2);
                var (cap, val) = _cells[i];
                TextRenderer.DrawText(g, cap, CaptionFont, new Rectangle(x + 16, 8, (int)cw - 20, 20), AppStyle.TextSecondary,
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis);
                TextRenderer.DrawText(g, val, ValueFont, new Rectangle(x + 16, 28, (int)cw - 20, 24), AppStyle.TextPrimary,
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis);
            }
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
            SetState(_panState, SourceState.Excel, "엑셀 사용");
            _panMeta.Text = "넣는곳 폴더의 판매박사 엑셀을 사용합니다.";
            SetState(_sevState, SourceState.Excel, "엑셀 사용");
            _sevMeta.Text = "넣는곳 폴더의 세븐일레븐 엑셀을 사용합니다.";
        }
        else
        {
            if (_host.UsesPanmaeServer)
            {
                var sv = _host.PanmaeServerFromSettings();
                bool svOk = sv.Host.Length > 0 && sv.Database.Length > 0;
                SetState(_panState, svOk ? SourceState.Ready : SourceState.Problem, svOk ? "준비됨" : "설정 필요");
                _panMeta.Text = svOk ? $"판매박사 서버에서 바로 읽음 · {sv.Host}" : "판매박사 서버 주소가 없습니다. 설정에서 확인하세요.";
            }
            else
            {
                var dbPath = _host.ResolvePanmaeDbPath();
                bool dbOk = !string.IsNullOrWhiteSpace(dbPath) && File.Exists(dbPath);
                SetState(_panState, dbOk ? SourceState.Ready : SourceState.Problem, dbOk ? "준비됨" : "설정 필요");
                _panMeta.Text = dbOk
                    ? $"DB 수정 {File.GetLastWriteTime(dbPath!):M월 d일 HH:mm} · {Path.GetFileName(dbPath)}"
                    : "판매박사 DB 경로가 없습니다. 설정에서 확인하세요.";
            }

            var id = _host.Settings.Get(SettingsRepository.KeyPortalId);
            bool sevOk = !string.IsNullOrWhiteSpace(id) && _host.Settings.HasPortalPassword();
            SetState(_sevState, sevOk ? SourceState.Ready : SourceState.Problem, sevOk ? "준비됨" : "설정 필요");
            _sevMeta.Text = sevOk ? $"저장된 계정으로 자동 로그인 · 아이디 {id}" : "포탈 아이디/비밀번호가 없습니다. 설정에서 입력하세요.";
        }
    }

    private enum SourceState { Ready, Problem, Excel }

    private static void SetState(AntdUI.Tag state, SourceState s, string text)
    {
        state.Text = text;
        state.Type = s switch
        {
            SourceState.Ready => AntdUI.TTypeMini.Success,
            SourceState.Problem => AntdUI.TTypeMini.Error,
            _ => AntdUI.TTypeMini.Default,
        };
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

        var expected = ExpectedPeriod(DateOnly.FromDateTime(SelectedDate));
        var (from, to) = (expected.SevFrom, expected.SevTo);
        var folderDate = expected.BaseShipDate;
        var portalPath = PlaywrightSevenDownloader.PortalExcelPath(_host.DataRootDir, folderDate, from, to);
        if (!CheckFilesClosed(portalPath)) return;
        var oldText = _connTest.Text;
        _connTest.Enabled = false;
        _run.Enabled = false;
        _connTest.Text = "확인 중...";
        _connTest.Loading = true;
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
            _connTest.Loading = false;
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

    /// <summary>
    /// 결과 화면의 [지금 자료로 다시 맞춰 보기] (2026-12-13) : 그 기준 출고일로 날짜를 맞추고 일정산을 바로 다시 실행한다.
    /// 같은 기준 출고일 결과는 새 결과로 바뀌고 확인메모는 남는다(requirement 5.2).
    /// </summary>
    public void RunAgain(DateOnly baseDate)
    {
        if (_running) { _host.Log.Warn($"다시 맞춰 보기 안 함: 일정산이 이미 실행 중 (기준 출고일 {baseDate:yyyy-MM-dd})"); return; }
        _date.Value = _lastDate = baseDate.ToDateTime(TimeOnly.MinValue);
        UpdateHero();
        RefreshState();
        OnRun(this, EventArgs.Empty);
    }

    private async void OnRun(object? sender, EventArgs e)
    {
        var target = DateOnly.FromDateTime(SelectedDate);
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
        _running = true;
        var runText = _run.Text;
        _run.Text = "처리 중...";
        _run.Loading = true;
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
            else if (_host.UsesPanmaeServer) _progress.Skip(StepPull, "판매박사 서버에서 바로 읽어 가져오지 않음");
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
            int panSeven = pan.Count(p => ReconcileRules.IncludeVendor(p.Vendor));
            _progress.Done(StepPan,
                $"정산 대상일 {period.BaseShipDate:M/d} · 출고일 {period.PanFrom:M/d}~{period.PanTo:M/d} 전표 {panSeven}건");
            ShowPeriod(period);

            // 덮어쓸 포탈 엑셀이 열려 있으면 오래 기다리기 전에 바로 안내
            var portalPath = PlaywrightSevenDownloader.PortalExcelPath(_host.DataRootDir, period.BaseShipDate, period.SevFrom, period.SevTo);
            if (!_useExcel && !CheckFilesClosed([portalPath]))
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
            Begin(StepClose, "판매박사와 세븐 금액을 행 단위로 맞춰 보고 결과를 저장하는 중...");
            var output = await Task.Run(() =>
                new DailyCloseService(_host.Db, _host.Log).Run(period, pan, sev, panmaeTime));
            var sum = output.Result.Summary;
            _progress.Done(StepClose, $"전체 {sum.Total}건 · 확인 필요 {sum.CheckCount}건");

            // 5) 확인 필요 건의 품목(판매박사 전표 품목 + 세븐 포탈 [입고 및 조정] 목록, 조회만)을 저장 → 결과 화면 상세 창.
            //    못 받아도 일정산은 성공으로 끝낸다(상세 창에 "받지 못함"으로 보임)
            if (_useExcel) _progress.Skip(StepDetail, "엑셀 직접 넣기라 건너뜀");
            else if (sum.CheckCount == 0) _progress.Skip(StepDetail, "확인 필요 건이 없어 건너뜀");
            else
            {
                Begin(StepDetail, "확인 필요 건의 품목을 받는 중...");
                var detailStep = new Progress<string>(s =>
                {
                    _progress.Detail(StepDetail, s);
                    _bottomHint.Text = $"확인 필요 건 품목 · {s}";
                });
                var detailText = await Task.Run(() => SaveDetailsAsync(output.Result.Rows, detailStep));
                _progress.Done(StepDetail, detailText);
            }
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
            _running = false;
            _run.Enabled = true;
            _connTest.Enabled = true;
            _run.Text = runText;
            _run.Loading = false;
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
            return (rows, last, modified, _host.UsesPanmaeServer
                ? $"읽은 DB : 판매박사 서버 {reader.SourceDbPath}\n읽은 시각 : {modified:yyyy-MM-dd HH:mm}"
                : $"읽은 DB : {reader.SourceDbPath}\nDB 수정 시각 : {modified:yyyy-MM-dd HH:mm}");
        }

        var scan = ScanInbox();
        _host.Log.Info($"넣는곳 판매박사 엑셀 {scan.pan.Count}개: {string.Join(", ", scan.pan.Select(Path.GetFileName))}");
        if (scan.pan.Count == 0)
            throw new ReconcileException("넣는곳에 판매박사 자료 엑셀이 없습니다.\n판매박사 전표 목록을 넣어 주세요.");
        if (scan.pan.Count > 1)
            throw new ReconcileException("판매박사 자료 엑셀이 여러 개입니다.\n이번 정산 대상 1개만 남겨 주세요.");
        var all = ExcelInputReader.ReadPan(scan.pan[0]);
        _host.Log.Info($"넣는곳 판매박사 엑셀 읽음: {all.Count}행");
        var seven = all.Where(r => !string.IsNullOrWhiteSpace(r.StoreName) && ReconcileRules.IncludeVendor(r.Vendor));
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

    /// <summary>세븐 품목을 받을 최대 건수(점포 × 입고일). 넘으면 나머지는 상세 창에서 "받지 않음"으로 보임.</summary>
    private const int MaxDetailFetch = 80;

    /// <summary>
    /// 확인 필요 건의 품목을 받아 저장한다(결과 화면 상세 창용). 예외를 밖으로 던지지 않고 결과 설명 글을 돌려준다.
    /// 판매박사 : 이 PC DB에서 전표 품목. 세븐 : 포탈 [입고 및 조정] 목록(조회만, 점포 × 입고일 1번에 입고·반품 품목 모두).
    /// </summary>
    private async Task<string> SaveDetailsAsync(IReadOnlyList<ReconcileRow> rows, IProgress<string> progress)
    {
        var repo = new CloseDetailRepository(_host.Db);
        var (panWants, sevWants) = CloseDetailBuilder.Targets(rows);
        var parts = new List<string>();

        try
        {
            progress.Report($"판매박사 품목 읽는 중 ({panWants.Count}건)...");
            var pan = new PanmaeItemReader(_host.CreatePanmaeOptions(), _host.Log).ReadStoreDays(panWants);
            repo.SavePan(pan, DateTime.Now);
            parts.Add($"판매박사 {pan.Count}건");
        }
        catch (Exception ex)
        {
            _host.Log.Warn($"확인 필요 건 판매박사 품목 저장 실패: {ex.Message.Replace('\n', ' ')}");
            parts.Add("판매박사 품목 못 읽음");
        }

        if (sevWants.Count == 0) return string.Join(" · ", parts);
        var today = DateOnly.FromDateTime(DateTime.Today);
        var targets = sevWants.Take(MaxDetailFetch).ToList();
        var got = new List<SevDayItems>();
        try
        {
            progress.Report("파트너포탈 연결 중...");
            await _host.Portal.UseAsync(async client =>
            {
                got.Clear();   // 로그인이 끊겨 처음부터 다시 할 때
                int n = 0;
                foreach (var (code, name, date) in targets)
                {
                    progress.Report($"세븐 품목 받는 중 {++n}/{targets.Count} · {name} {date:M/d}");
                    try
                    {
                        var list = await client.Api.RetrieveAsync(WarhQuery.ForDate(code, name, date, today));
                        got.Add(new SevDayItems(code, date, true, "", DateTime.Now, list.Items));
                    }
                    catch (SevenDataException ex) when (ex is not SevenSessionExpiredException)
                    {
                        got.Add(new SevDayItems(code, date, false, FirstLine(ex.Message), DateTime.Now, []));
                        _host.Log.Warn($"세븐 품목 받기 실패: {code} {name} {date:yyyy-MM-dd} {ex.Message.Replace('\n', ' ')}");
                    }
                }
            }, new Progress<string>(s => progress.Report($"파트너포탈 · {s}...")));
        }
        catch (Exception ex)
        {
            // 로그인 실패 등 : 받지 못한 건은 이유를 남긴다
            _host.Log.Warn($"확인 필요 건 세븐 품목 받기 중단: {ex.Message.Replace('\n', ' ')}");
            var done = got.Select(g => (SevenWarhApi.NormalizeStore(g.StoreCode), g.WarhDate)).ToHashSet();
            foreach (var (code, _, date) in targets.Where(t => !done.Contains((SevenWarhApi.NormalizeStore(t.Item1), t.Item3))))
                got.Add(new SevDayItems(code, date, false, "파트너포탈에 연결하지 못함 — " + FirstLine(ex.Message), DateTime.Now, []));
        }
        try { repo.SaveSev(got); }
        catch (Exception ex) { _host.Log.Error("확인 필요 건 세븐 품목 저장", ex); }

        int ok = got.Count(g => g.Ok);
        parts.Add($"세븐 {ok}/{sevWants.Count}건" + (sevWants.Count > MaxDetailFetch ? $" (최대 {MaxDetailFetch}건까지)" : ""));
        _host.Log.Info($"확인 필요 건 품목 저장: {string.Join(", ", parts)}");
        return string.Join(" · ", parts);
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
                    case InputKind.Sev: sev.Add(f); break;
                }
            }
            catch { /* 무시 */ }
        }
        return (pan, sev);
    }

}
