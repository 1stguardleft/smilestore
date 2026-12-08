using SmileStore.App.Forms;
using SmileStore.Core.DailyClose;
using SmileStore.Core.Excel;
using SmileStore.Core.Reconcile;
using SmileStore.Core.Storage;

namespace SmileStore.App.Views;

/// <summary>
/// 일정산 결과 화면(아티팩트 ② 기준). 셸 안에서 열리며 '일정산으로 돌아가기'로 준비 화면으로 간다.
/// 요약 카드 4개 + 금액 줄 + 필터 탭 + 결과 표(확인 필요 상단·빨강, 확인메모 입력).
/// </summary>
public sealed class ResultsView : UserControl
{
    private readonly AppHost _host;
    private readonly MainForm _shell;
    private readonly DateOnly _date;
    private readonly DailyCloseOutput _output;
    private readonly ReconcileResult _result;
    private readonly CloseRepository _repo;

    private readonly DataGridView _grid = new();
    private readonly Dictionary<string, (Button Button, RowCategory[] Set)> _filterButtons = new();
    private const int MemoCol = 9;
    private const int ConfirmCol = 10;     // 확인 완료 체크(확인 필요 건만)

    // 요약 카드 숫자(확인 완료 체크 때 바로 다시 셈)
    private Card? _checkCard;
    private Label? _checkNum, _okNum;

    /// <summary>아직 확인이 남은 건 : 확인 필요 상태이면서 확인 완료 체크가 없는 건.</summary>
    private static bool Pending(ReconcileRow r) => r.Status.NeedsCheck() && !r.Confirmed;

    /// <summary>일치로 관리하는 건 : 원래 일치 + 확인 완료로 체크한 확인 필요 건.</summary>
    private static bool AsOk(ReconcileRow r) => r.Status == ReconcileStatus.일치 || (r.Status.NeedsCheck() && r.Confirmed);

    private int PendingCount => _result.Rows.Count(Pending);

    /// <summary>확인 완료로 체크해 일치로 넘긴 건(강제 일치).</summary>
    private static bool ForcedOk(ReconcileRow r) => r.Status.NeedsCheck() && r.Confirmed;
    private int ForcedCount => _result.Rows.Count(ForcedOk);

    // 일치 목록 안에서 "확인 완료 건만 보기" 토글(일치 필터일 때만 보임)
    private Button? _forcedToggle;
    private int OkCount => _result.Rows.Count(AsOk);

    /// <summary>일정산 조회 화면 안에서 쓰는 모드(저장된 결과 엑셀을 보여 줌, '돌아가기' 없음).</summary>
    private readonly bool _lookup;
    private readonly Control? _lookupBar;

    /// <summary>조회 모드에서 여러 날짜를 합쳐 볼 때 끝 날짜(_date ~ _rangeEnd). 하루만 보면 null.</summary>
    private readonly DateOnly? _rangeEnd;

    /// <summary>여러 날짜를 합쳐 볼 때 각 행이 어느 날짜 결과 엑셀에서 왔는지(메모·확인 완료 저장용).</summary>
    private readonly Dictionary<ReconcileRow, DateOnly> _rowDay = new(ReferenceEqualityComparer.Instance);

    /// <summary>필터 탭·토글을 사용자가 바꿨을 때(조회 화면의 상태 고르기와 맞추기용).</summary>
    public event Action<IReadOnlySet<RowCategory>>? FilterChanged;

    /// <summary>
    /// 화면에 보이는 상태(행마다 정확히 하나). 확인 필요 건을 확인 완료로 체크하면 '일치 (확인 완료)'로 넘어간다.
    /// 상태 필터는 이 중 여러 개를 골라 보는 방식이고, 표 위 탭은 자주 쓰는 묶음이다.
    /// </summary>
    public enum RowCategory { 금액불일치, 세븐없음, 판매박사없음, 확인완료, 일치, 영원 }

    public static string CategoryText(RowCategory c) => c switch
    {
        RowCategory.금액불일치 => "금액 불일치",
        RowCategory.세븐없음 => "세븐 입고 이력 미존재",
        RowCategory.판매박사없음 => "판매박사 판매 전표 미존재",
        RowCategory.확인완료 => "일치 (확인 완료)",
        RowCategory.일치 => "일치",
        _ => "확인 불필요 (0원)",
    };

    public static RowCategory CategoryOf(ReconcileRow r) =>
        r.Status.NeedsCheck() && r.Confirmed ? RowCategory.확인완료 : r.Status switch
        {
            ReconcileStatus.금액다름 => RowCategory.금액불일치,
            ReconcileStatus.세븐에없음 => RowCategory.세븐없음,
            ReconcileStatus.판매박사에없음 => RowCategory.판매박사없음,
            ReconcileStatus.확인불필요0원 => RowCategory.영원,
            _ => RowCategory.일치,
        };

