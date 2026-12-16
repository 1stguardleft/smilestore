using SmileStore.App.Controls;
using SmileStore.App.Forms;
using SmileStore.App.Portal;
using SmileStore.App.Printing;
using SmileStore.Core.Course;
using SmileStore.Core.Excel;
using SmileStore.Core.Firebird;
using SmileStore.Core.IO;
using SmileStore.Core.Portal;
using SmileStore.Core.Storage;

namespace SmileStore.App.Views;

/// <summary>
/// 발주서 작성 (requirement 8.6, 2026-12-11) : 고른 코스의 발주서를 종이와 같은 배치(매장 6곳씩)로 보여 주고
/// 재고·반품·출고·메모를 채운 뒤 인쇄·엑셀로 낸다. 칸을 고칠 때마다 바로 저장한다.
/// 출고는 [출고 채우기]로 목표재고 보충 방식(목표재고 − 오늘 재고, 목표는 지난주 재고 + 출고를 다 팔림·남음에 따라 조정, 2026-12-16)을, 재고는 [재고 채우기]로 파트너포탈 직납 재고 현황(기말재고)을
/// 넣을 수 있다(2026-12-11). 반품은 사람이 입력한다.
/// </summary>
internal sealed class OrderFillPanel : UserControl
{
    private const int BlocksPerRow = 6;
    private const int ColItem = 0, ColStock = 1, ColRet = 2, ColOut = 3;   // 재고·반품·출고 순 (2026-12-13)

    private readonly AppHost _host;
    private readonly CourseCatalog _catalog;
    private readonly OrderEntryRepository _repo;
    private readonly DateOnly _date;
    private readonly IReadOnlyList<OrderItem> _allItems;
    private readonly List<OrderItem> _items;       // 쓰는 품목(발주서 순서)
    private readonly List<CourseEntry> _courses;
    /// <summary>긴급 발주로 이 날짜에만 더한 매장 : 코스 기사 직원번호 → 매장 (2026-12-16).</summary>
    private readonly Dictionary<long, List<ExtraStore>> _extras;
    private readonly Dictionary<long, OrderEntrySheet> _entries = new();   // 코스 기사 직원번호 → 작성 내용
    private int _current;
    private bool _filling;
    private bool _sumAll;

    private readonly Label _title = new() { AutoSize = true, Font = AppStyle.PageTitle(), ForeColor = AppStyle.TextPrimary, Margin = new Padding(0, 4, 0, 0) };
    private readonly Label _sub = new() { AutoSize = true, Font = AppStyle.Font(10f), ForeColor = AppStyle.TextSecondary, Margin = new Padding(0, 4, 0, 0) };
    private readonly Label _saved = new() { AutoSize = true, Font = AppStyle.Font(9.5f, true), ForeColor = AppStyle.OkGreenText, Anchor = AnchorStyles.Right, Margin = new Padding(0, 0, 14, 0) };
    private readonly FlowLayoutPanel _courseBar = new() { Dock = DockStyle.Fill, AutoSize = true, WrapContents = true, Margin = new Padding(0, 0, 0, 10) };
    private readonly Label _progress = new() { AutoSize = true, Font = AppStyle.Font(10f), ForeColor = AppStyle.TextSecondary, Margin = new Padding(0) };
    // 채우기 버튼은 흰 바탕 + 굵은 글씨(화면의 초록 주 버튼은 [인쇄] 하나, UI 점검 2026-12-15). 순서는 ① 재고 → ② 출고
    private readonly AntdUI.Button _stockFill = FillButton("① 재고 채우기 (파트너포탈)");
    private readonly AntdUI.Button _autoFill = FillButton("② 출고 채우기 (목표재고)");
    // 출고 지우기 · 모두 지우기 : 채우기 버튼과 떨어진 오른쪽 끝, 흰 바탕 + 빨간 글씨·테두리(덜 눈에 띄게, 누르면 빨간 확인 창)
    private readonly AntdUI.Button _clearOut = ClearButton("출고 지우기…");
    private readonly AntdUI.Button _clear = ClearButton("모두 지우기…");
    private AntdUI.Button? _slips;   // 판매박사 전표 넣기 : 설정 '전표 넣기'가 켜졌을 때만 보임

    private static AntdUI.Button FillButton(string text)
    {
        var b = AppStyle.SecondaryButton(text);
        b.Font = AppStyle.Font(11f, true);
        b.ForeColor = AppStyle.TextPrimary;
        return b;
    }

    private static AntdUI.Button ClearButton(string text)
    {
        var b = AppStyle.SecondaryButton(text);
        b.ForeColor = AppStyle.Problem;
        b.ForeHover = AppStyle.Problem;
        b.DefaultBorderColor = AppStyle.CheckRedBorder;
        return b;
    }

    /// <summary>자동 재고 칸 테두리(파랑). 자동 출고는 초록, 반품은 빨강.</summary>
    private static readonly Color StockEdge = Color.FromArgb(0xA9, 0xC4, 0xF5);
    /// <summary>재고 확인 필요 칸(노랑) 테두리 : [재고 채우기]에서 계산 재고가 음수라 0으로 채운 칸과 그 출고 (2026-12-13).</summary>
    private static readonly Color CheckEdge = Color.FromArgb(0xE0, 0xA8, 0x2E);

    /// <summary>
    /// 재고 확인 필요 칸 : 코스(기사 직원번호) → (매장, 품목). 마지막 [재고 채우기] 결과로 바꾸고, 그 칸 재고를 다른 값으로 고치면 빠진다.
    /// 프로그램 DB에는 저장하지 않음(다시 열면 [재고 채우기]를 다시 하면 보임).
    /// </summary>
    private readonly Dictionary<long, HashSet<(long Store, string Item)>> _stockCheck = new();

    private bool IsStockCheck(long storeId, string item) =>
        _stockCheck.TryGetValue(Course.DriverId, out var set) && set.Contains((storeId, item));
    private readonly Label _sumHead = new() { AutoSize = true, Font = AppStyle.Font(10f), ForeColor = AppStyle.TextSecondary, Anchor = AnchorStyles.Left, Margin = new Padding(12, 0, 0, 0) };
    private readonly AntdUI.Button _sumToggle = AppStyle.SecondaryButton("▸  품목별 합계 펼쳐 보기");
    private readonly AntdUI.Button _scopeCourse = AppStyle.SecondaryButton("이 코스");
    private readonly AntdUI.Button _scopeAll = AppStyle.SecondaryButton("고른 코스 모두");
    private readonly DataGridView _sumGrid = new();
    private readonly Card _sumCard = new() { Dock = DockStyle.Fill, Padding = new Padding(16, 8, 16, 8), Margin = new Padding(0, 0, 0, 12) };
    private readonly FlowLayoutPanel _blocks = new() { Dock = DockStyle.Top, AutoSize = true, WrapContents = true, Margin = new Padding(0), Padding = new Padding(0) };
    private readonly Panel _scroll = new() { Dock = DockStyle.Fill, AutoScroll = true, Margin = new Padding(0) };
    private TableLayoutPanel _root = null!;
    private readonly List<StoreBlock> _storeBlocks = new();

    /// <summary>[‹ 돌아가기](발주서 출력으로)를 눌렀을 때.</summary>
    public event EventHandler? BackRequested;

    public OrderFillPanel(AppHost host, CourseCatalog catalog, IReadOnlyList<OrderItem> items, DateOnly date, IReadOnlyList<CourseEntry> courses)
    {
        _host = host;
        _catalog = catalog;
        _repo = new OrderEntryRepository(host.Db);
        _date = date;
        _allItems = items;
        _items = items.Where(i => i.InUse).ToList();
        _courses = courses.ToList();
        _extras = _repo.GetExtraStores(date);
        BackColor = AppStyle.PageBg;
        foreach (var c in courses) _entries[c.DriverId] = _repo.Get(date, c.DriverId);
        Build();
        _host.Portal.Warmup();   // 재고 채우기 전에 파트너포탈 로그인을 뒤에서 미리 해 둠
        ShowCourse(0);
    }

    private CourseEntry Course => _courses[_current];
    private OrderEntrySheet Entry => _entries[Course.DriverId];
    private IReadOnlyList<string> ItemNames => _items.Select(i => i.Name).ToList();

    // ------------------------------------------------------------------ 화면