    public static readonly RowCategory[] AllCategories = Enum.GetValues<RowCategory>();
    private static readonly RowCategory[] CheckSet = [RowCategory.금액불일치, RowCategory.세븐없음, RowCategory.판매박사없음];
    private static readonly RowCategory[] OkSet = [RowCategory.확인완료, RowCategory.일치];
    private static readonly RowCategory[] ZeroSet = [RowCategory.영원];
    private static readonly RowCategory[] ForcedSet = [RowCategory.확인완료];

    /// <summary>지금 보이는 상태들.</summary>
    private HashSet<RowCategory> _cats = [.. CheckSet];

    /// <summary>지금 고른 상태들(조회 화면 상태 고르기용).</summary>
    public IReadOnlySet<RowCategory> Filter => _cats;

    /// <summary>그 상태의 건수(조회 화면 상태 고르기에 표시).</summary>
    public int CountOf(RowCategory c) => _result.Rows.Count(r => CategoryOf(r) == c);

    /// <param name="lookupBar">조회 모드에서 상단 왼쪽에 넣을 조회 조건 막대(null이면 일정산 수행 결과 모드).</param>
    /// <param name="rangeEnd">조회 모드에서 여러 날짜를 합쳐 볼 때 끝 날짜(date ~ rangeEnd). output.DayExcels에 날짜별 결과가 있어야 한다.</param>
    /// <param name="filter">처음 보여 줄 상태들. null이면 확인 필요(남은 건이 없으면 전체).</param>
    public ResultsView(AppHost host, MainForm shell, DateOnly date, DailyCloseOutput output, Control? lookupBar = null,
                       DateOnly? rangeEnd = null, IEnumerable<RowCategory>? filter = null)
    {
        _lookup = lookupBar is not null;
        _lookupBar = lookupBar;
        _rangeEnd = _lookup && rangeEnd is { } e && e > date ? e : null;
        _host = host;
        _shell = shell;
        _date = date;
        _output = output;
        _result = output.Result;
        _repo = new CloseRepository(host.Db);
        BackColor = AppStyle.PageBg;

        // 메모·확인 완료를 먼저 불러와야 건수(확인 필요/일치)가 맞다
        if (_rangeEnd is not null)
        {
            foreach (var de in output.DayExcels)
            {
                foreach (var r in de.Result.Rows) _rowDay[r] = de.Date;
                _repo.ApplyMemos(de.Date, de.Result.Rows);
            }
        }
        else _repo.ApplyMemos(_date, _result.Rows);

        if (filter is not null) _cats = [.. filter];
        else if (PendingCount == 0) _cats = [.. AllCategories];   // 남은 확인 필요 건이 없으면 기본 필터를 전체로

        Build();
        Load += (_, _) => FillGrid();
    }

    /// <summary>행이 속한 결과 날짜(메모·확인 완료 저장에 씀). 하루만 볼 때는 화면 날짜.</summary>
    private DateOnly RowDay(ReconcileRow r) => _rowDay.TryGetValue(r, out var d) ? d : _date;

    /// <summary>조회 화면의 상태 고르기로 필터를 바꾼다.</summary>
    public void SetFilter(IEnumerable<RowCategory> cats)
    {
        _grid.EndEdit();
        _cats = [.. cats];
        if (IsHandleCreated) FillGrid();
    }

    /// <summary>탭·토글로 필터를 바꾼다(조회 화면에도 알림).</summary>
    private void SetFilterFromUi(RowCategory[] cats)
    {
        _grid.EndEdit();
        _cats = [.. cats];
        FillGrid();
        FilterChanged?.Invoke(_cats);
    }

    private bool Is(RowCategory[] set) => _cats.SetEquals(set);