    private void Build()
    {
        _root = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 6, Margin = new Padding(0), BackColor = AppStyle.PageBg };
        _root.RowStyles.Add(new RowStyle(SizeType.Absolute, 92));   // 제목
        _root.RowStyles.Add(new RowStyle(SizeType.AutoSize));       // 코스 고르기
        _root.RowStyles.Add(new RowStyle(SizeType.Absolute, 124));  // 수량 채우기 (버튼 · 색 설명과 입력 방법)
        _root.RowStyles.Add(new RowStyle(SizeType.Absolute, 64));   // 품목별 합계 (펼치면 커짐)
        _root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));   // 발주서
        _root.RowStyles.Add(new RowStyle(SizeType.Absolute, 30));   // 안내

        _root.Controls.Add(BuildHeader(), 0, 0);
        _root.Controls.Add(_courseBar, 0, 1);
        _root.Controls.Add(BuildFillCard(), 0, 2);
        _root.Controls.Add(BuildSumCard(), 0, 3);
        _scroll.Controls.Add(_blocks);
        _scroll.Resize += (_, _) => LayoutBlocks();
        // 화면을 굴리거나 다른 화면으로 가면 숫자 안내 풍선이 옛 자리에 남지 않게 닫는다 (2026-12-16)
        _scroll.Scroll += (_, _) => HideTips();
        _scroll.MouseWheel += (_, _) => HideTips();
        VisibleChanged += (_, _) => HideTips();
        _root.Controls.Add(_scroll, 0, 4);
        _root.Controls.Add(new Label
        {
            Text = "종이 발주서에도 화면처럼 품목·재고·반품·출고 칸으로 찍혀요.",
            Dock = DockStyle.Fill, Font = AppStyle.Font(10f), ForeColor = AppStyle.TextSecondary, TextAlign = ContentAlignment.MiddleLeft,
        }, 0, 5);

        foreach (var (c, i) in _courses.Select((c, i) => (c, i)))
        {
            var b = AppStyle.SecondaryButton("");
            b.Height = 36; b.Margin = new Padding(0, 0, 8, 0);
            int index = i;
            b.Click += (_, _) => Ui.RunSafe(this, _host.Log, "발주서 작성 코스 바꾸기", () => ShowCourse(index));
            _courseBar.Controls.Add(b);
        }
        if (_courses.Count <= 1) { _courseBar.Visible = false; }
        Controls.Add(_root);
    }

    private Control BuildHeader()
    {
        var t = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 7, RowCount = 1, Margin = new Padding(0) };
        t.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        t.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        t.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        t.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        t.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        t.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        t.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        t.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

        var left = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false, Anchor = AnchorStyles.Left, Margin = new Padding(0) };
        // 돌아가기 : 제목 왼쪽, 다른 버튼과 같은 크기로 잘 보이게 (2026-12-11 사용자 요청)
        var back = AppStyle.SecondaryButton("‹  돌아가기");
        back.Font = AppStyle.Font(11.5f, true); back.ForeColor = AppStyle.Pine;
        back.Height = 48; AppStyle.FitWidth(back, 48); back.Anchor = AnchorStyles.Left; back.Margin = new Padding(0, 0, 18, 0);
        back.Click += (_, _) => { CommitEdits(); BackRequested?.Invoke(this, EventArgs.Empty); };
        t.Controls.Add(back, 0, 0);
        left.Controls.Add(_title);
        left.Controls.Add(_sub);
        t.Controls.Add(left, 1, 0);

        t.Controls.Add(_saved, 2, 0);
        // 긴급 매장 더하기 (2026-12-16 사용자 요청) : 긴급 발주로 코스에 없는 매장 1~2곳을 이 날짜 발주서에만 더함
        var extra = AppStyle.SecondaryButton("＋ 긴급 매장 더하기");
        extra.Height = AppStyle.BtnNormal; AppStyle.FitWidth(extra, 48); extra.Anchor = AnchorStyles.Right; extra.Margin = new Padding(0, 0, 10, 0);
        extra.Click += (_, _) => Ui.RunSafe(this, _host.Log, "긴급 매장 더하기", AddExtraStores);
        SetTip(_barTip, extra, "코스에 없는 매장을 이 날짜 발주서에만 더해요 (코스는 그대로). 맨 뒤에 들어가요.");
        t.Controls.Add(extra, 3, 0);
        // 판매박사 전표 넣기 (requirement 8.7) : 먼저 미리 보기 창이 뜨고, 그 창에서 확인한 뒤에만 넣는다.
        // 시험 중인 기능이라 설정 '전표 넣기'가 켜졌을 때만 보인다(UI 점검 2026-12-15).
        var slips = AppStyle.SecondaryButton("판매박사 전표 넣기…");
        slips.Height = AppStyle.BtnNormal; AppStyle.FitWidth(slips, 48); slips.Anchor = AnchorStyles.Right; slips.Margin = new Padding(0, 0, 10, 0);
        slips.Click += async (_, _) => await PreviewSlipsAsync(slips);
        _slips = slips;
        UpdateSlipButton();
        VisibleChanged += (_, _) => { if (Visible) UpdateSlipButton(); };   // 설정을 바꾸고 돌아왔을 때
        t.Controls.Add(slips, 4, 0);
        var excel = AppStyle.SecondaryButton("엑셀로 저장");
        excel.Height = AppStyle.BtnNormal; AppStyle.FitWidth(excel, 48); excel.Anchor = AnchorStyles.Right; excel.Margin = new Padding(0, 0, 10, 0);
        excel.Click += (_, _) => Ui.RunSafe(this, _host.Log, "발주서 엑셀 저장", SaveExcel);
        t.Controls.Add(excel, 5, 0);
        var print = AppStyle.PineButton("인쇄");
        print.Height = 48; print.Font = AppStyle.Font(12f, true); AppStyle.FitWidth(print, 48, 130); print.Anchor = AnchorStyles.Right; print.Margin = new Padding(0);
        print.Click += (_, _) => Ui.RunSafe(this, _host.Log, "발주서 인쇄", Print);
        t.Controls.Add(print, 6, 0);
        return t;
    }

    /// <summary>설정 '발주서에서 판매박사에 전표 넣기'가 켜졌을 때만 [판매박사 전표 넣기…] 버튼을 보인다.</summary>
    private void UpdateSlipButton()
    {
        if (_slips is null) return;
        bool on;
        try { on = _host.Settings.Get(SettingsRepository.KeyPanmaeSlipWrite) == "1"; }
        catch (Exception ex) { _host.Log.Warn($"발주서 : 전표 넣기 설정 읽기 실패 {ex.Message}"); on = false; }
        _slips.Visible = on;
    }

    private Control BuildFillCard()
    {
        var card = new Card { Dock = DockStyle.Fill, Padding = new Padding(18, 10, 18, 8), Margin = new Padding(0, 0, 0, 12) };
        var t = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 6, RowCount = 2, Margin = new Padding(0) };
        t.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));       // 제목
        t.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));       // ① 재고 채우기
        t.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));       // ② 출고 채우기
        t.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));   // 빈 칸 (모두 지우기를 멀리 떼어 둠)
        t.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));       // 출고 지우기
        t.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));       // 모두 지우기
        t.RowStyles.Add(new RowStyle(SizeType.Absolute, 54));
        t.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        // 1줄 : 제목 + ① 재고 → ② 출고 (차례대로) ……… 오른쪽 끝에 모두 지우기
        // 2줄 : 색 설명 + 입력 방법 + 진행 (좁은 창에서도 버튼이 색 설명을 가리지 않게)
        // (입력 방법은 따로 한 줄이었으나 발주서 칸이 밀려 스크롤이 늘어 색 설명 줄로 옮김, 2026-12-15)
        t.Controls.Add(new Label { Text = "수량 채우기", AutoSize = true, Font = AppStyle.Section(), ForeColor = AppStyle.TextPrimary, Anchor = AnchorStyles.Left, Margin = new Padding(0, 0, 18, 0) }, 0, 0);
        var legend = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Dock = DockStyle.Left, Margin = new Padding(0), Padding = new Padding(0, 6, 8, 0) };
        legend.Controls.Add(Legend(AppStyle.AccentSoft, AppStyle.Accent, "재고"));
        legend.Controls.Add(Legend(AppStyle.CheckRedBg, AppStyle.Problem, "반품"));
        legend.Controls.Add(Legend(AppStyle.PineSoft, AppStyle.Pine, "출고"));
        legend.Controls.Add(Legend(AppStyle.AttnBadgeBg, CheckEdge, "재고 확인 필요"));
        // 입력 방법 (예전에는 화면 맨 아래 작은 글씨였음, UI 점검 2026-12-15)
        legend.Controls.Add(new Label
        {
            Text = "|   Enter → 아래 칸 (마지막 출고 → 메모 → 다음 매장)  ·  Tab → 다음 매장  ·  Delete / Backspace → 칸 비우기",
            AutoSize = true, Font = AppStyle.Font(10f), ForeColor = AppStyle.TextSecondary, Margin = new Padding(0, 1, 0, 0),
        });

        _stockFill.Height = AppStyle.BtnNormal; AppStyle.FitWidth(_stockFill, 48); _stockFill.Anchor = AnchorStyles.Left; _stockFill.Margin = new Padding(0, 0, 10, 0);
        _stockFill.Click += async (_, _) => await StockFillAsync();
        t.Controls.Add(_stockFill, 1, 0);
        _autoFill.Height = AppStyle.BtnNormal; AppStyle.FitWidth(_autoFill, 48); _autoFill.Anchor = AnchorStyles.Left; _autoFill.Margin = new Padding(0);
        _autoFill.Click += async (_, _) => await AutoFillAsync();
        t.Controls.Add(_autoFill, 2, 0);
        var tip = _barTip;
        SetTip(tip, _stockFill, "파트너포탈 기말재고를 가져와요 (조회만 해요). 가져온 뒤에도 고칠 수 있어요.");
        SetTip(tip, _autoFill, "목표재고(지난주 재고 + 출고를 다 팔림·남음에 따라 조정)에서 오늘 재고를 뺀 만큼 출고를 채워요. ① 재고를 먼저 적어 주세요.");
        // 출고 지우기 : 출고만 비움 (2026-12-16 사용자 요청, 재고·반품·메모는 남김)
        _clearOut.Height = AppStyle.BtnNormal; AppStyle.FitWidth(_clearOut, 40); _clearOut.Anchor = AnchorStyles.Right; _clearOut.Margin = new Padding(24, 0, 0, 0);
        _clearOut.Click += (_, _) => Ui.RunSafe(this, _host.Log, "발주서 출고 지우기", ClearOuts);
        SetTip(tip, _clearOut, "이 날짜 발주서의 출고만 비워요 (재고·반품·메모는 남아요). 누르면 먼저 물어봐요.");
        t.Controls.Add(_clearOut, 4, 0);
        // 모두 지우기 : 재고·반품·출고를 비움 (이 코스 / 이 날짜 모든 코스, 메모는 남김)
        _clear.Height = AppStyle.BtnNormal; AppStyle.FitWidth(_clear, 40); _clear.Anchor = AnchorStyles.Right; _clear.Margin = new Padding(10, 0, 0, 0);
        _clear.Click += (_, _) => Ui.RunSafe(this, _host.Log, "발주서 모두 지우기", ClearAll);
        SetTip(tip, _clear, "이 날짜 발주서에 적은 재고·반품·출고를 비워요 (메모는 남아요). 누르면 먼저 물어봐요.");
        t.Controls.Add(_clear, 5, 0);

        var line = new Panel { Dock = DockStyle.Fill, Margin = new Padding(0) };
        line.Paint += (_, e) => { using var p = new Pen(AppStyle.Divider); e.Graphics.DrawLine(p, 0, 2, line.Width, 2); };
        _progress.AutoSize = false;
        _progress.Dock = DockStyle.Fill;
        _progress.AutoEllipsis = true;
        line.Padding = new Padding(0, 4, 0, 0);
        _progress.TextAlign = ContentAlignment.MiddleRight;
        line.Controls.Add(_progress);   // Fill은 먼저 넣어야 색 설명 오른쪽 나머지를 차지함
        line.Controls.Add(legend);
        t.Controls.Add(line, 0, 1);
        t.SetColumnSpan(line, 6);

        card.Controls.Add(t);
        return card;
    }

    private static Control Legend(Color fill, Color edge, string text)
    {
        // 색 견본은 진한 테두리(2px)로 잘 보이게 (UI 점검 2026-12-15)
        var p = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0, 0, 18, 0) };
        var box = new Panel { Width = 16, Height = 16, Margin = new Padding(0, 3, 6, 0) };
        box.Paint += (_, e) =>
        {
            using var b = new SolidBrush(fill);
            using var pen = new Pen(edge, 2f);
            e.Graphics.FillRectangle(b, 0, 0, 16, 16);
            e.Graphics.DrawRectangle(pen, 1, 1, 14, 14);
        };
        p.Controls.Add(box);
        p.Controls.Add(new Label { Text = text, AutoSize = true, Font = AppStyle.Font(10f), ForeColor = AppStyle.TextPrimary, Margin = new Padding(0, 1, 0, 0) });
        return p;
    }

    private Control BuildSumCard()
    {
        var head = new TableLayoutPanel { Dock = DockStyle.Top, Height = 46, ColumnCount = 4, RowCount = 1, Margin = new Padding(0) };
        head.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        head.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        head.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        head.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        head.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        _sumToggle.Height = 38; AppStyle.FitWidth(_sumToggle, 40); _sumToggle.Anchor = AnchorStyles.Left; _sumToggle.Margin = new Padding(0);
        _sumToggle.Click += (_, _) => SetSumOpen(!_sumGrid.Visible);
        head.Controls.Add(_sumToggle, 0, 0);
        head.Controls.Add(_sumHead, 1, 0);
        foreach (var (b, all) in new[] { (_scopeCourse, false), (_scopeAll, true) })
        {
            b.Height = 36; AppStyle.FitWidth(b, 40); b.Anchor = AnchorStyles.Right; b.Margin = new Padding(6, 0, 0, 0);
            b.Click += (_, _) => { _sumAll = all; UpdateTotals(); };
        }
        _scopeAll.Text = $"고른 코스 모두 ({_courses.Count}개)";
        AppStyle.FitWidth(_scopeAll, 40);
        head.Controls.Add(_scopeCourse, 2, 0);
        head.Controls.Add(_scopeAll, 3, 0);
        if (_courses.Count <= 1) { _scopeCourse.Visible = false; _scopeAll.Visible = false; }

        AppStyle.StyleGrid(_sumGrid);
        _sumGrid.ReadOnly = true;
        _sumGrid.ShowCellToolTips = false;   // 표 기본 풍선 글이 안 사라지는 일이 많아 끔 (2026-12-16 사용자 요청)
        _sumGrid.AllowUserToAddRows = false;
        _sumGrid.AllowUserToDeleteRows = false;
        _sumGrid.AllowUserToResizeRows = false;
        _sumGrid.RowHeadersVisible = false;
        _sumGrid.ScrollBars = ScrollBars.Horizontal;
        _sumGrid.SelectionMode = DataGridViewSelectionMode.CellSelect;
        _sumGrid.DefaultCellStyle.SelectionBackColor = _sumGrid.DefaultCellStyle.BackColor;
        _sumGrid.DefaultCellStyle.SelectionForeColor = AppStyle.TextPrimary;
        _sumGrid.Dock = DockStyle.Fill;
        _sumGrid.Visible = false;
        _sumGrid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "", Width = 80, SortMode = DataGridViewColumnSortMode.NotSortable, DefaultCellStyle = { Font = AppStyle.Font(10f, true) } });
        foreach (var n in ItemNames)
            _sumGrid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = n, MinimumWidth = 70, AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill, SortMode = DataGridViewColumnSortMode.NotSortable, DefaultCellStyle = { Alignment = DataGridViewContentAlignment.MiddleRight } });
        _sumGrid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "합계", Width = 80, SortMode = DataGridViewColumnSortMode.NotSortable, DefaultCellStyle = { Alignment = DataGridViewContentAlignment.MiddleRight, Font = AppStyle.Font(10.5f, true), BackColor = Color.FromArgb(0xF7, 0xF8, 0xF9) } });
        foreach (var label in new[] { "재고", "반품", "출고" }) _sumGrid.Rows.Add(label);
        _sumGrid.Rows[1].DefaultCellStyle.ForeColor = AppStyle.CheckRedText;            // 반품
        _sumGrid.Rows[2].DefaultCellStyle.ForeColor = AppStyle.SidebarSelectedText;     // 출고

        _sumCard.Controls.Add(_sumGrid);
        _sumCard.Controls.Add(head);
        return _sumCard;
    }

    /// <summary>품목별 합계 표를 펴거나 접는다(기본은 접힘 — 발주서 칸을 넓게 보려고).</summary>
    private void SetSumOpen(bool open)
    {
        _sumGrid.Visible = open;
        _sumToggle.Text = open ? "▾  품목별 합계 접기" : "▸  품목별 합계 펼쳐 보기";
        AppStyle.FitWidth(_sumToggle, 40);
        _root.RowStyles[3].Height = open ? 64 + 40 + 3 * 34 + 24 : 64;
        if (open) UpdateTotals();
    }

    private void ShowCourse(int index)
    {
        CommitEdits();
        _current = index;
        var c = Course;
        int pages = Math.Max(1, (c.StoreIds.Count + OrderSheetLayout.StoresPerPage - 1) / OrderSheetLayout.StoresPerPage);
        var sheet = _catalog.BuildSheet(c, _date, _allItems);
        _title.Text = $"{sheet.Title} 발주서";
        int extraCount = c.StoreIds.Count(IsExtra);
        _sub.Text = $"{sheet.DateText} · 매장 {c.StoreIds.Count}곳{(extraCount > 0 ? $" (긴급 {extraCount}곳)" : "")} · 품목 {_items.Count}개 · A4 {pages}쪽";

        _blocks.SuspendLayout();
        foreach (var b in _storeBlocks) b.Dispose();
        _storeBlocks.Clear();
        _blocks.Controls.Clear();
        for (int i = 0; i < c.StoreIds.Count; i++)
        {
            long id = c.StoreIds[i];
            bool isExtra = IsExtra(id);
            StoreBlock? block = null;
            block = new StoreBlock(this, id, i + 1, _catalog.DisplayName(id), _catalog.Contact(id), ItemNames,
                                       isExtra ? () => Ui.RunSafe(this, _host.Log, "긴급 매장 빼기", () => RemoveExtraStore(id)) : null,
                                       isExtra ? step => Ui.RunSafe(this, _host.Log, "긴급 매장 옮기기", () => MoveExtraStore(id, step)) : null,
                                       () => EditContact(id, block!), _catalog.HasCustomContact(id));
            _storeBlocks.Add(block);
            _blocks.Controls.Add(block);
        }
        _blocks.ResumeLayout();
        LayoutBlocks();
        Refill();
        UpdateCourseButtons();
        _scroll.AutoScrollPosition = Point.Empty;
    }

    private bool IsExtra(long storeId) =>
        _extras.TryGetValue(Course.DriverId, out var list) && list.Any(e => e.StoreId == storeId);

    /// <summary>발주서 순서(full)가 바뀐 뒤 긴급 매장 자리를 다시 저장하고 화면을 다시 그린다.</summary>
    private void SaveExtraOrder(List<long> full, ICollection<long> extraIds)
    {
        var c = Course;
        var positions = OrderExtra.Positions(full, extraIds);
        _repo.SetExtraOrder(_date, c.DriverId, positions);
        _extras[c.DriverId] = positions;
        _courses[_current] = c with { StoreIds = full };
    }

    private HashSet<long> ExtraIds => _extras.TryGetValue(Course.DriverId, out var l) ? l.Select(e => e.StoreId).ToHashSet() : [];

    /// <summary>긴급 매장을 한 칸 앞(−1)·뒤(+1)로 옮긴다 (2026-12-16 사용자 요청). 코스 매장 사이 어디든 갈 수 있다.</summary>
    private void MoveExtraStore(long storeId, int step)
    {
        CommitEdits();
        var full = OrderExtra.Move(Course.StoreIds, storeId, step);
        if (full.SequenceEqual(Course.StoreIds)) return;
        SaveExtraOrder(full, ExtraIds);
        _host.Log.Info($"긴급 매장 옮기기: {_date:yyyy-MM-dd} {CourseLabel} {_catalog.DisplayName(storeId)} → {full.IndexOf(storeId) + 1}번째");
        int y = _scroll.AutoScrollPosition.Y;
        ShowCourse(_current);
        _scroll.AutoScrollPosition = new Point(0, -y);   // 옮긴 매장을 계속 보도록 화면 위치를 그대로
        MarkSaved();
    }

    /// <summary>
    /// 긴급 매장 더하기 (2026-12-16 사용자 요청) : 코스에 없는 매장을 이 날짜 이 코스 발주서에만 맨 뒤로 더한다.
    /// 코스는 바꾸지 않는다. 더한 매장은 재고·출고 채우기, 인쇄·엑셀, 전표 넣기에 다른 매장처럼 들어간다.
    /// </summary>
    private void AddExtraStores()
    {
        CommitEdits();
        using var f = new ExtraStoreForm(_catalog, Course, _date, _courses);
        if (f.ShowDialog(this) != DialogResult.OK || f.Selected.Count == 0) return;
        var c = Course;
        var full = c.StoreIds.ToList();
        int at = f.AfterId switch { null => full.Count, 0 => 0, long a => full.IndexOf(a) + 1 };
        if (at <= 0 && f.AfterId is not 0) at = full.Count;
        var added = f.Selected.Where(id => !full.Contains(id)).ToList();
        full.InsertRange(at, added);
        var ids = ExtraIds; ids.UnionWith(added);
        foreach (var id in added) _repo.AddExtraStore(_date, c.DriverId, id);
        SaveExtraOrder(full, ids);
        _host.Log.Info($"긴급 매장 더하기: {_date:yyyy-MM-dd} {CourseLabel} ← {string.Join(", ", added.Select(_catalog.DisplayName))} ({at + 1}번째부터)");
        ShowCourse(_current);
        MarkSaved();
        // 더한 매장이 보이게
        if (added.Count > 0 && at < _storeBlocks.Count) _scroll.ScrollControlIntoView(_storeBlocks[at]);
    }

    /// <summary>더한 매장을 이 날짜 발주서에서 뺀다. 그 매장에 적은 숫자·메모도 지운다(먼저 물어봄).</summary>
    private void RemoveExtraStore(long storeId)
    {
        CommitEdits();
        var name = _catalog.DisplayName(storeId);
        var e = Entry;
        bool hasData = e.Cells.Keys.Any(k => k.StoreId == storeId) || e.Memo(storeId).Length > 0;
        var msg = $"'{name}'을(를) {_date:M월 d일} {CourseLabel}요일 발주서에서 뺄까요?" +
                  (hasData ? "\n이 매장에 적은 재고·반품·출고·메모도 지워져요. 되돌릴 수 없어요." : "");
        if (!Ui.ConfirmDanger(this, "긴급 매장 빼기", msg, "빼기")) return;
        var c = Course;
        _repo.RemoveExtraStore(_date, c.DriverId, storeId);
        var ids = ExtraIds; ids.Remove(storeId);
        SaveExtraOrder(c.StoreIds.Where(id => id != storeId).ToList(), ids);   // 이 매장 뒤에 붙어 있던 긴급 매장 자리도 맞춤
        _entries[c.DriverId] = _repo.Get(_date, c.DriverId);
        _host.Log.Info($"긴급 매장 빼기: {_date:yyyy-MM-dd} {CourseLabel} → {name}");
        ShowCourse(_current);
        MarkSaved();
    }

    /// <summary>매장 칸을 한 줄에 6곳씩, 화면 너비에 맞춰 늘린다(종이 발주서와 같은 배치).</summary>
    private void LayoutBlocks()
    {
        int avail = _scroll.ClientSize.Width - SystemInformation.VerticalScrollBarWidth - 2;
        int w = Math.Max(210, avail / BlocksPerRow);
        _blocks.MaximumSize = new Size(w * BlocksPerRow + 1, 0);
        _blocks.SuspendLayout();
        foreach (var b in _storeBlocks) b.Width = w;
        _blocks.ResumeLayout();
    }

    /// <summary>저장된 값으로 모든 칸을 다시 채운다.</summary>
    private void Refill()
    {
        _filling = true;
        try { foreach (var b in _storeBlocks) b.Fill(Entry); }
        finally { _filling = false; }
        UpdateProgress();
        UpdateTotals();
    }

    private void UpdateCourseButtons()
    {
        for (int i = 0; i < _courses.Count; i++)
        {
            var c = _courses[i];
            var e = _entries[c.DriverId];
            var b = (AntdUI.Button)_courseBar.Controls[i];
            b.Text = $"{c.Driver} · {DayText.Short(c.Day)}요일   재고 {c.StoreIds.Count(e.HasStock)}/{c.StoreIds.Count}";
            AppStyle.SetToggle(b, i == _current);
            AppStyle.FitWidth(b, 40);
        }
    }

    private void UpdateProgress()
    {
        var c = Course;
        var e = Entry;
        int n = c.StoreIds.Count;
        _progress.Text = $"재고 {c.StoreIds.Count(e.HasStock)} / {n}곳   ·   출고 {c.StoreIds.Count(e.HasOut)} / {n}곳   ·   반품 있음 {c.StoreIds.Count(e.HasReturn)}곳";
        foreach (var b in _storeBlocks) b.UpdateChip(e);
        if (_courses.Count > 1) UpdateCourseButtons();
    }

    private void UpdateTotals()
    {
        var names = ItemNames;
        IReadOnlyList<CourseEntry> courses = _sumAll ? _courses : new[] { Course };
        var outs = new int[names.Count]; var rets = new int[names.Count]; var stocks = new int[names.Count];
        foreach (var c in courses)
        {
            var e = _entries[c.DriverId];
            foreach (var id in c.StoreIds)
                for (int i = 0; i < names.Count; i++)
                {
                    var cell = e.Get(id, names[i]);
                    outs[i] += cell.Out ?? 0; rets[i] += cell.Return ?? 0; stocks[i] += cell.Stock ?? 0;
                }
        }
        _sumHead.Text = $"재고 {stocks.Sum()} · 반품 {rets.Sum()} · 출고 {outs.Sum()}" +
                        (_sumAll ? $"   (고른 코스 {_courses.Count}개 합계)" : _courses.Count > 1 ? "   (이 코스 합계)" : "");
        AppStyle.SetToggle(_scopeCourse, !_sumAll);
        AppStyle.SetToggle(_scopeAll, _sumAll);
        if (!_sumGrid.Visible) return;
        foreach (var (row, vals) in new[] { (0, stocks), (1, rets), (2, outs) })
        {
            for (int i = 0; i < names.Count; i++) _sumGrid.Rows[row].Cells[i + 1].Value = vals[i] == 0 ? "·" : vals[i].ToString();
            _sumGrid.Rows[row].Cells[names.Count + 1].Value = vals.Sum().ToString();
        }
    }

    // ------------------------------------------------------------------ 저장

    /// <summary>칸 하나를 고쳤을 때 (StoreBlock이 부름). 바로 저장한다.</summary>
    private void OnCellEdited(long storeId, string item, OrderEntryCell cell)
    {
        if (_filling) return;
        var before = Entry.Get(storeId, item);
        // 노란 칸(재고 음수 → 0)의 재고를 사람이 다른 값으로 고치면 노란 표시를 뗀다
        // (그 줄은 StoreBlock이 저장 뒤 다시 그림)
        bool unmarked = before.Stock != cell.Stock && _stockCheck.TryGetValue(Course.DriverId, out var set) && set.Remove((storeId, item));
        Entry.Set(storeId, item, cell);
        _repo.SaveCell(_date, Course.DriverId, storeId, item, cell);
        var diff = CellDiff(before, cell);
        if (diff.Length > 0)
            _host.Log.Info($"발주서 칸 고침(직접): {_date:yyyy-MM-dd} {CourseLabel} {_catalog.DisplayName(storeId)}({storeId}) {item} {diff}" +
                           (unmarked ? " · 재고 확인 노란 표시 뗌" : ""));
        MarkSaved();
    }

    private string CourseLabel => DayText.CourseName(Course.Driver, Course.Day);

    /// <summary>로그용 : 바뀐 칸만 "재고 3→5, 출고 빈칸→7" 모양으로.</summary>
    private static string CellDiff(OrderEntryCell a, OrderEntryCell b)
    {
        static string Q(int? v) => v?.ToString() ?? "빈칸";
        var parts = new List<string>();
        if (a.Stock != b.Stock) parts.Add($"재고 {Q(a.Stock)}→{Q(b.Stock)}");
        if (a.Out != b.Out) parts.Add($"출고 {Q(a.Out)}→{Q(b.Out)}");
        if (a.Return != b.Return) parts.Add($"반품 {Q(a.Return)}→{Q(b.Return)}");
        return string.Join(", ", parts);
    }

    private void OnMemoEdited(long storeId, string memo)
    {
        if (_filling) return;
        if (Entry.Memo(storeId) == memo.Trim()) return;
        if (string.IsNullOrWhiteSpace(memo)) Entry.Memos.Remove(storeId); else Entry.Memos[storeId] = memo.Trim();
        _repo.SaveMemo(_date, Course.DriverId, storeId, memo);
        _host.Log.Info($"발주서 매장 메모 {(string.IsNullOrWhiteSpace(memo) ? "지움" : $"고침({memo.Trim().Length}자)")}: {_date:yyyy-MM-dd} {CourseLabel} {_catalog.DisplayName(storeId)}({storeId})");
        MarkSaved();
    }

    private void MarkSaved()
    {
        _saved.Text = $"✓ 저장됨 {DateTime.Now:HH:mm}  · 입력하면 바로 저장돼요";
        UpdateProgress();
        UpdateTotals();
    }

    private void CommitEdits()
    {
        foreach (var b in _storeBlocks) b.Commit();
    }

    // ------------------------------------------------------------------ 출고 자동 채우기

    private async Task AutoFillAsync()
    {
        CommitEdits();
        var c = Course;
        var linked = _items.Where(i => i.PanItemId is not null).ToList();
        if (linked.Count == 0)
        {
            _host.Log.Warn($"발주서 출고 채우기 안 함: {_date:yyyy-MM-dd} {CourseLabel} 판매박사 상품과 연결된 품목 없음");
            Ui.Warn(this, "판매박사 품목과 연결된 발주서 품목이 없어 채울 수 없어요.\n[발주서 품목] 탭에서 [판매박사 상품으로 만들기]로 만들면 연결돼요.");
            return;
        }
        // 코스 매장 : 지난 같은 요일 배송일 (목표재고 방식, 2026-12-16)
        var extras = c.StoreIds.Where(IsExtra).ToList();
        var recent = OrderFill.RecentSameWeekdaySlips(_catalog.Source.Slips, c.StoreIds.Where(id => !IsExtra(id)), _date, 1);
        // 긴급 매장 : 이 날 요일이 아니라 원래 코스 요일의 지난주·지지난주 배송 (2026-12-16 사용자 요청). 계산은 같음
        var homeDays = OrderFill.HomeDays(new CourseRepository(_host.Db).GetAllCourses());
        foreach (var (id, days) in OrderFill.RecentHomeWeekdaySlips(_catalog.Source.Slips, extras, _date, homeDays)) recent[id] = days;
        string HomeText(long id) => homeDays.TryGetValue(id, out var d) && d.Count > 0
            ? string.Join("·", DayText.Week.Where(d.Contains).Select(DayText.Short)) + "요일" : "코스 없음";
        _host.Log.Info($"===== 발주서 출고 채우기: {_date:yyyy-MM-dd} {CourseLabel} 매장 {c.StoreIds.Count}곳(긴급 {extras.Count}곳), 연결 품목 {linked.Count}개, 기준 전표 있는 매장 {recent.Count}곳 =====");
        // 판매박사 서버 접속 (접속하지 못하면 비상 방법을 묻는다, requirement 5.3)
        _autoFill.Enabled = false;
        var options = await PanmaeGate.AcquireAsync(_host, this, "발주서 출고 채우기");
        _autoFill.Enabled = true;
        if (options is null) return;

        // 진행·결과는 재고 채우기와 같은 모양의 창에 (2026-12-13 사용자 요청)
        async Task<FillReport> Work(IProgress<StockFillStep> step)
        {
            try
            {
                step.Report(new StockFillStep("판매박사 전표에서 지난 배송 수량 읽는 중...", 0, 0));
                var all = recent.Values.SelectMany(v => v).SelectMany(d => d.Slips).ToList();
                var qty = await Task.Run(() => new CourseSourceReader(options, _host.Log).ReadSlipQuantities(all));
                step.Report(new StockFillStep("지난주 재고 읽는 중...", 0, 0));
                var past = _repo.GetCells(recent.SelectMany(kv => kv.Value.Select(d => (d.Date, kv.Key))));
                var rule = OrderFill.ReadTargetRule(_host.Settings);
                string ruleText = RuleText(rule);

                int? Delivered(List<long> nos, long panItemId)
                {
                    decimal sum = nos.Sum(n => qty.TryGetValue(n, out var m) ? m.GetValueOrDefault(panItemId) : 0m);
                    return (int)Math.Round(sum, MidpointRounding.AwayFromZero);
                }

                int filled = 0, kept = 0, done = 0;
                var basisCount = new Dictionary<OutBasis, int>();
                var changes = new List<(long, string, OrderEntryCell)>();
                foreach (var id in c.StoreIds)
                {
                    step.Report(new StockFillStep($"출고 계산 중  {done + 1} / {c.StoreIds.Count}  ·  {_catalog.DisplayName(id)}", done, c.StoreIds.Count));
                    done++;
                    if (!recent.TryGetValue(id, out var days)) continue;
                    var last = days[0];
                    var storeLog = new List<string>();
                    foreach (var it in linked)
                    {
                        var cur = Entry.Get(id, it.Name);
                        if (cur.Out is not null && !cur.OutAuto) { kept++; storeLog.Add($"{it.Name} {cur.Out}(직접)"); continue; }   // 사람이 적은 출고는 그대로 둔다
                        var h = new OutHistory(Delivered(last.Slips, it.PanItemId!.Value), past.GetValueOrDefault((last.Date, id, it.Name))?.Stock);
                        var est = OrderFill.EstimateOut(cur.Stock, cur.Return, h, rule);
                        if (est.Basis != OutBasis.None)
                        {
                            basisCount[est.Basis] = basisCount.GetValueOrDefault(est.Basis) + 1;
                            storeLog.Add($"{it.Name} 목표 {(h.Stock1 ?? 0) + h.Out1}→{est.Target}({BasisText(est.Basis)}) 출고 {est.Qty?.ToString() ?? "-"}");
                        }
                        var next = cur with { Out = est.Qty, OutAuto = est.Qty is not null };
                        if (est.Qty is not null) filled++;
                        if (next == cur) continue;
                        Entry.Set(id, it.Name, next);
                        changes.Add((id, it.Name, next));
                    }
                    _host.Log.Info($"  출고 {_catalog.DisplayName(id)}({id}) 기준 {last.Date:M/d}" + (IsExtra(id) ? $"(긴급, 원래 {HomeText(id)})" : "") + ": " +
                                   (storeLog.Count == 0 ? "채운 칸 없음" : string.Join(", ", storeLog)));
                }
                step.Report(new StockFillStep("출고 칸에 넣는 중...", c.StoreIds.Count, c.StoreIds.Count));
                _repo.SaveCells(_date, c.DriverId, changes);
                Refill();
                MarkSaved();

                var noSlip = c.StoreIds.Where(id => !recent.ContainsKey(id)).ToList();
                var unlinked = _items.Where(i => i.PanItemId is null).ToList();
                int raise = basisCount.GetValueOrDefault(OutBasis.Raise), lower = basisCount.GetValueOrDefault(OutBasis.Lower),
                    keep = basisCount.GetValueOrDefault(OutBasis.Keep);
                _host.Log.Info($"발주서 출고 채우기: {_date:yyyy-MM-dd} {c.Driver} 채움 {filled}, 목표 올림 {raise}·그대로 {keep}·내림 {lower}, 직접 적은 칸 {kept}, 전표 없음 {noSlip.Count}곳, {ruleText}");
                if (noSlip.Count > 0) _host.Log.Info($"  같은 요일 지난 배송 없음: {string.Join(", ", noSlip.Select(id => $"{_catalog.DisplayName(id)}({id})"))}");
                if (unlinked.Count > 0) _host.Log.Info($"  판매박사 상품 연결 안 된 품목: {string.Join(", ", unlinked.Select(i => i.Name))}");

                var issues = new List<FillIssue>();
                foreach (var id in noSlip)
                    issues.Add(IsExtra(id)
                        ? new("지난 배송 없음", _catalog.DisplayName(id) + " [긴급]", "(전체)",
                              homeDays.ContainsKey(id) ? $"원래 코스({HomeText(id)})의 지난주·지지난주 배송 전표가 없어요" : "코스에 없는 매장이고 최근 2주 배송 전표가 없어요",
                              "출고를 직접 적어 주세요", FillTone.Attn, 1)
                        : new("지난 배송 없음", _catalog.DisplayName(id), "(전체)",
                              $"최근 {CourseSourceReader.DefaultWeeks}주 안에 같은 요일 배송 전표가 없어요", "출고를 직접 적어 주세요", FillTone.Attn, 1));
                foreach (var it in unlinked)
                    issues.Add(new("못 채운 품목", "(모든 매장)", it.Name, "판매박사 상품과 연결되지 않았어요",
                        "[발주서 품목] 탭에서 판매박사 상품을 연결해 주세요", FillTone.Muted, 2));

                var sub = $"매장 {c.StoreIds.Count}곳 · 출고 = 목표재고 − 오늘 재고 · 목표재고 = 지난주 재고 + 지난주 출고" +
                          $"\n{ruleText}. 재고·반품 빈칸은 0으로 계산했어요.";
                if (options.Emergency) sub += $"\n⚠ 비상 : 이 PC 판매박사 자료({options.DataTime:M월 d일 HH:mm} 기준)로 계산했어요.";
                return new FillReport(filled > 0 ? "✓ 출고를 채웠어요" : "채운 출고 칸이 없어요", true, sub,
                [
                    new("채운 칸", filled, FillTone.Accent),
                    new("목표를 바꾼 칸", raise + lower, FillTone.Normal, $"올림 {raise} · 내림 {lower}"),
                    new("그대로 둠", kept, FillTone.Normal, "직접 적은 칸"),
                ], issues);
            }
            catch (PanmaeReadException ex)
            {
                _host.Log.Warn($"발주서 출고 채우기 실패: {ex.Message}");
                throw;
            }
            catch (Exception ex)
            {
                _host.Log.Error("발주서 출고 채우기", ex);
                throw new InvalidOperationException("출고를 채우는 중 문제가 생겼어요.\n잠시 뒤 다시 해 보세요. 계속되면 개발자에게 알려 주세요 (문제 기록에 남겨 두었어요).", ex);
            }
        }

        _stockFill.Enabled = false;
        _autoFill.Enabled = false;
        try
        {
            using var dlg = new FillForm(new FillTexts("출고 채우기", "출고를 계산하는 중이에요",
                "판매박사 전표와 적어 둔 재고로 계산해요. 판매박사 자료는 읽기만 해요.", "출고를 채우지 못했어요"), Work);
            dlg.ShowDialog(FindForm());
        }
        finally
        {
            _stockFill.Enabled = true;
            _autoFill.Enabled = true;
        }
    }

    /// <summary>안내용 목표 조정 규칙 글.</summary>
    private static string RuleText(TargetRule r) =>
        $"다 팔렸으면 목표 +{r.RaisePercent}%(적어도 1개), 지난주 목표의 {r.LeftPercent}%보다 많이 남으면 넘은 만큼 목표를 줄였어요" +
        (r.MinTarget > 0 ? $", 최소 목표재고 {r.MinTarget}" : "");

    /// <summary>로그용 짧은 목표 조정 글.</summary>
    private static string BasisText(OutBasis b) => b switch
    {
        OutBasis.Raise => "올림",
        OutBasis.Lower => "내림",
        OutBasis.Keep => "그대로",
        _ => "-",
    };

    // ------------------------------------------------------------------ 재고 자동 채우기 (파트너포탈)

    /// <summary>
    /// 이 코스 매장마다 파트너포탈 직납 재고 현황(이번 달, 수량)을 조회만 해서 기말재고를 재고 칸에 넣는다.
    /// 발주서 품목 → 판매박사 상품 → 판매박사 품목코드(바코드) → 포탈 상품코드로 짝짓는다. 사람이 적은 재고는 덮어쓰지 않는다.
    /// </summary>
    private async Task StockFillAsync()
    {
        CommitEdits();
        var c = Course;
        var barcodeRepo = new ProductBarcodeRepository(_host.Db);
        IReadOnlyDictionary<long, string> barcodes;
        var options = await PanmaeGate.AcquireAsync(_host, this, "발주서 재고 채우기 (판매박사 품목코드 읽기)");
        if (options is null) return;
        try
        {
            barcodes = await Task.Run(() => _host.ReadPanBarcodes(options));   // 바코드 = 판매박사 품목코드 (2026-12-12 변경)
        }
        catch (PanmaeReadException ex)
        {
            _host.Log.Warn($"재고 채우기: {_date:yyyy-MM-dd} {CourseLabel} 판매박사 품목코드(바코드) 읽기 실패 - {ex.Message.Replace('\n', ' ')}");
            Ui.Warn(this, ex.Message);
            return;
        }
        var (portalItems, _) = barcodeRepo.GetPortalItems();
        if (!_items.Any(i => i.PanItemId is { } id && barcodes.ContainsKey(id)))
        {
            _host.Log.Warn($"재고 채우기 안 함: {_date:yyyy-MM-dd} {CourseLabel} 발주서 품목에 세븐 바코드 없음 (판매박사 품목코드 {barcodes.Count}개 읽음)");
            Ui.Warn(this, "발주서 품목에 세븐 바코드가 하나도 없어 재고를 채울 수 없어요.\n" +
                          "[발주서 품목]에서 판매박사 품목을 연결하고, 판매박사 상품의 품목코드 칸에 세븐 바코드를 넣어 주세요.");
            return;
        }
        var stores = c.StoreIds.Select(id => (Id: id, Store: _catalog.Store(id))).ToList();
        var targets = stores.Where(s => s.Store is { IsSeven: true, Code.Length: > 0 }).ToList();   // 파트너포탈은 세븐 매장만 (개인편의점 제외, 2026-12-15)
        if (targets.Count == 0)
        {
            _host.Log.Warn($"재고 채우기 안 함: {_date:yyyy-MM-dd} {CourseLabel} 세븐 점포코드 있는 세븐 매장 없음");
            Ui.Warn(this, "이 코스에 파트너포탈 재고를 조회할 세븐 매장이 없어요.\n개인편의점은 파트너포탈 재고가 없어 재고를 직접 적어 주세요.");
            return;
        }

        var today = DateOnly.FromDateTime(DateTime.Today);
        _host.Log.Info($"===== 발주서 재고 채우기 (파트너포탈 조회만): {_date:yyyy-MM-dd} {c.Driver} 매장 {targets.Count}곳, 재고 {today:yyyy-MM} =====");

        // 진행·결과는 화면 가운데 창에 (끝날 때까지 닫히지 않음)
        async Task<StockFillSummary> Work(IProgress<StockFillStep> step)
        {
            try
            {
                var failed = new List<string>();
                // 로그인은 앱 전체가 함께 쓰는 세션(PortalSession) : 화면에 들어올 때 미리 해 두었으면 그대로 씀
                var (stocks, refreshed) = await Task.Run(() => _host.Portal.UseAsync<(Dictionary<long, StockList>, List<WarhItem>?)>(async client =>
                {
                    lock (failed) failed.Clear();   // 로그인이 끊겨 처음부터 다시 할 때
                    // 바코드는 있는데 받아 둔 포탈 상품 목록에 없으면 목록을 새로 받는다(상품코드를 알려고, 조회만)
                    List<WarhItem>? fresh = null;
                    bool needList = _items.Any(i => i.PanItemId is { } id && barcodes.TryGetValue(id, out var b) && !portalItems.ContainsKey(b));
                    if (needList)
                    {
                        step.Report(new StockFillStep("포탈 상품 목록 받는 중...", 0, 0));
                        var first = targets[0].Store!;
                        var list = await client.Api.RetrieveAsync(WarhQuery.ForDate(first.Code, first.Name, today, today));
                        if (list.Items.Count > 0) fresh = list.Items.ToList();
                    }
                    var result = new Dictionary<long, StockList>();
                    int n = 0;
                    foreach (var (id, st) in targets)
                    {
                        step.Report(new StockFillStep($"재고 받는 중  {n + 1} / {targets.Count}  ·  {_catalog.DisplayName(id)}", n, targets.Count));
                        n++;
                        try
                        {
                            result[id] = await client.Stock.RetrieveAsync(StockQuery.ForToday(st!.Code, st.Name, today));
                            _host.Log.Info($"재고 조회: {st.Code} {st.Name} {result[id].Items.Count}행");
                        }
                        catch (SevenDataException ex) when (ex is not SevenSessionExpiredException)
                        {
                            // 한 매장이 안 되면 그 매장만 빼고 계속 (로그인이 끊긴 경우는 세션이 다시 로그인해 처음부터 다시 함)
                            _host.Log.Warn($"재고 조회 실패: {st!.Code} {st.Name} {ex.Message.Replace('\n', ' ')}");
                            lock (failed) failed.Add(_catalog.DisplayName(id));
                        }
                    }
                    step.Report(new StockFillStep("재고 칸에 넣는 중...", targets.Count, targets.Count));
                    return (result, fresh);
                }, new Progress<string>(s => step.Report(new StockFillStep($"파트너포탈 · {s}...", 0, 0)))));

                if (refreshed is not null)
                {
                    barcodeRepo.SavePortalItems(refreshed);
                    (portalItems, _) = barcodeRepo.GetPortalItems();
                    _host.Log.Info($"포탈 상품 목록 새로 받음: {refreshed.Count}개");
                }
                // 같은 포탈 상품을 쓰는 품목(예 : 감귤·한라봉)은 최근 8주 판매박사에서 팔린 품목에 재고를 준다
                var sold = _catalog.Source.Items.Where(i => i.LineCount > 0).Select(i => i.Id).ToHashSet();
                var links = OrderStockFill.Link(_items, barcodes, portalItems, sold.Contains);
                var fill = OrderStockFill.Fill(Entry, c.StoreIds, links, stocks);
                foreach (var (id, item, cell) in fill.Changes) Entry.Set(id, item, cell);
                _repo.SaveCells(_date, c.DriverId, fill.Changes);
                // 계산 재고가 음수라 0으로 채운 칸(값이 이상해 비운 칸 포함)은 노랗게 : 조회한 매장은 이번 결과로 바꿈
                var check = _stockCheck.TryGetValue(c.DriverId, out var prev) ? prev : _stockCheck[c.DriverId] = [];
                check.RemoveWhere(k => stocks.ContainsKey(k.Store));
                foreach (var o in fill.Odd) check.Add((o.StoreId, o.Item));
                Refill();
                MarkSaved();

                var noCode = stores.Where(s => s.Store is not { Code.Length: > 0 } && s.Store?.IsPersonal != true).Select(s => _catalog.DisplayName(s.Id)).ToList();
                var personal = stores.Where(s => s.Store?.IsPersonal == true).Select(s => _catalog.DisplayName(s.Id)).ToList();
                var skipped = links.Where(l => l.ItemCode is null).ToList();
                _host.Log.Info($"발주서 재고 채우기: {_date:yyyy-MM-dd} {c.Driver} 채움 {fill.Filled}(0 {fill.Zero}), 그대로 {fill.Kept}, 음수 {fill.Odd.Count}, 기초 음수→0 {fill.BasicZeroed.Count}, " +
                               $"조회 실패 {failed.Count}곳, 점포코드 없음 {noCode.Count}곳, 못 채운 품목 {skipped.Count}개");
                _host.Log.Info($"  품목 짝(포탈 상품): {string.Join(", ", links.Where(l => l.ItemCode is not null).Select(l => $"{l.ItemName}={l.ItemCode}"))}");
                foreach (var g in fill.Changes.GroupBy(x => x.StoreId))
                    _host.Log.Info($"  재고 {_catalog.DisplayName(g.Key)}({g.Key}): {string.Join(", ", g.Select(x => $"{x.Item} {x.Cell.Stock?.ToString() ?? "빈칸"}"))}");
                if (fill.Odd.Count > 0)
                    _host.Log.Warn($"  재고 확인 필요(노란 칸, 음수는 0으로·이상한 값은 비움): {string.Join(", ", fill.Odd.Select(o => $"{_catalog.DisplayName(o.StoreId)} {o.Item} {o.Value:0.##}"))}");
                if (fill.BasicZeroed.Count > 0)
                    _host.Log.Info($"  지난달 기초재고 음수 → 0으로 봄: {string.Join(", ", fill.BasicZeroed.Select(o => $"{_catalog.DisplayName(o.StoreId)} {o.Item} {o.Basic:0.##}"))}");
                if (failed.Count > 0) _host.Log.Warn($"  재고 조회 실패 매장: {string.Join(", ", failed)}");
                if (noCode.Count > 0) _host.Log.Info($"  세븐 점포코드 없는 매장: {string.Join(", ", noCode)}");
                if (personal.Count > 0) _host.Log.Info($"  개인편의점(포탈 재고 없음): {string.Join(", ", personal)}");
                if (skipped.Count > 0) _host.Log.Info($"  못 채운 품목: {string.Join(", ", skipped.Select(l => $"{l.ItemName}({l.Reason})"))}");
                return new StockFillSummary(stocks.Count, fill.Filled, fill.Zero, fill.Kept,
                    fill.Odd.Select(o => (_catalog.DisplayName(o.StoreId), o.Item, o.Value)).ToList(),
                    failed, noCode, skipped.Select(l => (l.ItemName, l.Reason ?? "")).ToList(),
                    fill.BasicZeroed.Select(o => (_catalog.DisplayName(o.StoreId), o.Item, o.Basic)).ToList(), personal);
            }
            catch (SevenDataException ex)
            {
                _host.Log.Warn($"발주서 재고 채우기 실패: {ex.Message.Replace('\n', ' ')}");
                throw;
            }
            catch (Exception ex)
            {
                _host.Log.Error("발주서 재고 채우기", ex);
                throw new InvalidOperationException("파트너포탈 재고를 가져오는 중 문제가 생겼어요.\n잠시 뒤 다시 해 보세요. 계속되면 개발자에게 알려 주세요 (문제 기록에 남겨 두었어요).", ex);
            }
        }

        _stockFill.Enabled = false;
        _autoFill.Enabled = false;
        try
        {
            using var dlg = new FillForm(StockFillReport.Texts, async p => StockFillReport.From(await Work(p)));
            dlg.ShowDialog(FindForm());
        }
        finally
        {
            _stockFill.Enabled = true;
            _autoFill.Enabled = true;
        }
    }

    // ------------------------------------------------------------------ 모두 지우기

    /// <summary>
    /// 이 날짜 발주서의 재고·반품·출고를 비운다 (2026-12-13 사용자 요청). 이 코스만 / 이 날짜 모든 코스(이 화면에서 고르지 않은 코스 포함).
    /// 매장 메모는 남긴다. 되돌릴 수 없으므로 칸 수를 보여 주고 빨간 버튼으로 고르게 한다(UI 점검 2026-12-15).
    /// 그날 코스가 하나뿐이면 두 선택이 같으므로 하나만, 이 코스에 지울 칸이 없으면 [이 코스만]은 보이지 않는다.
    /// </summary>
    private void ClearAll()
    {
        CommitEdits();
        var counts = _repo.CountCells(_date);
        int mine = counts.GetValueOrDefault(Course.DriverId), all = counts.Values.Sum();
        if (all == 0)
        {
            _host.Log.Info($"발주서 모두 지우기: {_date:yyyy-MM-dd} 지울 칸 없음");
            Ui.Info(this, $"{_date:M월 d일} 발주서에는 지울 숫자가 없어요.");
            return;
        }
        var courseName = DayText.CourseName(Course.Driver, Course.Day);
        bool offerMine = mine > 0;
        bool offerAll = counts.Count > 1 || mine == 0;   // 코스가 하나뿐이고 그게 이 코스면 [이 코스만]과 같음
        var msg = $"{_date:M월 d일} 발주서 숫자를 지울까요?\n" +
                  "빈칸이 되고 매장 메모는 남아요. 지우면 되돌릴 수 없어요.\n";
        if (offerMine) msg += $"\n· 이 코스({courseName}) : {mine}칸";
        if (offerAll) msg += $"\n· 이 날짜 모든 코스 {counts.Count}개 : {all}칸";
        var choices = new List<Ui.Choice>();
        var scopes = new List<long?>();   // 고른 버튼 → 지울 범위 (null = 모든 코스)
        if (offerMine) { choices.Add(new Ui.Choice("이 코스만 지우기", Ui.ChoiceKind.Danger)); scopes.Add(Course.DriverId); }
        if (offerAll) { choices.Add(new Ui.Choice($"모든 코스 지우기 ({counts.Count}개)", Ui.ChoiceKind.Danger)); scopes.Add(null); }
        int pick = Ui.Choose(this, "발주서 지우기", msg, "취소", choices.ToArray());
        if (pick < 0) { _host.Log.Info($"발주서 모두 지우기 취소: {_date:yyyy-MM-dd} (이 코스 {mine}칸, 모든 코스 {all}칸)"); return; }
        var scope = scopes[pick];
        int removed = _repo.ClearCells(_date, scope);
        _host.Log.Info($"발주서 모두 지우기: {_date:yyyy-MM-dd} {(scope is not null ? courseName : "모든 코스")} {removed}칸");
        foreach (var c in _courses) _entries[c.DriverId] = _repo.Get(_date, c.DriverId);
        Refill();
        UpdateCourseButtons();
        MarkSaved();
        Ui.Info(this, $"{removed}칸을 지웠어요.");
    }

    /// <summary>
    /// 이 날짜 발주서의 출고만 비운다 (2026-12-16 사용자 요청). 자동으로 채운 출고와 직접 적은 출고 모두.
    /// 재고·반품·메모는 남긴다. 범위 고르기와 확인 창은 [모두 지우기]와 같다.
    /// </summary>
    private void ClearOuts()
    {
        CommitEdits();
        var counts = _repo.CountOuts(_date);
        int mine = counts.GetValueOrDefault(Course.DriverId), all = counts.Values.Sum();
        if (all == 0)
        {
            _host.Log.Info($"발주서 출고 지우기: {_date:yyyy-MM-dd} 지울 출고 없음");
            Ui.Info(this, $"{_date:M월 d일} 발주서에는 지울 출고가 없어요.");
            return;
        }
        var courseName = DayText.CourseName(Course.Driver, Course.Day);
        bool offerMine = mine > 0;
        bool offerAll = counts.Count > 1 || mine == 0;
        var msg = $"{_date:M월 d일} 발주서의 출고를 지울까요?\n" +
                  "자동으로 채운 출고와 직접 적은 출고가 모두 빈칸이 돼요.\n재고·반품·매장 메모는 남아요. 지우면 되돌릴 수 없어요.\n";
        if (offerMine) msg += $"\n· 이 코스({courseName}) : 출고 {mine}칸";
        if (offerAll) msg += $"\n· 이 날짜 모든 코스 {counts.Count}개 : 출고 {all}칸";
        var choices = new List<Ui.Choice>();
        var scopes = new List<long?>();
        if (offerMine) { choices.Add(new Ui.Choice("이 코스 출고만 지우기", Ui.ChoiceKind.Danger)); scopes.Add(Course.DriverId); }
        if (offerAll) { choices.Add(new Ui.Choice($"모든 코스 출고 지우기 ({counts.Count}개)", Ui.ChoiceKind.Danger)); scopes.Add(null); }
        int pick = Ui.Choose(this, "출고 지우기", msg, "취소", choices.ToArray());
        if (pick < 0) { _host.Log.Info($"발주서 출고 지우기 취소: {_date:yyyy-MM-dd} (이 코스 {mine}칸, 모든 코스 {all}칸)"); return; }
        var scope = scopes[pick];
        int removed = _repo.ClearOuts(_date, scope);
        _host.Log.Info($"발주서 출고 지우기: {_date:yyyy-MM-dd} {(scope is not null ? courseName : "모든 코스")} {removed}칸");
        foreach (var c in _courses) _entries[c.DriverId] = _repo.Get(_date, c.DriverId);
        Refill();
        UpdateCourseButtons();
        MarkSaved();
        Ui.Info(this, $"출고 {removed}칸을 지웠어요.");
    }

    // ------------------------------------------------------------------ 판매박사 전표 미리 보기 (requirement 8.7)

    /// <summary>
    /// 지금 코스의 출고·반품으로 만들 판매박사 판매 전표를 미리 보여 준다. 판매박사 서버(비상 때 이 PC DB)를 조회만 한다.
    /// 넣기는 미리 보기 창의 [판매박사에 넣기]로만, 서버 접속 중(비상 아님)일 때만 (requirement 8.7).
    /// </summary>
    private async Task PreviewSlipsAsync(Control button)
    {
        CommitEdits();
        var c = Course;
        button.Enabled = false;
        UseWaitCursor = true;
        try
        {
            var options = await PanmaeGate.AcquireAsync(_host, this, "판매박사 전표 미리 보기");
            if (options is null) return;
            var productIds = _items.Where(i => i.PanItemId is not null).Select(i => i.PanItemId!.Value).ToList();
            var ctx = await Task.Run(() => new PanSlipReader(options, _host.Log).Read(_date, c.StoreIds, productIds));
            var plan = PanSlipPlanner.Plan(_date, c, _items, Entry, ctx);
            var ins = plan.ToInsert.ToList();
            _host.Log.Info($"판매박사 전표 미리 보기: {_date:yyyy-MM-dd} {c.Driver} 넣을 전표 {ins.Count}장(입고 {ins.Count(s => s.Kind == PanSlipKind.입고)}, " +
                           $"반품 {ins.Count(s => s.Kind == PanSlipKind.반품)}, 합계 {ins.Sum(s => s.Total):N0}원), 넣지 않음 {plan.Slips.Count(s => s.Blocked)}, 확인할 것 {plan.Notes.Count}" +
                           $" · 읽은 곳 {(options.IsServer ? "서버" : "이 PC 파일")} {options.SourceDbPath}");
            foreach (var s in plan.Slips)
                _host.Log.Info($"  {(s.Blocked ? "넣지 않음" : "넣을 전표")}: {s.StoreName}({s.StoreId}) {s.Kind} " +
                               (s.Blocked ? $"- {s.Blocker} " : $"예상 번호 {s.ExpectedId} 미수 {s.BalanceBefore:N0}→{s.BalanceAfter:N0} ") +
                               $"{s.Total:N0}원 · " + string.Join(", ", s.Lines.Select(l => $"{l.ProductName} {l.Qty}")));
            foreach (var n in plan.Notes) _host.Log.Info($"  확인할 것: {n.Store} {n.Item} - {n.Message}");
            UseWaitCursor = false;
            if (plan.Slips.Count == 0 && plan.Notes.Count == 0)
            {
                Ui.Info(this, "이 코스에는 판매박사에 넣을 출고·반품이 없어요.\n출고나 반품 칸을 먼저 채워 주세요.");
                return;
            }
            var dbText = options.IsServer
                ? $"판매박사 서버 자료 ({options.SourceTime():M월 d일 HH:mm} 읽음)"
                : options.Emergency
                ? $"⚠ 비상 : 이 PC의 판매박사 자료 ({options.DataTime:M월 d일 HH:mm} 기준, 넣기 안 됨)"
                : $"이 PC의 판매박사 자료 ({(File.Exists(options.SourceDbPath) ? File.GetLastWriteTime(options.SourceDbPath).ToString("M월 d일 HH:mm") + " 저장본" : "")})";
            var courseName = DayText.CourseName(c.Driver, c.Day);
            using var f = new PanSlipPreviewForm(plan, courseName, dbText, SlipActions(options, plan, c, courseName, productIds));
            f.ShowDialog(FindForm());
        }
        catch (PanmaeReadException ex)
        {
            _host.Log.Warn($"판매박사 전표 미리 보기 실패: {ex.Message.Replace('\n', ' ')}");
            Ui.Warn(this, ex.Message);
        }
        catch (Exception ex)
        {
            _host.Log.Error("판매박사 전표 미리 보기", ex);
            Ui.Error(this, "판매박사 전표를 준비하는 중 문제가 생겼어요.\n잠시 뒤 다시 해 보세요. 계속되면 개발자에게 알려 주세요 (문제 기록에 남겨 두었어요).");
        }
        finally
        {
            UseWaitCursor = false;
            button.Enabled = true;
        }
    }

    /// <summary>
    /// 미리 보기 창의 [판매박사에 넣기] (requirement 8.7 2단계, 2026-12-13. [넣은 전표 지우기]는 뺌 : 전표 정리는 판매박사에서).
    /// 서버 접속 중(비상 아님) + 설정 '전표 넣기'일 때만 넣는다(넣기 전 백업은 2026-12-13에 뺌 : 파일이 너무 큼). 판매박사를 다시 읽어 미리 보기와 같을 때만 한 번에 넣음 → 기록.
    /// </summary>
    private PanSlipActions SlipActions(PanmaeDbOptions options, PanSlipPlan plan, CourseEntry c, string courseName, List<long> productIds)
    {
        var repo = new PanSlipInsertRepository(_host.Db);
        var target = options.SourceDbPath;
        bool canWrite = _host.CanWritePanSlips(options);
        string? why = PanmaeAccess.WriteBlockReason(options)
            ?? (!canWrite ? "넣으려면 설정 › 판매박사 서버 접속의 '발주서에서 판매박사에 전표 넣기'를 켜 주세요." : null);
        var active = canWrite ? repo.Active(_date, c.DriverId, target) : [];
        // 판매박사에서 직접 지운 전표(2026-12-13) : 미리 보기가 방금 읽은 판매박사 전표에 없으면 기록을 "지워짐"으로 바꾼다.
        // 두 번 넣기 방지는 이 기록이 아니라 판매박사 DB의 실제 전표로 판단(PanSlipPlanner)하므로 지운 매장은 다시 넣을 수 있다.
        var goneIds = plan.Gone(active.Select(a => a.SlipId)).ToHashSet();
        var gone = active.Where(a => goneIds.Contains(a.SlipId)).ToList();
        if (gone.Count > 0)
        {
            try
            {
                repo.MarkUndone(gone.Select(a => a.Id), DateTime.Now);
                _host.Log.Info($"판매박사 전표 넣기 기록: 판매박사에서 지워진 전표 {gone.Count}장 확인 ({string.Join(", ", gone.Select(a => a.SlipId))})");
            }
            catch (Exception ex) { _host.Log.Error("판매박사 전표 넣기 기록 맞추기", ex); }
            active = active.Except(gone).ToList();
        }
        var date = _date;
        var items = _items;
        var entry = Entry;
        _host.Log.Info($"판매박사 넣기 버튼: {(canWrite ? "켜짐" : $"꺼짐 ({why})")} · 넣을 곳 {target} · 이 프로그램으로 넣어 판매박사에 있는 전표 {active.Count}장" +
                       (active.Count > 0 ? $" ({string.Join(", ", active.Select(a => $"{a.SlipId} {a.StoreName} {a.Kind}"))})" : ""));

        var toInsert = plan.ToInsert.ToList();

        // 넣기 시도 기록 (2026-12-13) : 성공·실패·취소·자료 바뀜 모두 pan_slip_attempt에 남긴다. 기록 실패는 로그만
        void Attempt(DateTime at, string result, IEnumerable<long>? ids, string? message)
        {
            try { repo.RecordAttempt(at, date, c.DriverId, courseName, target, toInsert.Count, toInsert.Sum(s => s.Total), result, ids, message, _host.IsDevelopment); }
            catch (Exception ex) { _host.Log.Error("판매박사 전표 넣기 시도 기록 저장", ex); }
        }

        async Task<string?> Insert(IWin32Window owner, IProgress<string> progress)
        {
            var writer = new PanSlipWriter(options, _host.Log);
            var at = DateTime.Now;
            _host.Log.Info($"판매박사 전표 넣기 시작: {date:yyyy-MM-dd} {courseName} {toInsert.Count}장 → {target}" + (_host.IsDevelopment ? " (개발 모드)" : ""));
            try
            {
                progress.Report("판매박사에 넣는 중...");
                var memo = PanSlipPlanner.Memo(at, courseName);
                var done = await Task.Run(() => writer.Insert(plan, ctx => PanSlipPlanner.Plan(date, c, items, entry, ctx), c.StoreIds, productIds,
                                                              DateOnly.FromDateTime(DateTime.Today), memo));
                _host.Log.Info($"판매박사 전표 넣기 끝: {date:yyyy-MM-dd} {courseName} {done.Count}장 {done.Sum(d => d.Slip.Total):N0}원");
                try { repo.Record(at, date, c.DriverId, courseName, target, done); }
                catch (Exception ex) { _host.Log.Error("판매박사 전표 넣기 기록 저장", ex); }
                Attempt(at, PanSlipInsertRepository.Success, done.Select(d => d.TopId), memo);
                return $"판매박사에 전표 {done.Count}장을 넣었어요 (번호 {done.Min(d => d.TopId)}~{done.Max(d => d.TopId)}, {done.Sum(d => d.Slip.Total):N0}원).\n\n" +
                       "판매박사에서 전표·거래명세서·거래처 미수·상품 재고가 맞는지 확인해 주세요.";
            }
            catch (Exception ex) when (ex is PanSlipWriteException or PanmaeReadException)
            {
                _host.Log.Warn($"판매박사 전표 넣기 실패: {ex.Message.Replace('\n', ' ')}");
                Attempt(at, ex is PanSlipWriteException { Changed: true } ? PanSlipInsertRepository.Changed : PanSlipInsertRepository.Failed, null, ex.Message.Replace('\n', ' '));
                Ui.Warn(owner, ex.Message);
                return null;
            }
            catch (Exception ex)
            {
                Attempt(at, PanSlipInsertRepository.Failed, null, ex.Message.Replace('\n', ' '));
                throw;   // 미리 보기 창이 오류로 알림
            }
        }

        return new PanSlipActions(canWrite, why, target, active.Count, active.Sum(a => a.Total), gone.Count, Insert, _host.Log,
            Cancelled: () => Attempt(DateTime.Now, PanSlipInsertRepository.Cancelled, null, "확인 창에서 넣지 않음"),
            OpenHistory: owner => { using var h = new PanSlipHistoryForm(repo, _host.Log); h.ShowDialog(owner); });
    }

    // ------------------------------------------------------------------ 인쇄·엑셀

    private List<OrderSheet> Sheets() =>
        _courses.Select(c => _catalog.BuildSheet(c, _date, _allItems, _entries[c.DriverId])).ToList();

    private void Print()
    {
        CommitEdits();
        var sheets = Sheets();
        _host.Log.Info($"발주서 인쇄 미리보기(작성 내용 포함): {_date:yyyy-MM-dd} 코스 {sheets.Count}개");
        try
        {
            OrderSheetPrinter.ShowPreview(FindForm(), sheets, _host.Settings, _host.Log);
        }
        catch (InvalidOperationException ex)
        {
            _host.Log.Warn($"발주서 인쇄 안 됨: {ex.Message}");
            Ui.Warn(this, ex.Message);
        }
    }

    private void SaveExcel()
    {
        CommitEdits();
        var paths = Sheets().Select(s => (Sheet: s, Path: OrderSheetExcelWriter.PathFor(_host.DataRootDir, s))).ToList();
        var locked = paths.FirstOrDefault(p => FileGuard.IsLocked(p.Path));
        if (locked.Path is not null)
        {
            Ui.Warn(this, FileGuard.OpenFileMessage(locked.Path));
            return;
        }
        foreach (var (sheet, path) in paths)
        {
            OrderSheetExcelWriter.Save(sheet, path);
            _host.Log.Info($"발주서 엑셀 저장(작성 내용 포함): {path}");
        }
        if (Ui.Confirm(this, $"발주서 엑셀 {paths.Count}개를 저장했어요.\n\n저장한 폴더를 열까요?"))
            Ui.OpenFolder(Path.GetDirectoryName(paths[0].Path)!);
    }

    private void HideTips()
    {
        ResetTip(_barTip);
        foreach (var b in _storeBlocks) b.HideTip();
    }

    // ---- 풍선 글 (2026-12-16 사용자 요청 : 발주서 작성에서 풍선 글이 안 없어지고 계속 남음) ----
    // 마우스가 떠나거나 누르면 바로 닫고, 그래도 5초 뒤에는 저절로 닫는다. 화면을 굴리면(휠·스크롤) 모두 닫는다.
    private readonly ToolTip _barTip = NewTip();

    internal static ToolTip NewTip() => new() { AutoPopDelay = 5000, InitialDelay = 500, ReshowDelay = 200 };

    internal static void SetTip(ToolTip tip, Control c, string text)
    {
        bool first = string.IsNullOrEmpty(tip.GetToolTip(c));
        tip.SetToolTip(c, text);
        if (!first) return;
        c.MouseLeave += (_, _) => tip.Hide(c);
        c.MouseDown += (_, _) => tip.Hide(c);
        c.MouseWheel += (_, _) => ResetTip(tip);
    }

    /// <summary>떠 있는 풍선 글을 모두 닫는다(Active를 껐다 켜면 닫히고 다음 마우스 올림에 다시 뜸).</summary>
    internal static void ResetTip(ToolTip tip)
    {
        if (!tip.Active) return;
        tip.Active = false;
        tip.Active = true;
    }

    /// <summary>
    /// 다음(step = 1)·앞(step = -1) 매장 칸으로 간다(2026-12-16 사용자 요청 : 손으로 적다가 Tab·메모 Enter로 다음 매장).
    /// 첫째 품목 줄, 하던 칸(재고·반품·출고)으로. 처음·마지막 매장이면 그대로 둔다.
    /// </summary>
    private void FocusStore(StoreBlock from, int step, int column)
    {
        int i = _storeBlocks.IndexOf(from) + step;
        if (i < 0 || i >= _storeBlocks.Count) return;
        var to = _storeBlocks[i];
        to.FocusCell(0, column);
        _scroll.ScrollControlIntoView(to);
    }

    /// <summary>Tab·Enter를 표가 칸 이동으로 쓰기 전에 가로챈다(편집 중이든 아니든).</summary>
    private sealed class EntryGrid : DataGridView
    {
        public Func<Keys, bool>? KeyIntercept;
        protected override bool ProcessDialogKey(Keys keyData) => KeyIntercept?.Invoke(keyData) == true || base.ProcessDialogKey(keyData);
        protected override bool ProcessDataGridViewKey(KeyEventArgs e) => KeyIntercept?.Invoke(e.KeyData) == true || base.ProcessDataGridViewKey(e);
    }

    /// <summary>메모 칸 : Enter·Tab을 가로챈다.</summary>
    private sealed class MemoInput : AntdUI.Input
    {
        public Func<Keys, bool>? KeyIntercept;
        protected override bool ProcessCmdKey(ref Message msg, Keys keyData) => KeyIntercept?.Invoke(keyData) == true || base.ProcessCmdKey(ref msg, keyData);
    }

    // ------------------------------------------------------------------ 매장 칸 1개

    /// <summary>
    /// 매장 연락처 고치기 (2026-12-16 사용자 요청) : 처음은 판매박사 휴대폰, 고친 값은 프로그램 DB에 저장해 모든 날짜 발주서에 씀.
    /// 판매박사 거래처는 바꾸지 않는다.
    /// </summary>
    private void EditContact(long storeId, StoreBlock block)
    {
        using var f = new StoreContactForm(_catalog.DisplayName(storeId), _catalog.Contact(storeId), _catalog.PanContact(storeId), _catalog.HasCustomContact(storeId));
        if (f.ShowDialog(FindForm()) != DialogResult.OK) return;
        Ui.RunSafe(this, _host.Log, "연락처 고치기", () =>
        {
            var before = _catalog.Contact(storeId);
            var saved = _catalog.SetContact(storeId, f.Contact);
            new CourseRepository(_host.Db).SetContact(storeId, saved);
            block.SetContact(_catalog.Contact(storeId), _catalog.HasCustomContact(storeId));
            _host.Log.Info($"연락처 고치기: {_catalog.DisplayName(storeId)} '{before}' → '{_catalog.Contact(storeId)}'" + (saved is null ? " (판매박사 값)" : ""));
        });
    }

    /// <summary>발주서의 매장 칸 1개 : 이름·연락처(연한 파랑) → 품목/재고/반품/출고 표 → 메모.</summary>
    private sealed class StoreBlock : Panel
    {
        private static readonly Color NameFill = Color.FromArgb(0xE3, 0xEE, 0xF9);
        private readonly OrderFillPanel _owner;
        private readonly long _storeId;
        private readonly IReadOnlyList<string> _items;
        private readonly EntryGrid _grid = new();
        private readonly MemoInput _memo = new() { Font = AppStyle.Font(10.5f), BackColor = AppStyle.MemoYellow, PlaceholderText = "메모", PlaceholderColor = AppStyle.Faint, Radius = 6 };
        private readonly Label _chip = new() { AutoSize = true, Font = AppStyle.Font(9.5f, true), Padding = new Padding(5, 1, 5, 1) };
        private readonly ToolTip _tip = NewTip();
        /// <summary>잘못된 수량 안내 : 행 머리글을 숨겨 ErrorText가 안 보이므로 그 칸 바로 아래에 풍선으로 보여 준다(UI 점검 2026-12-15).</summary>
        private readonly ToolTip _errTip = new() { IsBalloon = true, ToolTipIcon = ToolTipIcon.Warning, ToolTipTitle = "숫자를 확인해 주세요" };
        private OrderEntrySheet? _entry;

        private readonly Label _contact = new() { Dock = DockStyle.Fill, Font = AppStyle.Font(9.5f), AutoEllipsis = true, TextAlign = ContentAlignment.MiddleLeft, Margin = new Padding(0), Cursor = Cursors.Hand };

        public StoreBlock(OrderFillPanel owner, long storeId, int no, string name, string contact, IReadOnlyList<string> items, Action? onRemove = null, Action<int>? onMove = null,
                          Action? onEditContact = null, bool customContact = false)
        {
            _owner = owner;
            _storeId = storeId;
            _items = items;
            Margin = new Padding(0, 0, 0, 12);
            BackColor = AppStyle.CardBg;
            Padding = new Padding(2, 0, 0, 0);
            Paint += (_, e) => { using var p = new Pen(Color.FromArgb(0xC9, 0xCE, 0xD6), 2); e.Graphics.DrawLine(p, 1, 0, 1, Height); };

            // 1줄 : 매장 이름(너비 전체, 잘리면 마우스를 올려 전체 이름) / 2줄 : 연락처 + 재고 표시
            // 긴급으로 더한 매장(onRemove 있음)은 이름 줄을 노랗게 + "긴급" 표시 + [✕ 빼기] (2026-12-16)
            var fill = onRemove is null ? NameFill : AppStyle.AttnBadgeBg;
            var head = new Panel { Dock = DockStyle.Top, Height = 56, BackColor = fill, Padding = new Padding(8, 4, 6, 2) };
            var title = onRemove is null ? $"{no}. {name}" : $"{no}. [긴급] {name}";
            var nameLabel = new Label { Text = title, Dock = DockStyle.Top, Height = 26, Font = AppStyle.Font(12f, true), ForeColor = AppStyle.TextPrimary, AutoEllipsis = true, TextAlign = ContentAlignment.MiddleLeft };
            SetTip(_tip, nameLabel, onRemove is null ? title : title + "\n긴급 발주로 이 날짜 발주서에만 더한 매장이에요 (코스에는 없어요)");
            var bottom = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 4, RowCount = 1, BackColor = fill, Margin = new Padding(0) };
            bottom.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            bottom.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            bottom.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            bottom.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            bottom.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            SetContact(contact, customContact);
            if (onEditContact is not null) _contact.Click += (_, _) => onEditContact();
            bottom.Controls.Add(_contact, 0, 0);
            _chip.Anchor = AnchorStyles.Right; _chip.Margin = new Padding(4, 0, 0, 0);
            bottom.Controls.Add(_chip, 1, 0);
            if (onRemove is not null)
            {
                var remove = new LinkLabel
                {
                    Text = "✕ 빼기", AutoSize = true, Font = AppStyle.Font(9.5f, true), Anchor = AnchorStyles.Right, Margin = new Padding(6, 0, 0, 0),
                    LinkColor = AppStyle.Problem, ActiveLinkColor = AppStyle.Problem, LinkBehavior = LinkBehavior.HoverUnderline,
                };
                remove.LinkClicked += (_, _) => onRemove();
                SetTip(_tip, remove, "이 날짜 발주서에서 이 매장을 빼요");
                bottom.Controls.Add(remove, 3, 0);
            }
            if (onMove is not null)
            {
                // ◀ ▶ : 긴급 매장 순서 바꾸기 (2026-12-16 사용자 요청). 한 번에 한 칸
                var move = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Anchor = AnchorStyles.Right, Margin = new Padding(4, 0, 0, 0), BackColor = fill };
                foreach (var (text, step, hint) in new[] { ("◀", -1, "앞 순서로 옮기기"), ("▶", 1, "뒤 순서로 옮기기") })
                {
                    var b = new LinkLabel
                    {
                        Text = text, AutoSize = true, Font = AppStyle.Font(10.5f, true), Margin = new Padding(2, 0, 2, 0),
                        LinkColor = AppStyle.Pine, ActiveLinkColor = AppStyle.Pine, LinkBehavior = LinkBehavior.NeverUnderline,
                    };
                    b.LinkClicked += (_, _) => onMove(step);
                    SetTip(_tip, b, hint);
                    move.Controls.Add(b);
                }
                bottom.Controls.Add(move, 2, 0);
            }
            head.Controls.Add(bottom);   // Fill은 먼저 넣어야 이름 줄 아래 나머지를 차지함
            head.Controls.Add(nameLabel);

            AppStyle.StyleGrid(_grid);
            _grid.AllowUserToAddRows = false;
            _grid.AllowUserToDeleteRows = false;
            _grid.AllowUserToResizeRows = false;
            _grid.AllowUserToResizeColumns = false;
            _grid.RowHeadersVisible = false;
            _grid.ScrollBars = ScrollBars.None;
            _grid.MultiSelect = false;
            _grid.SelectionMode = DataGridViewSelectionMode.CellSelect;
            _grid.EditMode = DataGridViewEditMode.EditOnKeystrokeOrF2;
            _grid.ColumnHeadersHeight = 28;
            _grid.ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.DisableResizing;
            _grid.RowTemplate.Height = 30;
            _grid.ColumnHeadersDefaultCellStyle.Font = AppStyle.Font(10f, true);
            _grid.ColumnHeadersDefaultCellStyle.BackColor = AppStyle.CardBg;
            _grid.ColumnHeadersDefaultCellStyle.SelectionBackColor = AppStyle.CardBg;
            _grid.ColumnHeadersDefaultCellStyle.Padding = new Padding(0);
            _grid.ColumnHeadersDefaultCellStyle.WrapMode = DataGridViewTriState.False;
            _grid.CellBorderStyle = DataGridViewCellBorderStyle.None;
            _grid.Columns.Add(new DataGridViewTextBoxColumn
            {
                HeaderText = "품목", ReadOnly = true, AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill, SortMode = DataGridViewColumnSortMode.NotSortable,
                DefaultCellStyle = { Font = AppStyle.Font(10f), BackColor = AppStyle.CardBg, SelectionBackColor = AppStyle.CardBg, SelectionForeColor = AppStyle.TextPrimary, Padding = new Padding(8, 0, 2, 0) },
                HeaderCell = { Style = { Alignment = DataGridViewContentAlignment.MiddleLeft, Padding = new Padding(8, 0, 0, 0) } },
            });
            foreach (var h in new[] { "재고", "반품", "출고" })
                _grid.Columns.Add(new DataGridViewTextBoxColumn
                {
                    HeaderText = h, Width = 44, MaxInputLength = 4, SortMode = DataGridViewColumnSortMode.NotSortable,
                    DefaultCellStyle = { Alignment = DataGridViewContentAlignment.MiddleCenter, Font = AppStyle.Font(10.5f), Padding = new Padding(0) },
                });
            _grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "", Width = 6, ReadOnly = true, SortMode = DataGridViewColumnSortMode.NotSortable, DefaultCellStyle = { SelectionBackColor = AppStyle.CardBg } });
            _grid.CellPainting += OnPaintCell;
            _grid.ShowCellToolTips = false;   // 표 기본 풍선 글(긴 품목 이름 등)이 클릭·이동 뒤에도 남는 일이 많아 끔 (2026-12-16 사용자 요청)
            _grid.Leave += (_, _) => { _grid.ClearSelection(); HideTip(); };
            _grid.Scroll += (_, _) => HideTip();
            foreach (var it in items) _grid.Rows.Add(it, "", "", "", "");
            _grid.Height = 28 + items.Count * 30 + 2;
            _grid.Dock = DockStyle.Top;
            _grid.CellValidating += OnValidating;
            _grid.CellEndEdit += OnEndEdit;
            _grid.KeyDown += OnGridKeyDown;
            _grid.CellFormatting += OnFormatting;
            _grid.DataError += (_, e) => e.ThrowException = false;
            _grid.CurrentCellChanged += (_, _) => _grid.Invalidate();
            _grid.KeyIntercept = OnGridNavKey;
            _grid.GotFocus += (_, _) => _grid.Invalidate();

            var memoHost = new Panel { Dock = DockStyle.Top, Height = 46, Padding = new Padding(6, 6, 6, 4), BackColor = AppStyle.CardBg };   // 입력칸 안쪽 높이 36
            _memo.Dock = DockStyle.Fill;
            _memo.Leave += (_, _) => Ui.RunSafe(this, _owner._host.Log, "발주서 메모 저장", () => _owner.OnMemoEdited(_storeId, _memo.Text));
            _memo.KeyIntercept = OnMemoNavKey;
            memoHost.Controls.Add(_memo);

            Controls.Add(memoHost);
            Controls.Add(_grid);
            Controls.Add(head);
            Height = head.Height + _grid.Height + memoHost.Height;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) { HideTip(); _tip.RemoveAll(); _tip.Dispose(); _errTip.Dispose(); }
            base.Dispose(disposing);
        }

        /// <summary>연락처 줄 : "☎ 연락처 ✎". 프로그램에서 고친 연락처는 진한 초록 + "(고침)".</summary>
        public void SetContact(string contact, bool custom)
        {
            var text = contact.Length > 0 ? contact : "연락처 없음";
            _contact.Text = $"☎ {text}  ✎" + (custom ? "  (고침)" : "");
            _contact.ForeColor = custom ? AppStyle.Pine : AppStyle.SidebarText;
            SetTip(_tip, _contact, $"{text}\n눌러서 연락처 고치기" + (custom ? " (판매박사 값 대신 프로그램에서 고친 연락처)" : " (판매박사 휴대폰)"));
        }

        public void Fill(OrderEntrySheet entry)
        {
            _entry = entry;
            for (int i = 0; i < _items.Count; i++)
            {
                var c = entry.Get(_storeId, _items[i]);
                var row = _grid.Rows[i];
                row.Cells[ColStock].Value = c.Stock?.ToString() ?? "";
                row.Cells[ColOut].Value = c.Out?.ToString() ?? "";
                row.Cells[ColRet].Value = c.Return?.ToString() ?? "";
            }
            _memo.Text = entry.Memo(_storeId);
            _grid.ClearSelection();
            _grid.Invalidate();
        }

        public void UpdateChip(OrderEntrySheet entry)
        {
            bool done = entry.HasStock(_storeId);
            // 포탈에서 가져온 재고가 하나라도 있으면 "포탈 재고", 직접만 적었으면 "재고 채움"
            bool fromPortal = done && entry.Cells.Any(kv => kv.Key.StoreId == _storeId && kv.Value.Stock is not null && kv.Value.StockAuto);
            _chip.Text = !done ? "재고 아직" : fromPortal ? "포탈 재고 ✓" : "재고 채움 ✓";
            SetTip(_tip, _chip, !done ? "이 매장 재고 칸이 아직 비어 있어요" : fromPortal ? "파트너포탈 재고를 채웠어요" : "재고를 직접 적었어요");
            _chip.ForeColor = done ? AppStyle.OkGreenText : AppStyle.Attn;
            _chip.BackColor = done ? Color.White : AppStyle.AttnBadgeBg;
        }

        public void Commit()
        {
            if (_grid.IsCurrentCellInEditMode) _grid.EndEdit();
            if (_memo.HasFocus && _entry is not null) _owner.OnMemoEdited(_storeId, _memo.Text);
        }

        private void OnValidating(object? sender, DataGridViewCellValidatingEventArgs e)
        {
            if (e.ColumnIndex == ColItem || !_grid.IsCurrentCellInEditMode) return;
            if (!OrderFill.TryParseQty(e.FormattedValue?.ToString(), out _))
            {
                e.Cancel = true;
                _grid.Rows[e.RowIndex].ErrorText = "0 ~ 9999 사이 숫자만 넣을 수 있어요";
                // 칸 바로 아래에 안내 풍선 (편집은 그대로 이어지고, 3초 뒤 사라짐)
                var r = _grid.GetCellDisplayRectangle(e.ColumnIndex, e.RowIndex, false);
                _errTip.Hide(_grid);   // 앞 풍선을 닫고 새로 띄워야 겹쳐 남지 않음
                _errTip.Show("0 ~ 9999 사이 숫자만 넣을 수 있어요.\n지우려면 칸을 비우세요.", _grid, r.Left, r.Bottom, 3000);
            }
        }

        private void OnEndEdit(object? sender, DataGridViewCellEventArgs e)
        {
            _grid.Rows[e.RowIndex].ErrorText = "";
            _errTip.Hide(_grid);
            SaveRow(e.RowIndex, e.ColumnIndex);
        }

        /// <summary>
        /// 엑셀처럼 칸을 고른 상태(편집 중 아님)에서 Delete·Backspace를 누르면 그 칸을 비우고 바로 저장 (2026-12-15 사용자 요청).
        /// </summary>
        private void OnGridKeyDown(object? sender, KeyEventArgs e)
        {
            if (e.KeyCode is not (Keys.Delete or Keys.Back) || e.Modifiers != Keys.None) return;
            if (_grid.IsCurrentCellInEditMode || _grid.CurrentCell is not { } cell) return;
            if (cell.ColumnIndex < ColStock || cell.ColumnIndex > ColOut || cell.ReadOnly) return;
            e.Handled = true;
            e.SuppressKeyPress = true;
            if (string.IsNullOrEmpty(cell.Value?.ToString())) return;
            cell.Value = "";
            SaveRow(cell.RowIndex, cell.ColumnIndex);
        }

        /// <summary>숫자 안내 풍선을 닫는다.</summary>
        public void HideTip()
        {
            if (!_grid.IsDisposed) _errTip.Hide(_grid);
            ResetTip(_tip);
        }

        /// <summary>다른 매장에서 넘어올 때 : 이 표의 그 칸을 고른다.</summary>
        public void FocusCell(int row, int column)
        {
            if (_grid.RowCount == 0) return;
            column = Math.Clamp(column, ColStock, ColOut);
            _grid.Focus();
            _grid.CurrentCell = _grid.Rows[Math.Clamp(row, 0, _grid.RowCount - 1)].Cells[column];
        }

        /// <summary>
        /// 칸 옮기기 (2026-12-16 사용자 요청) :
        /// Enter → 아래 줄의 재고 칸(어느 칸에 있든), 마지막 품목 줄에서 Enter → 그 매장 메모.
        /// Tab → 다음 매장의 첫째 품목 재고 칸(Shift+Tab → 앞 매장 첫째 재고 칸).
        /// 적던 숫자가 잘못됐으면 넘어가지 않고 그 칸에 남는다.
        /// </summary>
        private bool OnGridNavKey(Keys key)
        {
            bool tab = key is Keys.Tab or (Keys.Tab | Keys.Shift);
            if (!tab && key != Keys.Enter) return false;
            if (_grid.CurrentCell is not { } cell) return false;
            if (_grid.IsCurrentCellInEditMode && !_grid.EndEdit()) return true;
            if (tab) _owner.FocusStore(this, key == Keys.Tab ? 1 : -1, ColStock);
            else if (cell.RowIndex >= _grid.RowCount - 1) _memo.Focus();
            else _grid.CurrentCell = _grid.Rows[cell.RowIndex + 1].Cells[ColStock];
            return true;
        }

        /// <summary>메모에서 Enter·Tab → 다음 매장 첫째 재고 칸, Shift+Tab → 앞 매장. 메모는 칸을 떠날 때 저장된다.</summary>
        private bool OnMemoNavKey(Keys key)
        {
            if (key is not (Keys.Enter or Keys.Tab or (Keys.Tab | Keys.Shift))) return false;
            _owner.FocusStore(this, key == (Keys.Tab | Keys.Shift) ? -1 : 1, ColStock);
            return true;
        }

        /// <summary>그 줄의 재고·출고·반품 칸 값을 저장(손으로 고친 칸 = columnIndex).</summary>
        private void SaveRow(int rowIndex, int columnIndex)
        {
            if (_entry is null || columnIndex == ColItem) return;
            var row = _grid.Rows[rowIndex];
            OrderFill.TryParseQty(row.Cells[ColStock].Value?.ToString(), out var stock);
            OrderFill.TryParseQty(row.Cells[ColOut].Value?.ToString(), out var outQty);
            OrderFill.TryParseQty(row.Cells[ColRet].Value?.ToString(), out var ret);
            var item = _items[rowIndex];
            var cur = _entry.Get(_storeId, item);
            // 출고를 손으로 바꾸면 더는 자동 값이 아니다
            bool auto = columnIndex == ColOut ? (cur.OutAuto && cur.Out == outQty) : cur.OutAuto && outQty is not null;
            bool stockAuto = columnIndex == ColStock ? (cur.StockAuto && cur.Stock == stock) : cur.StockAuto && stock is not null;
            var next = new OrderEntryCell(stock, outQty, auto, ret) { StockAuto = stockAuto };
            if (next == cur) return;
            Ui.RunSafe(this, _owner._host.Log, "발주서 칸 저장", () => _owner.OnCellEdited(_storeId, item, next));
            _grid.InvalidateRow(rowIndex);
        }

        /// <summary>
        /// 재고·반품·출고 칸을 입력칸 모양(둥근 테두리)으로 그린다. 값이 있으면 직접 고쳐도 재고는 파랑, 반품은 빨강,
        /// 출고는 초록(2026-12-13 사용자 요청). 재고 음수를 0으로 채운 칸과 그 출고만 노랑.
        /// </summary>
        private void OnPaintCell(object? sender, DataGridViewCellPaintingEventArgs e)
        {
            if (e.Graphics is null) return;
            if (e.RowIndex < 0 && e.ColumnIndex >= 0)
            {
                // 머리글 : 좁은 칸에서도 "재고"가 잘리지 않게 직접 그린다
                using (var hb = new SolidBrush(AppStyle.CardBg)) e.Graphics.FillRectangle(hb, e.CellBounds);
                var flags = TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding
                            | (e.ColumnIndex == ColItem ? TextFormatFlags.Left : TextFormatFlags.HorizontalCenter);
                var hr = e.ColumnIndex == ColItem ? new Rectangle(e.CellBounds.X + 8, e.CellBounds.Y, e.CellBounds.Width - 8, e.CellBounds.Height) : e.CellBounds;
                TextRenderer.DrawText(e.Graphics, e.Value?.ToString() ?? "", AppStyle.Font(10f, true), hr, AppStyle.TextSecondary, flags);
                e.Handled = true;
                return;
            }
            if (e.RowIndex < 0 || e.ColumnIndex < ColStock || e.ColumnIndex > ColOut || _entry is null) return;
            var g = e.Graphics;
            using (var bg = new SolidBrush(AppStyle.CardBg)) g.FillRectangle(bg, e.CellBounds);
            var c = _entry.Get(_storeId, _items[e.RowIndex]);
            Color fill = Color.White, edge = AppStyle.InputBorder, text = AppStyle.TextPrimary;
            var font = AppStyle.Font(10.5f);
            bool check = _owner.IsStockCheck(_storeId, _items[e.RowIndex]);
            if (check && (e.ColumnIndex == ColStock || (e.ColumnIndex == ColOut && c.Out is not null)))
            { fill = AppStyle.AttnBadgeBg; edge = CheckEdge; text = AppStyle.Attn; font = AppStyle.Font(10.5f, true); }   // 재고 음수 → 0으로 본 칸과 그 출고 = 노랑
            else if (e.ColumnIndex == ColOut && c.Out is not null)
            { fill = AppStyle.PineSoft; edge = Color.FromArgb(0x9C, 0xC9, 0xB2); text = AppStyle.SidebarSelectedText; font = AppStyle.Font(10.5f, true); }
            else if (e.ColumnIndex == ColStock && c.Stock is not null)   // 재고 = 파랑 (포탈에서 가져왔든 직접 적었든)
            { fill = AppStyle.AccentSoft; edge = StockEdge; text = AppStyle.Accent; font = AppStyle.Font(10.5f, true); }
            else if (e.ColumnIndex == ColRet && c.Return is > 0)
            { fill = AppStyle.CheckRedBg; edge = AppStyle.CheckRedBorder; text = AppStyle.CheckRedText; font = AppStyle.Font(10.5f, true); }
            bool current = _grid.Focused && _grid.CurrentCell is { } cur && cur.RowIndex == e.RowIndex && cur.ColumnIndex == e.ColumnIndex;
            if (current) edge = AppStyle.Pine;
            var r = new Rectangle(e.CellBounds.X + 2, e.CellBounds.Y + 3, e.CellBounds.Width - 4, e.CellBounds.Height - 6);
            var old = g.SmoothingMode;
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            using (var path = AppStyle.RoundedPath(r, 5))
            {
                using (var b = new SolidBrush(fill)) g.FillPath(b, path);
                using (var p = new Pen(edge, current ? 2f : 1f)) g.DrawPath(p, path);
            }
            g.SmoothingMode = old;
            TextRenderer.DrawText(g, e.FormattedValue?.ToString() ?? "", font, r, text,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine);
            e.Handled = true;
        }

        private void OnFormatting(object? sender, DataGridViewCellFormattingEventArgs e)
        {
            if (_entry is null || e.RowIndex < 0 || e.ColumnIndex == ColItem || e.CellStyle is null) return;
            var c = _entry.Get(_storeId, _items[e.RowIndex]);
            if (e.ColumnIndex == ColOut && c.Out is not null)
            {
                e.CellStyle.BackColor = AppStyle.PineSoft;
                e.CellStyle.ForeColor = AppStyle.SidebarSelectedText;
                e.CellStyle.Font = AppStyle.Font(11f, true);
            }
            else if (e.ColumnIndex == ColStock && c.Stock is not null)
            {
                e.CellStyle.BackColor = AppStyle.AccentSoft;
                e.CellStyle.ForeColor = AppStyle.Accent;
                e.CellStyle.Font = AppStyle.Font(11f, true);
            }
            else if (e.ColumnIndex == ColRet && c.Return is > 0)
            {
                e.CellStyle.BackColor = AppStyle.CheckRedBg;
                e.CellStyle.ForeColor = AppStyle.CheckRedText;
                e.CellStyle.Font = AppStyle.Font(11f, true);
            }
        }
    }
}