    private void Build()
    {
        var root = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 7, BackColor = AppStyle.PageBg };
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, _lookup ? 48 : 40));   // 상단바(조회 모드는 날짜 고르기)
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 84));   // 제목
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 104));  // 요약 카드
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 104));  // 금액 카드
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 54));   // 필터
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));   // 표
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 32));   // 하단 안내

        root.Controls.Add(BuildTopBar(), 0, 0);
        root.Controls.Add(BuildHeader(), 0, 1);
        root.Controls.Add(BuildSummary(), 0, 2);
        root.Controls.Add(BuildAmounts(), 0, 3);
        root.Controls.Add(BuildFilter(), 0, 4);
        root.Controls.Add(AppStyle.InCard(BuildGrid(), new Padding(1, 1, 1, 8)), 0, 5);
        root.Controls.Add(BuildBottom(), 0, 6);
        foreach (Control c in root.Controls) c.Margin = new Padding(0);

        Controls.Add(root);
    }

    /// <summary>한 줄짜리 표 레이아웃(행 높이를 꽉 채우도록 Percent 100 행을 넣는다).</summary>
    private static TableLayoutPanel Row(int columns)
    {
        var t = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = columns, RowCount = 1, Margin = new Padding(0) };
        t.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        return t;
    }

    private Control BuildTopBar()
    {
        var bar = Row(2);
        bar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        bar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

        var back = new Label
        {
            Text = "‹  일정산 수행으로 돌아가기", AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(0),
            Font = AppStyle.Font(10f), ForeColor = AppStyle.Pine, Cursor = Cursors.Hand,
        };
        back.Click += (_, _) => _shell.NavigateTo(NavKey.DailyClose);
        if (_lookupBar is not null) { _lookupBar.Anchor = AnchorStyles.Left; bar.Controls.Add(_lookupBar, 0, 0); }
        else bar.Controls.Add(back, 0, 0);

        var buttons = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.LeftToRight, WrapContents = false, Anchor = AnchorStyles.Right, Margin = new Padding(0) };
        var memo = AppStyle.SecondaryButton("메모를 엑셀에 반영");
        memo.AutoSize = false; memo.Height = 36; AppStyle.FitWidth(memo, 40); memo.Margin = new Padding(0, 0, 8, 0);
        memo.Click += (_, _) => Ui.RunSafe(this, _host.Log, "메모 엑셀 반영", () =>
        {
            // 날짜별 결과 엑셀 모두에 반영(열려 있는 엑셀이 있으면 먼저 안내)
            var targets = _output.DayExcels.Count > 0
                ? _output.DayExcels
                : [new DayExcel(_date, _output.ExcelPath, _result)];
            var locked = targets.FirstOrDefault(t => SmileStore.Core.IO.FileGuard.IsLocked(t.Path));
            if (locked is not null)
            {
                Ui.Warn(this, SmileStore.Core.IO.FileGuard.OpenFileMessage(locked.Path));
                return;
            }
            foreach (var t in targets)
            {
                ResultExcelWriter.UpdateMemos(t.Path, t.Result);
                _host.Log.Info($"확인메모 엑셀 반영: {t.Path} (메모 {t.Result.Rows.Count(r => r.Memo.Length > 0)}건)");
            }
            Ui.Info(this, $"확인메모를 날짜별 결과 엑셀 {targets.Count}개에 반영했습니다.");
        });
        buttons.Controls.Add(memo);

        var open = AppStyle.PineButton(_rangeEnd is null ? "결과 엑셀 열기" : "결과 엑셀 폴더 열기");
        open.AutoSize = false; open.Height = 36; open.Font = AppStyle.Font(10f, true); AppStyle.FitWidth(open, 44); open.Margin = new Padding(0);
        open.Click += (_, _) =>
        {
            if (_rangeEnd is null) Ui.OpenFile(_output.ExcelPath);
            else Ui.OpenFolder(Path.GetDirectoryName(Path.GetDirectoryName(_output.ExcelPath)) ?? _output.ExcelPath);   // 완료 폴더
        };
        buttons.Controls.Add(open);
        bar.Controls.Add(buttons, 1, 0);
        return bar;
    }

    private Control BuildHeader()
    {
        var flow = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, Padding = new Padding(0, 6, 0, 0) };
        var title = !_lookup ? $"기준 출고일 {DateText(_date)} 정산 결과"
            : _rangeEnd is { } end ? $"{DateText(_date)} ~ {DateText(end)} 일정산 결과"
            : $"{DateText(_date)} 일정산 결과";
        flow.Controls.Add(new Label { Text = title, AutoSize = true, Font = AppStyle.PageTitle(), ForeColor = AppStyle.TextPrimary, Margin = new Padding(0, 0, 0, 4) });
        var parts = new List<string>();
        if (_result.Period is { } per)
            parts.Add($"정산일 {per.SettleDate:M월 d일}  ·  판매박사 출고일 {per.PanFrom:M/d} ~ {per.PanTo:M/d}  ·  세븐 입고일 {per.SevFrom:M/d} ~ {per.SevTo:M/d}");
        if (_rangeEnd is not null)
            parts.Add($"날짜별 결과 엑셀 {_output.DayExcels.Count}개를 합쳐서 보여 줘요 (날짜 = 출고일, 판매박사 쪽이 없으면 입고일)");
        if (_output.PanmaeDbTime is { } dbt) parts.Add($"판매박사 DB {dbt:M월 d일 HH:mm} 기준");
        parts.Add(_lookup ? $"결과 엑셀 {(_rangeEnd is null ? "" : "마지막 ")}저장 {_output.RanAt:M월 d일 HH:mm}" : $"정산한 시각 {_output.RanAt:M월 d일 HH:mm}");
        var sub = string.Join("  ·  ", parts);
        flow.Controls.Add(new Label { Text = sub, AutoSize = true, Font = AppStyle.Font(9.5f), ForeColor = AppStyle.Faint, Margin = new Padding(1, 0, 0, 0) });
        return flow;
    }

    private Control BuildSummary()
    {
        var s = _result.Summary;
        var grid = Row(4);
        grid.Padding = new Padding(0, 4, 0, 8);
        for (int i = 0; i < 4; i++) grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 25));
        _checkCard = SummaryCard("확인 필요", PendingCount, AppStyle.TextPrimary, AppStyle.CardBg, AppStyle.CardBorder, true, out var checkNum);
        _checkNum = checkNum;
        grid.Controls.Add(_checkCard, 0, 0);
        grid.Controls.Add(SummaryCard("일치 (확인 완료 포함)", OkCount, AppStyle.OkGreenText, AppStyle.CardBg, AppStyle.CardBorder, true, out var okNum), 1, 0);
        _okNum = okNum;
        grid.Controls.Add(SummaryCard("확인 불필요 (0원)", s.ZeroCount, AppStyle.Faint, AppStyle.CardBg, AppStyle.CardBorder, true, out _), 2, 0);
        grid.Controls.Add(SummaryCard("전체", s.Total, AppStyle.TextPrimary, AppStyle.CardBg, AppStyle.CardBorder, false, out _), 3, 0);
        RefreshCounts();
        return grid;
    }

    private static Card SummaryCard(string label, int count, Color numColor, Color fill, Color edge, bool gap, out Label number)
    {
        var card = new Card { Dock = DockStyle.Fill, Margin = new Padding(0, 0, gap ? 12 : 0, 0), Padding = new Padding(18, 12, 18, 10) };
        card.FillColor = fill; card.EdgeColor = edge;
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2, Margin = new Padding(0) };
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 22));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.Controls.Add(new Label { Text = label, Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft, Font = AppStyle.Font(9.5f), ForeColor = AppStyle.TextSecondary, Margin = new Padding(0) }, 0, 0);
        var num = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.LeftToRight, WrapContents = false, Margin = new Padding(0) };
        number = new Label { Text = count.ToString("N0"), AutoSize = true, Font = AppStyle.Font(20f, true), ForeColor = numColor, Margin = new Padding(0) };
        num.Controls.Add(number);
        num.Controls.Add(new Label { Text = "건", AutoSize = true, Font = AppStyle.Font(11f), ForeColor = AppStyle.TextSecondary, Margin = new Padding(0, 15, 0, 0) });
        layout.Controls.Add(num, 0, 1);
        card.Controls.Add(layout);
        return card;
    }

    /// <summary>금액 카드 3장: 판매박사 합계 · 세븐 합계 · 차이(세븐-판매박사). 차이가 있으면 빨강, 없으면 초록.</summary>
    private Control BuildAmounts()
    {
        var s = _result.Summary;
        bool hasDiff = Math.Round(s.Diff) != 0;

        var grid = Row(3);
        grid.Padding = new Padding(0, 0, 0, 8);
        for (int i = 0; i < 3; i++) grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f / 3));
        var per = _result.Period;
        grid.Controls.Add(AmountCard("판매박사 합계", per is null ? "판매박사 판매 전표" : $"출고일 {per.PanFrom:M/d}~{per.PanTo:M/d}", s.PanSum, AppStyle.TextPrimary, AppStyle.CardBg, AppStyle.CardBorder, true), 0, 0);
        grid.Controls.Add(AmountCard("세븐 합계", per is null ? "세븐 입고 · 반품" : $"입고일 {per.SevFrom:M/d}~{per.SevTo:M/d}", s.SevSum, AppStyle.TextPrimary, AppStyle.CardBg, AppStyle.CardBorder, true), 1, 0);
        grid.Controls.Add(hasDiff
            ? AmountCard("차이 (세븐 − 판매박사)", "금액이 맞지 않아요", s.Diff, AppStyle.CheckRedText, AppStyle.CheckRedBg, AppStyle.CheckRedBorder, false)
            : AmountCard("차이 (세븐 − 판매박사)", "금액이 모두 맞아요", s.Diff, AppStyle.OkGreenText, AppStyle.OkGreenBg, AppStyle.OkGreenBorder, false), 2, 0);
        return grid;
    }

    private static Card AmountCard(string label, string hint, decimal amount, Color numColor, Color fill, Color edge, bool gap)
    {
        var card = new Card { Dock = DockStyle.Fill, Margin = new Padding(0, 0, gap ? 12 : 0, 0), Padding = new Padding(18, 12, 18, 10) };
        card.FillColor = fill; card.EdgeColor = edge;

        // 위: 항목 이름(왼쪽) + 짧은 설명(오른쪽), 아래: 금액(오른쪽 정렬, 크게)
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 2, Margin = new Padding(0) };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 55));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 45));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 22));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.Controls.Add(new Label
        {
            Text = label, Dock = DockStyle.Fill, AutoEllipsis = true, TextAlign = ContentAlignment.MiddleLeft,
            Font = AppStyle.Font(9.5f), ForeColor = AppStyle.TextSecondary, Margin = new Padding(0),
        }, 0, 0);
        layout.Controls.Add(new Label
        {
            Text = hint, Dock = DockStyle.Fill, AutoEllipsis = true, TextAlign = ContentAlignment.MiddleRight,
            Font = AppStyle.Font(9f), ForeColor = numColor == AppStyle.TextPrimary ? AppStyle.Faint : numColor, Margin = new Padding(0),
        }, 1, 0);
        var num = new Label
        {
            Text = $"{amount:N0}원", Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleRight,
            Font = AppStyle.Font(18f, true), ForeColor = numColor, Margin = new Padding(0),
        };
        layout.Controls.Add(num, 0, 1);
        layout.SetColumnSpan(num, 2);
        card.Controls.Add(layout);
        return card;
    }

    private Control BuildFilter()
    {
        var grid = Row(3);
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

        var s = _result.Summary;
        var tabs = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.LeftToRight, WrapContents = false, Anchor = AnchorStyles.Left, Margin = new Padding(0) };
        tabs.Controls.Add(FilterButton("check", $"확인 필요  {PendingCount}", CheckSet));
        tabs.Controls.Add(FilterButton("all", $"전체  {s.Total}", AllCategories));
        tabs.Controls.Add(FilterButton("ok", $"일치  {OkCount}", OkSet));
        tabs.Controls.Add(FilterButton("zero", $"0원  {s.ZeroCount}", ZeroSet));
        grid.Controls.Add(tabs, 0, 0);

        grid.Controls.Add(new Label
        {
            Text = "빨간 줄은 확인이 필요해요. 확인했으면 '확인 완료'에 체크하세요 → 일치로 넘어가요.",
            Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleRight, AutoEllipsis = true,
            Font = AppStyle.Font(9.5f), ForeColor = AppStyle.Faint, Margin = new Padding(0, 0, 12, 0),
        }, 1, 0);

        _forcedToggle = AppStyle.SecondaryButton($"확인 완료 건만 보기  {ForcedCount}");
        _forcedToggle.AutoSize = false; _forcedToggle.Height = 34; AppStyle.FitWidth(_forcedToggle, 40); _forcedToggle.Margin = new Padding(0);
        _forcedToggle.Anchor = AnchorStyles.Right;
        _forcedToggle.Click += (_, _) =>
        {
            bool on = !Is(ForcedSet);
            _host.Log.Info($"결과 화면: 일치 중 확인 완료 건만 보기 {(on ? "켬" : "끔")}");
            SetFilterFromUi(on ? ForcedSet : OkSet);
        };
        grid.Controls.Add(_forcedToggle, 2, 0);
        return grid;
    }

    private Button FilterButton(string key, string text, RowCategory[] set)
    {
        var b = AppStyle.SecondaryButton(text);
        b.AutoSize = false; b.Height = 34; AppStyle.FitWidth(b, 32, 80); b.Margin = new Padding(0, 0, 8, 0);
        b.Click += (_, _) => SetFilterFromUi(set);
        _filterButtons[key] = (b, set);
        return b;
    }

    private Control BuildGrid()
    {
        _grid.Dock = DockStyle.Fill;
        _grid.AllowUserToAddRows = false;
        _grid.AllowUserToDeleteRows = false;
        _grid.AllowUserToResizeRows = false;
        _grid.SelectionMode = DataGridViewSelectionMode.CellSelect;
        _grid.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill; // 폭은 비율(FillWeight)로 나눔
        _grid.EditMode = DataGridViewEditMode.EditOnEnter;
        AppStyle.StyleGrid(_grid);

        string[] headers = ["상태", "점포", "구분", "출고일", "입고일", "판매박사", "세븐", "차이", "참고", "확인메모 (원인/조치)"];
        float[] weights = [130, 200, 46, 54, 54, 85, 85, 80, 150, 200];
        int[] minWidths = [190, 140, 52, 64, 64, 92, 92, 86, 120, 170]; // 상태: '판매박사 판매 전표 미존재'가 한 줄에 들어가게
        for (int i = 0; i < headers.Length; i++)
        {
            var col = new DataGridViewTextBoxColumn
            {
                HeaderText = headers[i],
                FillWeight = weights[i],
                MinimumWidth = minWidths[i],
                ReadOnly = i != MemoCol,
                SortMode = DataGridViewColumnSortMode.Programmatic, // 머리글 클릭은 OnHeaderClick에서 값 기준으로 정렬
            };
            if (i is 5 or 6 or 7) col.DefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleRight;
            if (i is 2 or 3 or 4) col.DefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleCenter;
            if (i is 8 or MemoCol) col.DefaultCellStyle.WrapMode = DataGridViewTriState.True;
            _grid.Columns.Add(col);
        }
        _grid.Columns[0].HeaderCell.Style.Alignment = DataGridViewContentAlignment.MiddleLeft;
        _grid.Columns[1].HeaderCell.Style.Alignment = DataGridViewContentAlignment.MiddleLeft;
        _grid.Columns[8].HeaderCell.Style.Alignment = DataGridViewContentAlignment.MiddleLeft;
        _grid.Columns[MemoCol].HeaderCell.Style.Alignment = DataGridViewContentAlignment.MiddleLeft;

        // 확인 완료 : 확인 필요 건만 체크할 수 있음(다른 줄은 FillGrid에서 빈 칸으로 바꿈)
        var confirm = new DataGridViewCheckBoxColumn
        {
            HeaderText = "확인 완료",
            FillWeight = 56,
            MinimumWidth = 84,
            SortMode = DataGridViewColumnSortMode.Programmatic,
        };
        confirm.DefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleCenter;
        confirm.HeaderCell.Style.Alignment = DataGridViewContentAlignment.MiddleCenter;
        _grid.Columns.Add(confirm);
        _grid.CurrentCellDirtyStateChanged += (_, _) =>
        {
            // 체크는 누르는 즉시 저장(칸을 벗어날 때까지 기다리지 않음)
            if (_grid.CurrentCell?.ColumnIndex == ConfirmCol && _grid.IsCurrentCellDirty)
                _grid.CommitEdit(DataGridViewDataErrorContexts.Commit);
        };
        _grid.CellValueChanged += OnConfirmChanged;
        _grid.CellEndEdit += OnMemoEdited;
        _grid.ColumnHeaderMouseClick += OnHeaderClick;

        // 메모 삭제 : 줄에서 마우스 오른쪽 버튼 → "메모 삭제", 또는 줄을 고르고 Delete 키
        var menu = new ContextMenuStrip { Font = AppStyle.Font(10f) };
        var del = new ToolStripMenuItem("메모 삭제");
        del.Click += (_, _) => DeleteMemos(SelectedRows());
        menu.Items.Add(del);
        _grid.CellMouseDown += (_, e) =>
        {
            if (e.Button != MouseButtons.Right || e.RowIndex < 0 || e.ColumnIndex < 0) return;
            // 오른쪽 버튼을 누른 줄이 선택에 없으면 그 칸만 고른다
            var cell = _grid.Rows[e.RowIndex].Cells[e.ColumnIndex];
            if (!cell.Selected) { _grid.ClearSelection(); _grid.CurrentCell = cell; cell.Selected = true; }
            del.Enabled = SelectedRows().Any(r => r.Memo.Length > 0);
            menu.Show(Cursor.Position);
        };
        _grid.KeyDown += (_, e) =>
        {
            if (e.KeyCode != Keys.Delete || _grid.IsCurrentCellInEditMode) return;
            e.Handled = true;
            DeleteMemos(SelectedRows());
        };
        return _grid;
    }

    /// <summary>선택한 칸들이 속한 결과 행(중복 없이).</summary>
    private List<ReconcileRow> SelectedRows() =>
        _grid.SelectedCells.Cast<DataGridViewCell>()
            .Select(c => _grid.Rows[c.RowIndex].Tag as ReconcileRow)
            .OfType<ReconcileRow>()
            .Distinct()
            .ToList();

    private void DeleteMemos(List<ReconcileRow> rows)
    {
        _grid.EndEdit();
        var targets = rows.Where(r => r.Memo.Length > 0).ToList();
        if (targets.Count == 0)
        {
            Ui.Info(this, "고른 줄에 지울 메모가 없어요.");
            return;
        }
        var what = targets.Count == 1
            ? $"{targets[0].StoreName} ({targets[0].Kind}) 메모\n\n“{targets[0].Memo}”"
            : $"고른 {targets.Count}건의 메모";
        if (!Ui.Confirm(this, $"{what}\n\n이 메모를 지울까요? 지우면 되돌릴 수 없어요.")) return;

        Ui.RunSafe(this, _host.Log, "확인메모 삭제", () =>
        {
            foreach (var d in targets)
            {
                var old = d.Memo;
                _repo.DeleteMemo(RowDay(d), d);
                _host.Log.Info($"확인메모 삭제: 기준 출고일 {_date:yyyy-MM-dd} {d.StoreName}({d.StoreCode}) {d.Kind} " +
                               $"출고 {d.PanDate?.ToString("M/d") ?? "-"} 입고 {d.SevDate?.ToString("M/d") ?? "-"} — 지운 메모: {old}");
            }
            foreach (DataGridViewRow gr in _grid.Rows)
                if (gr.Tag is ReconcileRow d && targets.Contains(d)) gr.Cells[MemoCol].Value = "";
        });
    }

    // 머리글 정렬 상태 : -1이면 기본 순서(확인 필요 위로). 같은 머리글을 다시 누르면 오름 ↔ 내림.
    private int _sortCol = -1;
    private bool _sortAsc = true;

    private void OnHeaderClick(object? sender, DataGridViewCellMouseEventArgs e)
    {
        if (e.ColumnIndex < 0) return;
        _grid.EndEdit(); // 메모 입력 중이면 먼저 저장
        if (_sortCol == e.ColumnIndex) _sortAsc = !_sortAsc;
        else { _sortCol = e.ColumnIndex; _sortAsc = true; }
        FillGrid();
    }

    /// <summary>열별 정렬 기준 값(화면 글자가 아니라 실제 값 : 금액은 숫자, 날짜는 날짜).</summary>
    private static IComparable? SortKey(ReconcileRow r, int col) => col switch
    {
        0 => AsOk(r) ? (int)ReconcileStatus.일치 : r.Rank,
        1 => string.IsNullOrEmpty(r.StoreName) ? r.StoreCode : r.StoreName,
        2 => r.Kind.ToString(),
        3 => r.PanDate,
        4 => r.SevDate,
        5 => r.PanAmount,
        6 => r.SevAmount,
        7 => r.Diff,
        8 => r.Note,
        MemoCol => r.Memo,
        ConfirmCol => r.Status.NeedsCheck() ? (r.Confirmed ? 1 : 0) : null,
        _ => null,
    };

    private IEnumerable<ReconcileRow> Sorted(IEnumerable<ReconcileRow> rows)
    {
        if (_sortCol < 0) return rows;
        int col = _sortCol;
        // 빈 값은 오름·내림 모두 아래로
        var withValue = rows.Where(r => SortKey(r, col) is not (null or ""));
        var empty = rows.Where(r => SortKey(r, col) is null or "");
        var cmp = Comparer<IComparable?>.Create((a, b) =>
            a is string sa && b is string sb ? string.Compare(sa, sb, StringComparison.CurrentCulture) : Comparer<IComparable?>.Default.Compare(a, b));
        var ordered = _sortAsc
            ? withValue.OrderBy(r => SortKey(r, col), cmp)
            : withValue.OrderByDescending(r => SortKey(r, col), cmp);
        return ordered.Concat(empty);
    }

    /// <summary>고른 상태들에 드는 행(화면에 보이는 상태 기준 : 확인 완료로 넘긴 건은 '일치 (확인 완료)').</summary>
    private IEnumerable<ReconcileRow> Filtered() =>
        Sorted(_result.Rows.Where(r => _cats.Contains(CategoryOf(r))));

    private void FillGrid() => FillGrid(keepScroll: false);

    private void FillGrid(bool keepScroll)
    {
        int top = keepScroll ? _grid.FirstDisplayedScrollingRowIndex : -1;
        foreach (var (b, set) in _filterButtons.Values) AppStyle.SetToggle(b, Is(set));
        if (_forcedToggle is not null)
        {
            _forcedToggle.Visible = Is(OkSet) || Is(ForcedSet);   // 일치 목록에서만 쓰는 토글
            AppStyle.SetToggle(_forcedToggle, Is(ForcedSet));
        }
        _filling = true;

        foreach (DataGridViewColumn c in _grid.Columns)
            c.HeaderCell.SortGlyphDirection = c.Index != _sortCol ? SortOrder.None
                : _sortAsc ? SortOrder.Ascending : SortOrder.Descending;

        _grid.Rows.Clear();
        foreach (var d in Filtered())
        {
            int idx = _grid.Rows.Add(
                d.Status.NeedsCheck() && d.Confirmed ? "일치 (확인 완료)" : d.Status.ToDisplay(),
                string.IsNullOrEmpty(d.StoreName) ? d.StoreCode : $"{d.StoreName} ({d.StoreCode})",
                d.Kind.ToString(),
                d.PanDate?.ToString("M/d") ?? "",
                d.SevDate?.ToString("M/d") ?? "",
                d.PanAmount?.ToString("N0") ?? "",
                d.SevAmount?.ToString("N0") ?? "",
                d.Diff.ToString("N0"),
                d.Note,
                d.Memo,
                d.Confirmed);
            var row = _grid.Rows[idx];
            row.Tag = d;
            bool canConfirm = d.Status.NeedsCheck() && (d.PanDate is not null || d.SevDate is not null);
            if (!canConfirm)
                row.Cells[ConfirmCol] = new DataGridViewTextBoxCell { Value = "" }; // 체크할 일 없는 줄은 빈 칸
            row.Cells[ConfirmCol].ReadOnly = !canConfirm;
            if (d.Status.NeedsCheck() && d.Confirmed)
            {
                // 확인 완료 = 일치로 관리. 원래 상태는 칸에 마우스를 올리면 보인다
                row.DefaultCellStyle.BackColor = AppStyle.OkGreenBg;
                row.Cells[0].Style.ForeColor = AppStyle.OkGreenText;
                row.Cells[0].Style.Font = AppStyle.Font(10f, true);
                row.Cells[0].ToolTipText = $"원래 상태 : {d.Status.ToDisplay()}";
            }
            else if (d.Status.NeedsCheck())
            {
                row.DefaultCellStyle.BackColor = AppStyle.CheckRedBg;
                row.Cells[0].Style.ForeColor = AppStyle.CheckRedText;
                row.Cells[0].Style.Font = AppStyle.Font(10f, true);
                row.Cells[MemoCol].Style.BackColor = AppStyle.MemoYellow;
            }
            else if (d.Status == ReconcileStatus.확인불필요0원)
            {
                row.DefaultCellStyle.ForeColor = AppStyle.Faint;
            }
        }
        _filling = false;
        if (top >= 0 && _grid.Rows.Count > 0)
            _grid.FirstDisplayedScrollingRowIndex = Math.Min(top, _grid.Rows.Count - 1); // 체크한 뒤에도 보던 자리 그대로
    }

    private bool _filling; // 표를 채우는 동안에는 체크 변경 이벤트를 무시

    private void OnConfirmChanged(object? sender, DataGridViewCellEventArgs e)
    {
        if (_filling || e.ColumnIndex != ConfirmCol || e.RowIndex < 0) return;
        var row = _grid.Rows[e.RowIndex];
        if (row.Tag is not ReconcileRow d || !d.Status.NeedsCheck()) return;
        bool on = row.Cells[ConfirmCol].Value is true;
        if (on == d.Confirmed) return;
        Ui.RunSafe(this, _host.Log, "확인 완료 저장", () =>
        {
            _repo.SetConfirmed(RowDay(d), d, on);
            _host.Log.Info($"확인 완료 {(on ? "체크" : "해제")}: {d.StoreName}({d.StoreCode}) {d.Kind} " +
                           $"출고 {d.PanDate?.ToString("M/d") ?? "-"} 입고 {d.SevDate?.ToString("M/d") ?? "-"}");
        });
        // 건수·색을 다시 맞추고, 확인 필요 목록이면 그 줄은 일치로 넘어가 빠진다(이벤트 안에서 표를 바로 다시 채우지 않게 미룸)
        BeginInvoke(() => { RefreshCounts(); FillGrid(keepScroll: true); });
    }

    /// <summary>확인 필요·일치 건수(요약 카드, 필터 버튼)를 지금 확인 완료 상태로 다시 센다.</summary>
    private void RefreshCounts()
    {
        int pending = PendingCount, ok = OkCount;
        if (_checkNum is not null) _checkNum.Text = pending.ToString("N0");
        if (_okNum is not null) _okNum.Text = ok.ToString("N0");
        if (_checkCard is not null && _checkNum is not null)
        {
            bool any = pending > 0;
            _checkCard.FillColor = any ? AppStyle.CheckRedBg : AppStyle.CardBg;
            _checkCard.EdgeColor = any ? AppStyle.CheckRedBorder : AppStyle.CardBorder;
            _checkNum.ForeColor = any ? AppStyle.CheckRedText : AppStyle.TextPrimary;
            _checkCard.Invalidate(true);
        }
        if (_filterButtons.TryGetValue("check", out var cb)) { cb.Button.Text = $"확인 필요  {pending}"; AppStyle.FitWidth(cb.Button, 32, 80); }
        if (_filterButtons.TryGetValue("ok", out var ob)) { ob.Button.Text = $"일치  {ok}"; AppStyle.FitWidth(ob.Button, 32, 80); }
        if (_forcedToggle is not null) { _forcedToggle.Text = $"확인 완료 건만 보기  {ForcedCount}"; AppStyle.FitWidth(_forcedToggle, 40); }
    }

    private void OnMemoEdited(object? sender, DataGridViewCellEventArgs e)
    {
        if (e.ColumnIndex != MemoCol || e.RowIndex < 0) return;
        var row = _grid.Rows[e.RowIndex];
        if (row.Tag is not ReconcileRow d) return;
        var memo = Convert.ToString(row.Cells[MemoCol].Value) ?? "";
        d.Memo = memo;
        Ui.RunSafe(this, _host.Log, "확인메모 저장", () =>
        {
            _repo.SaveMemo(RowDay(d), d, memo);
            _host.Log.Info($"확인메모 저장: 기준 출고일 {_date:yyyy-MM-dd} {d.StoreName}({d.StoreCode}) {d.Kind} " +
                           $"출고 {d.PanDate?.ToString("M/d") ?? "-"} 입고 {d.SevDate?.ToString("M/d") ?? "-"} — {(memo.Length == 0 ? "(지움)" : memo)}");
        });
    }

    private Control BuildBottom()
    {
        return new Label
        {
            Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft,
            Font = AppStyle.Font(9f), ForeColor = AppStyle.Faint, Padding = new Padding(4, 0, 0, 0),
            Text = $"메모는 자동으로 저장돼요. 지우려면 줄에서 오른쪽 버튼 → 메모 삭제(또는 Delete 키).   결과 엑셀은 날짜별로 완료 폴더에 있어요{DayRange()}",
        };
    }

    private string DayRange()
    {
        var days = _output.DayExcels.Select(x => x.Date).OrderBy(d => d).ToList();
        return days.Count switch
        {
            0 => $" ({_date:yyyy-MM-dd})",
            1 => $" ({days[0]:yyyy-MM-dd})",
            _ => $" ({days[0]:yyyy-MM-dd} ~ {days[^1]:yyyy-MM-dd}, {days.Count}개)",
        };
    }

    private static string DateText(DateOnly d)
    {
        var dow = d.DayOfWeek switch
        {
            DayOfWeek.Monday => "월", DayOfWeek.Tuesday => "화", DayOfWeek.Wednesday => "수",
            DayOfWeek.Thursday => "목", DayOfWeek.Friday => "금", DayOfWeek.Saturday => "토", _ => "일",
        };
        return $"{d.Month}월 {d.Day}일 ({dow})";
    }
}
