using SmileStore.App.Controls;
using SmileStore.App.Forms;
using SmileStore.Core.DailyClose;
using SmileStore.Core.Excel;
using SmileStore.Core.Firebird;
using SmileStore.Core.Portal;
using SmileStore.Core.Reconcile;
using SmileStore.Core.Storage;

namespace SmileStore.App.Views;

/// <summary>
/// 일정산 결과 화면(아티팩트 ② 기준). 셸 안에서 열리며 '일정산으로 돌아가기'로 준비 화면으로 간다.
/// 요약 카드 + 금액 + 필터 탭 + 결과 표("결과"·"처리" 두 칸, 확인 필요 건 상단·빨강, 확인메모 입력).
/// UI 점검 2026-12-15 : 비상 정산 띠, 표 위 사용 안내·[고른 줄 자세히 보기], 처리 칸을 눌러도 그 줄이 바로 사라지지 않게(탭을 바꿀 때 정리),
/// 돌아가기·엑셀 저장을 흰 버튼으로, 칸 최소 폭 줄임.
/// </summary>
public sealed class ResultsView : UserControl
{
    private readonly AppHost _host;
    private readonly MainForm _shell;
    private readonly DateOnly _date;
    private readonly DailyCloseOutput _output;
    private ReconcileResult _result;   // 다른 날 건과 연결하면 줄이 바뀜
    private readonly CloseRepository _repo;
    // 포탈에 입고를 넣은 건 : (앞자리 0 뺀 점포코드, 입고일 = 출고일) → 마지막으로 넣은 시각 (requirement 5.8 "기록")
    private readonly Dictionary<(string Store, DateOnly Date), PortalInputRepository.InputMark> _portalInputs = new();

    private readonly AntTable _grid = new() { MultipleRows = true };   // AntdUI 표 (2026-12-17), 메모 삭제는 여러 줄 고르기
    private readonly Dictionary<string, (FilterChip Chip, RowCategory[] Set)> _filterButtons = new();
    // 칸 (2026-12-13 : 한 칸이던 "상태"를 "대사 결과"·"처리" 두 칸으로 나눔, requirement 5.7)
    // 2026-12-16 개선안 : 결과 · 점포(이름+코드) · 구분 · 출고 → 입고(+참고) · 판매박사 · 세븐 · 차이 · 처리. 메모는 오른쪽 상세 칸에서
    private const int ResultCol = 0;
    private const int StoreCol = 1;
    private const int KindCol = 2;
    private const int DatesCol = 3;
    private const int PanCol = 4;
    private const int SevCol = 5;
    private const int DiffCol = 6;
    private const int PrintCol = 7;     // 출력 : 판매박사 거래명세서 인쇄 여부 (2026-12-17 사용자 요청)
    private const int SameDayCol = 8;   // 같은 날 : 같은 점포 같은 날짜에 반대 구분(입고↔반품) 건이 있는지 (2026-12-17 사용자 요청)
    private static readonly string[] Headers = ["결과", "점포", "구분", "출고 → 입고", "판매박사", "세븐", "차이", "출력", "같은 날"];
    // 처리 칸은 없앰(2026-12-17 사용자 요청 : 처리는 오른쪽 상세 칸 [처리함으로 표시]로). 처리한 줄은 결과 칩에 ✓
    private const int ProcessCol = -1;

    private readonly CloseSidePanel _side = new();
    private readonly Control? _storeBox;

    /// <summary>처리·연결로 확인 필요 건수가 바뀌었을 때(조회 화면 날짜 띠를 다시 그리게).</summary>
    public event Action? CountsChanged;

    // 요약 카드 숫자(확인 완료 체크 때 바로 다시 셈)
    private Card? _checkCard;
    private Label? _checkTag, _checkNum, _checkHint;

    // 표 위 사용 안내 한 줄. 처리 칸을 누른 직후에는 잠깐(6초) 무엇이 바뀌었는지 알려 준다
    private readonly Label _tableHint = new()
    {
        Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft, AutoEllipsis = true,
        Font = AppStyle.Font(10.5f), ForeColor = AppStyle.TextSecondary, Margin = new Padding(0), Padding = new Padding(2, 0, 0, 0),
    };
    // 평소에는 비워 둠 (2026-12-17 사용자 요청 : "줄을 누르면 오른쪽에서 메모를…" 설명 없앰). 연결·처리함 알림만 잠깐 보임
    private const string TableHintText = "";
    private readonly System.Windows.Forms.Timer _hintTimer = new() { Interval = 6000 };

    // 화면 머리의 줄 바꿈 글(설명·비상 띠) : 화면 폭에 맞춰 MaximumSize를 정한다
    private readonly List<Control> _wrapLabels = [];
    // 조회 조건 카드 안의 줄 바꿈 글(카드 여백만큼 좁게)
    private readonly List<Control> _cardWrapLabels = [];

    /// <summary>조회 모드의 점포 거르기 글(카드에 "점포 '…'"로 보임). 없으면 null.</summary>
    private readonly string? _storeFilter;

    /// <summary>확인 필요(남은 건) : 결과가 확인 필요이면서 처리가 아직 없는 건.</summary>
    private static bool Pending(ReconcileRow r) => ProcessOf(r) == RowCategory.확인전;
    private int PendingCount => _result.Rows.Count(Pending);

    /// <summary>처리함 : 확인 완료 + 포탈에 넣음.</summary>
    private static bool Processed(ReconcileRow r) => ProcessOf(r) is RowCategory.확인완료 or RowCategory.포탈입력;
    private int ProcessedCount => _result.Rows.Count(Processed);

    /// <summary>일정산 조회 화면 안에서 쓰는 모드(DB에 저장된 결과를 보여 줌, '돌아가기' 없음).</summary>
    private readonly bool _lookup;
    private readonly Control? _lookupBar;

    /// <summary>조회 모드에서 여러 날짜를 합쳐 볼 때 끝 날짜(_date ~ _rangeEnd). 하루만 보면 null.</summary>
    private readonly DateOnly? _rangeEnd;

    /// <summary>여러 날짜를 합쳐 볼 때 각 행이 어느 날짜 결과에서 왔는지(메모·확인 완료 저장용).</summary>
    private readonly Dictionary<ReconcileRow, DateOnly> _rowDay = new(ReferenceEqualityComparer.Instance);

    /// <summary>필터 탭을 사용자가 바꿨을 때(조회 화면의 상태 고르기와 맞추기용).</summary>
    public event Action<IReadOnlySet<RowCategory>>? FilterChanged;

    /// <summary>
    /// 고를 수 있는 항목 = 대사 결과 5개 + 처리 3개 (2026-12-13, requirement 5.7).
    /// 대사 결과는 엔진 판정 그대로(사람이 바꾸지 않음), 처리는 사람이 한 일(확인 필요 건에만 있음).
    /// 필터는 두 묶음을 모두 만족하는 줄 : 대사 결과가 고른 것 중 하나이고, 처리가 있는 줄은 처리도 고른 것 중 하나.
    /// 처리를 하나도 고르지 않으면 처리와 관계없이 보여 준다.
    /// </summary>
    public enum RowCategory { 금액불일치, 세븐없음, 판매박사없음, 일치, 영원, 확인전, 확인완료, 포탈입력 }

    public static readonly RowCategory[] ResultCategories = [RowCategory.금액불일치, RowCategory.세븐없음, RowCategory.판매박사없음, RowCategory.일치, RowCategory.영원];
    public static readonly RowCategory[] ProcessCategories = [RowCategory.확인전, RowCategory.확인완료, RowCategory.포탈입력];
    public static readonly RowCategory[] AllCategories = Enum.GetValues<RowCategory>();
    public static bool IsProcess(RowCategory c) => c >= RowCategory.확인전;

    public static string CategoryText(RowCategory c) => c switch
    {
        RowCategory.금액불일치 => "금액 불일치",
        // 화면 글은 쉬운 말로(UI 점검 2026-12-15 : "미존재" → "없음", 처리는 "확인 필요"·"처리함"만). Core의 ToDisplay·엑셀은 그대로
        RowCategory.세븐없음 => "세븐 입고 없음",
        RowCategory.판매박사없음 => "판매박사 전표 없음",
        RowCategory.일치 => "일치",
        RowCategory.영원 => "확인 불필요 (0원)",
        RowCategory.확인전 => "확인 필요",
        RowCategory.확인완료 => "처리함",
        _ => "포탈에 넣음",
    };

    /// <summary>대사 결과 (엔진 판정 그대로).</summary>
    public static RowCategory ResultOf(ReconcileRow r) => r.Status switch
    {
        ReconcileStatus.금액다름 => RowCategory.금액불일치,
        ReconcileStatus.세븐에없음 => RowCategory.세븐없음,
        ReconcileStatus.판매박사에없음 => RowCategory.판매박사없음,
        ReconcileStatus.확인불필요0원 => RowCategory.영원,
        _ => RowCategory.일치,
    };

    /// <summary>처리 (확인 필요 건만, 아니면 null). 확인 완료 > 포탈에 넣음 > 확인 전.</summary>
    public static RowCategory? ProcessOf(ReconcileRow r) =>
        !r.Status.NeedsCheck() ? null
        : r.Confirmed ? RowCategory.확인완료
        : IsPortalInput(r) ? RowCategory.포탈입력
        : RowCategory.확인전;

    /// <summary>필터에 드는 줄인지.</summary>
    public static bool Matches(ReconcileRow r, IReadOnlySet<RowCategory> cats)
    {
        if (!cats.Contains(ResultOf(r))) return false;
        if (ProcessOf(r) is not { } p) return true;
        return !cats.Any(IsProcess) || cats.Contains(p);
    }

    // 표 위 탭 (requirement 5.7) : 확인할 건 / 처리한 건 / 일치 / 0원 / 전체
    private static readonly RowCategory[] CheckRes = [RowCategory.금액불일치, RowCategory.세븐없음, RowCategory.판매박사없음];
    private static readonly RowCategory[] PendingSet = [.. CheckRes, RowCategory.확인전];
    private static readonly RowCategory[] ProcessedSet = [.. CheckRes, RowCategory.확인완료, RowCategory.포탈입력];
    private static readonly RowCategory[] OkSet = [RowCategory.일치];
    private static readonly RowCategory[] ZeroSet = [RowCategory.영원];

    /// <summary>지금 보이는 항목들.</summary>
    private HashSet<RowCategory> _cats = [.. PendingSet];

    /// <summary>지금 고른 항목들(조회 화면 상태 고르기용).</summary>
    public IReadOnlySet<RowCategory> Filter => _cats;

    /// <summary>그 항목의 건수(조회 화면 상태 고르기에 표시).</summary>
    public int CountOf(RowCategory c) => IsProcess(c) ? _result.Rows.Count(r => ProcessOf(r) == c) : _result.Rows.Count(r => ResultOf(r) == c);

    /// <param name="lookupBar">조회 모드에서 머리 아래에 넣을 날짜 띠(null이면 일정산 수행 결과 모드).</param>
    /// <param name="storeBox">조회 모드에서 머리 오른쪽에 넣을 점포 찾기 칸.</param>
    /// <param name="rangeEnd">조회 모드에서 여러 날짜를 합쳐 볼 때 끝 날짜(date ~ rangeEnd). output.Days에 날짜별 결과가 있어야 한다.</param>
    /// <param name="filter">처음 보여 줄 상태들. null이면 확인 필요(남은 건이 없으면 전체).</param>
    public ResultsView(AppHost host, MainForm shell, DateOnly date, DailyCloseOutput output, Control? lookupBar = null,
                       DateOnly? rangeEnd = null, IEnumerable<RowCategory>? filter = null, string? storeFilter = null, Control? storeBox = null)
    {
        _storeBox = storeBox;
        _lookup = lookupBar is not null;
        _lookupBar = lookupBar;
        _storeFilter = string.IsNullOrWhiteSpace(storeFilter) ? null : storeFilter.Trim();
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
            foreach (var de in output.Days)
            {
                foreach (var r in de.Result.Rows) _rowDay[r] = de.Date;
                _repo.ApplyMemos(de.Date, de.Result.Rows);
            }
        }
        else _repo.ApplyMemos(_date, _result.Rows);
        LoadPortalInputs();

        if (filter is not null) _cats = [.. filter];
        else if (PendingCount == 0) _cats = [.. AllCategories];   // 확인할 건이 없으면 기본 필터를 전체로

        Build();
        Load += (_, _) => FillGrid();
    }

    /// <summary>행이 속한 결과 날짜(메모·확인 완료 저장에 씀). 하루만 볼 때는 화면 날짜.</summary>
    private DateOnly RowDay(ReconcileRow r) => _rowDay.TryGetValue(r, out var d) ? d : _date;

    /// <summary>조회 화면의 상태 고르기로 필터를 바꾼다.</summary>
    public void SetFilter(IEnumerable<RowCategory> cats)
    {
        _cats = [.. cats];
        if (IsHandleCreated) FillGrid();
    }

    /// <summary>탭·토글로 필터를 바꾼다(조회 화면에도 알림).</summary>
    private void SetFilterFromUi(RowCategory[] cats)
    {
        _cats = [.. cats];
        FillGrid();
        FilterChanged?.Invoke(_cats);
    }

    private bool Is(RowCategory[] set) => _cats.SetEquals(set);

    /// <summary>
    /// 화면 배치 (2026-12-16 사용자 요청 : 아티팩트 개선안 모양) :
    /// 머리(작은 경로 · 큰 제목 · 정산 정보 / 오른쪽 점포 찾기·엑셀) → (조회) 날짜 띠 / 비상 띠 →
    /// 요약 숫자 4칸 → 왼쪽 표 카드(필터 칩 + 표) · 오른쪽 상세 칸.
    /// </summary>
    private void Build()
    {
        var root = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 4, BackColor = AppStyle.PageBg, Padding = new Padding(0, 0, 0, 4) };
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));       // 머리
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));       // 날짜 띠 / 비상 띠
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 112));  // 요약 숫자 4칸
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));   // 표 + 상세

        root.Controls.Add(BuildTopBar(), 0, 0);
        root.Controls.Add(BuildHeader(), 0, 1);
        root.Controls.Add(BuildSummary(), 0, 2);
        root.Controls.Add(BuildMain(), 0, 3);
        foreach (Control c in root.Controls) c.Margin = new Padding(0);

        _tableHint.Text = TableHintText;
        _hintTimer.Tick += (_, _) => { _hintTimer.Stop(); _tableHint.Text = TableHintText; _tableHint.ForeColor = AppStyle.Faint; };
        Disposed += (_, _) => _hintTimer.Dispose();
        bool queued = false;
        void QueueFit()
        {
            if (!IsHandleCreated) { FitWrapLabels(); return; }
            if (queued) return;
            queued = true;
            BeginInvoke(() =>
            {
                queued = false;
                FitWrapLabels();
                foreach (var c in _wrapLabels) { c.Parent?.PerformLayout(); c.Parent?.Parent?.PerformLayout(); }
                root.PerformLayout();
            });
        }
        Resize += (_, _) => QueueFit();
        HandleCreated += (_, _) => QueueFit();

        Controls.Add(root);
        FitWrapLabels();
    }

    /// <summary>머리의 정산 정보·비상 띠가 화면 폭을 넘지 않고 줄을 바꾸게 한다.</summary>
    private void FitWrapLabels()
    {
        int w = Math.Max(300, ClientSize.Width - 16);
        foreach (var l in _wrapLabels) l.MaximumSize = new Size(l is FlowLayoutPanel ? w : Math.Max(300, ClientSize.Width - 16), 0);
    }

    /// <summary>한 줄짜리 표 레이아웃(행 높이를 꽉 채우도록 Percent 100 행을 넣는다).</summary>
    private static TableLayoutPanel Row(int columns)
    {
        var t = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = columns, RowCount = 1, Margin = new Padding(0) };
        t.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        return t;
    }

    /// <summary>머리 : 왼쪽 작은 경로·큰 제목·정산 정보, 오른쪽 (조회) 점포 찾기 · [엑셀로 저장].</summary>
    private Control BuildTopBar()
    {
        // 위 줄 : 작은 경로·큰 제목 | 버튼들, 아래 줄 : 정산 정보(화면 폭 전체 — 좁은 화면에서 여러 줄로 늘어나지 않게)
        var bar = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 2, RowCount = 2, Margin = new Padding(0), Padding = new Padding(0, 4, 0, 6) };
        bar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        bar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

        var left = new FlowLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, FlowDirection = FlowDirection.TopDown, WrapContents = false, Anchor = AnchorStyles.Left | AnchorStyles.Bottom, Margin = new Padding(0) };
        left.Controls.Add(new Label { Text = _lookup ? "일정산  ›  조회" : "일정산  ›  결과", AutoSize = true, Font = AppStyle.Font(10f, true), ForeColor = AppStyle.TextSecondary, Margin = new Padding(0, 0, 0, 2) });
        var title = new Label { Text = TitleText(), AutoSize = true, Font = AppStyle.Font(20f, true), ForeColor = AppStyle.TextPrimary, Margin = new Padding(0) };
        left.Controls.Add(title);
        bar.Controls.Add(left, 0, 0);
        // 출고·입고 기간·판매박사 자료·정산 시각 줄은 없애고(2026-12-17 사용자 요청 : 상세 칸 자리 확보) 제목 풍선 글로만
        _metaTip.SetToolTip(title, string.Join("\n", MetaParts()));
        // 점포로 걸러 볼 때만 짧게 한 줄
        if (_storeFilter is not null && MetaParts().LastOrDefault() is { } storePart)
        {
            var sl = new Label { Text = storePart, AutoSize = true, Font = AppStyle.Font(10f), ForeColor = AppStyle.TextSecondary, Margin = new Padding(0, 2, 0, 0) };
            bar.Controls.Add(sl, 0, 1);
            bar.SetColumnSpan(sl, 2);
        }

        var buttons = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.LeftToRight, WrapContents = false, Anchor = AnchorStyles.Right | AnchorStyles.Bottom, Margin = new Padding(16, 0, 0, 0) };
        if (!_lookup)
        {
            var back = AppStyle.SecondaryButton("‹  돌아가기");
            back.AutoSize = false; back.Height = 44; AppStyle.FitWidth(back, 40, 110); back.Margin = new Padding(0, 0, 8, 0);
            back.Click += (_, _) => _shell.NavigateTo(NavKey.DailyClose);
            buttons.Controls.Add(back);
        }
        if (_storeBox is not null)
        {
            _storeBox.Width = 250; _storeBox.Height = 44; _storeBox.Margin = new Padding(0, 0, 8, 0);
            buttons.Controls.Add(_storeBox);
        }
        var excel = AppStyle.SecondaryButton("엑셀로 저장");
        excel.AutoSize = false; excel.Height = 44; AppStyle.FitWidth(excel, 44); excel.Margin = new Padding(0, 0, 8, 0);
        excel.Click += (_, _) => Ui.RunSafe(this, _host.Log, "결과 엑셀 저장", SaveExcel);
        buttons.Controls.Add(excel);
        // 기사별 보고서 (2026-12-17 사용자 결정) : 보고 있는 기간의 확인할 건을 기사별로 바로 인쇄
        var report = AppStyle.SecondaryButton("기사별 보고서");
        report.AutoSize = false; report.Height = 44; AppStyle.FitWidth(report, 44); report.Margin = new Padding(0, 0, 8, 0);
        report.Click += async (_, _) => await PrintDriverReport(report);
        buttons.Controls.Add(report);
        bar.Controls.Add(buttons, 1, 0);
        return bar;
    }

    /// <summary>큰 제목 : 결과 모드·하루 = "12월 14일 (일) 정산 결과", 여러 날짜 = "12월 1일 ~ 14일 결과".</summary>
    private string TitleText()
    {
        if (_rangeEnd is { } end)
            return end.Month == _date.Month ? $"{_date.Month}월 {_date.Day}일 ~ {end.Day}일 결과" : $"{_date:M월 d일} ~ {end:M월 d일} 결과";
        return $"{DateText(_date)} 정산 결과";
    }

    /// <summary>제목 아래 정산 정보(기간·정산한 시각·점포 거르기).</summary>
    private readonly AntTip _metaTip = new() { AutoPopDelay = 15000, InitialDelay = 300 };   // AntdUI 풍선 (2026-12-17)

    private List<string> MetaParts()
    {
        var parts = new List<string>();
        if (_result.Period is { } per)
        {
            parts.Add($"판매박사 출고 {per.PanFrom:M월 d일} ~ {per.PanTo:M월 d일}");
            parts.Add($"세븐 입고 {per.SevFrom:M월 d일} ~ {per.SevTo:M월 d일}" + (per.SevFetchTo > per.SevTo ? $" (늦은 입력은 {per.SevFetchTo:M월 d일}까지 봄)" : ""));
        }
        if (_rangeEnd is not null) parts.Add($"결과 있는 날 {_output.Days.Count}일을 합쳐 보여 줘요");
        if (!_output.PanmaeEmergency && _output.PanmaeDbTime is { } dbt) parts.Add($"판매박사 자료 {dbt:M월 d일 HH:mm} 기준");
        parts.Add($"{(_rangeEnd is null ? "" : "마지막 ")}정산 {_output.RanAt:M월 d일 HH:mm}");
        if (_storeFilter is { } s)
        {
            int stores = _result.Rows.Select(r => r.StoreCode).Distinct().Count();
            parts.Add(stores == 0 ? $"점포 ‘{s}’ : 맞는 점포 없음" : $"점포 ‘{s}’ {stores}곳");
        }
        return parts;
    }

    /// <summary>
    /// 지금 보고 있는 결과(프로그램 DB의 결과·확인메모)를 엑셀 1개로 저장하고 연다(2026-12-11 : 엑셀은 DB 결과를 보여 주는 양식).
    /// 저장 위치 : 완료\일정산결과_날짜.xlsx (같은 이름이 있으면 새로 덮어씀)
    /// </summary>
    private void SaveExcel()
    {
        string name, scope;
        if (!_lookup)
        {
            name = $"일정산결과_{_date:yyyy-MM-dd}_누적";
            scope = $"기준 출고일 {DateText(_date)} 정산 전체 (그달 1일부터 누적)";
        }
        else if (_rangeEnd is { } end)
        {
            name = $"일정산결과_{_date:yyyy-MM-dd}~{end:yyyy-MM-dd}";
            scope = $"{DateText(_date)} ~ {DateText(end)} 건";
        }
        else
        {
            name = $"일정산결과_{_date:yyyy-MM-dd}";
            scope = $"{DateText(_date)} 건";
        }
        var path = Path.Combine(_host.DoneDir, name + ".xlsx");
        try
        {
            ResultExcelWriter.Write(path, _result, _output.PanmaeDbTime, scope);
        }
        catch (IOException ex) when (SmileStore.Core.IO.FileGuard.IsLocked(path))
        {
            _host.Log.Warn($"결과 엑셀 저장 실패(파일 열림): {ex.Message}");
            Ui.Warn(this, SmileStore.Core.IO.FileGuard.OpenFileMessage(path));
            return;
        }
        _host.Log.Info($"결과 엑셀 저장: {path} ({_result.Rows.Count}건, 메모 {_result.Rows.Count(r => r.Memo.Length > 0)}건)");
        Ui.OpenFile(path);
    }

    /// <summary>
    /// [기사별 보고서] (2026-12-17 사용자 결정, requirement 5.7) : 화면 제목의 기간(점포로 거르면 그 점포)의 확인할 건을
    /// 판매박사 매장 담당 기사별로 묶어 인쇄 창을 띄운다. 필터 칩과 관계없이 늘 확인할 건(처리 전)만.
    /// </summary>
    private async Task PrintDriverReport(Control button)
    {
        var rows = _result.Rows.Where(DriverReport.IsPending).ToList();
        if (rows.Count == 0)
        {
            Ui.Info(this, "이 기간에는 확인할 건이 없어요.\n(처리함으로 표시한 건은 보고서에 나오지 않아요)");
            return;
        }
        DateOnly from = _lookup ? _date : _result.Period?.PanFrom ?? new DateOnly(_date.Year, _date.Month, 1);
        DateOnly to = _lookup ? _rangeEnd ?? _date : _date;
        _host.Log.Info($"기사별 보고서: {from:yyyy-MM-dd} ~ {to:yyyy-MM-dd} 확인할 건 {rows.Count}건" + (_storeFilter is { } sf ? $", 점포 '{sf}'" : ""));
        button.Enabled = false;
        Cursor = Cursors.WaitCursor;
        try
        {
            var data = await Task.Run(() => BuildDriverReport(rows, from, to));
            if (IsDisposed) return;
            Cursor = Cursors.Default;
            _host.Log.Info($"기사별 보고서: 기사 {data.Pages.Count}명, 넣은 건 {data.CaseCount}건" + (data.Warning is { } w ? $" ({w})" : ""));
            if (data.CaseCount == 0)
            {
                Ui.Info(this, $"이 기간의 확인할 건은 모두 출고한 지 {DriverReport.RecentDays}일이 안 된 세븐 입고 없음 건이라 보고서에 넣지 않았어요.\n" +
                              "점주가 아직 입고를 입력하지 않았을 수 있어요.");
                return;
            }
            Printing.DriverReportPrinter.Show(FindForm(), data, _host.Settings, _host.Log);
        }
        catch (InvalidOperationException ex)
        {
            _host.Log.Warn($"기사별 보고서: {ex.Message.Replace('\n', ' ')}");
            Ui.Warn(this, ex.Message);
        }
        catch (Exception ex)
        {
            _host.Log.Error("기사별 보고서", ex);
            Ui.Warn(this, "기사별 보고서를 만들지 못했어요.\n다시 해 보고, 또 생기면 왼쪽 메뉴 [문제 기록] 화면을 사진 찍어 보내 주세요.");
        }
        finally
        {
            if (!IsDisposed) { Cursor = Cursors.Default; button.Enabled = true; }
        }
    }

    /// <summary>
    /// 보고서 자료 모으기(뒤에서) : 판매박사 거래처(담당 기사·휴대폰, 조용히 읽음) + 프로그램 코스·고친 연락처 +
    /// 일정산 때 저장한 품목(바코드로 짝지음) + 확인메모(결과 줄에 이미 있음). 판매박사를 못 읽어도 보고서는 만든다.
    /// </summary>
    private DriverReportData BuildDriverReport(List<ReconcileRow> rows, DateOnly from, DateOnly to)
    {
        var warn = new List<string>();
        IReadOnlyList<SmileStore.Core.Course.PanStore> stores = [];
        IReadOnlyDictionary<long, string> codes = new Dictionary<long, string>();
        try
        {
            var opt = _host.CreateDefaultOptions();   // 창을 열 때처럼 조용히(비상 창 없음)
            stores = new SmileStore.Core.Firebird.CourseSourceReader(opt, _host.Log).ReadStoresOnly();
            if (s_barcodes is { Error: null } bc && DateTime.Now - bc.At <= TimeSpan.FromMinutes(10)) codes = bc.Codes;
            else
            {
                codes = _host.ReadPanBarcodes(opt);
                s_barcodes = (DateTime.Now, codes, null);
            }
        }
        catch (Exception ex)
        {
            _host.Log.Warn($"기사별 보고서: 판매박사 읽기 실패 - {ex.Message.Replace('\n', ' ')}");
            warn.Add(stores.Count == 0
                ? "판매박사에 접속하지 못해 매장 담당 기사·전화를 몰라요 (모두 '기사 모름')"
                : "판매박사 바코드를 읽지 못해 품목을 짝짓지 못했어요");
        }
        var courseRepo = new CourseRepository(_host.Db);
        var map = DriverReport.StoreMap(stores, courseRepo.GetAllCourses(), courseRepo.GetContacts());
        var detailRepo = new CloseDetailRepository(_host.Db);
        CloseDetailView? Detail(ReconcileRow r)
        {
            var pan = r.PanDate is { } p ? detailRepo.GetPan(r.StoreCode, r.Kind, p) : null;
            var sevDate = r.SevDate ?? r.PanDate;
            var sev = sevDate is { } sd ? detailRepo.GetSev(r.StoreCode, sd) : null;
            return pan is null && sev is null ? null : CloseDetailBuilder.Build(r, pan, sev, codes);
        }
        // 앞뒤 날짜 두 표(2026-12-17) : 보고 있는 기간 앞뒤까지 저장된 결과(일치 포함)를 읽음. 늦게 입력된 입고일까지 넉넉히
        var closeRepo = new CloseRepository(_host.Db);
        var ctxDays = closeRepo.LoadDays(from.AddDays(-DriverReport.LedgerDays), to.AddDays(DriverReport.LedgerDays + 3));
        foreach (var d in ctxDays) closeRepo.ApplyMemos(d.Date, d.Result.Rows);
        var lastClosed = closeRepo.LatestDay(DateOnly.FromDateTime(DateTime.Today));
        return DriverReport.Build(rows, from, to, DateTime.Now, _storeFilter, map, Detail, warn.Count > 0 ? string.Join(" · ", warn) : null,
                                  context: ctxDays.SelectMany(d => d.Result.Rows), lastClosed: lastClosed);
    }

    /// <summary>날짜 띠(조회) 또는 비상 띠. 둘 다 없으면 빈 칸.</summary>
    private Control BuildHeader()
    {
        var stack = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, ColumnCount = 1, Margin = new Padding(0), BackColor = AppStyle.PageBg };
        stack.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        if (_lookupBar is not null)
        {
            // 날짜 띠는 화면 폭에 맞춰 늘어남
            var holder = new Panel { Dock = DockStyle.Fill, Height = _lookupBar.Height + 14, Margin = new Padding(0), BackColor = AppStyle.PageBg };
            _lookupBar.Dock = DockStyle.Top;
            holder.Controls.Add(_lookupBar);
            stack.RowStyles.Add(new RowStyle(SizeType.Absolute, _lookupBar.Height + 14));
            stack.Controls.Add(holder, 0, stack.RowStyles.Count - 1);
        }
        // 비상 정산이면 눈에 띄는 노란 띠 (UI 점검 2026-12-15)
        if (_output.PanmaeEmergency)
        {
            var when = _output.PanmaeDbTime is { } et ? $"({et:M월 d일 HH:mm} 기준)" : "";
            var band = AppStyle.NoticeBand(_rangeEnd is null
                ? $"비상 정산이에요 — 판매박사 서버에 접속하지 못해 이 PC 자료{when}로 맞춰 봤어요. 서버에 다시 연결되면 한 번 더 정산해 주세요."
                : "이 기간에 비상 정산한 날이 있어요 — 판매박사 서버에 접속하지 못해 이 PC 자료로 맞춰 본 날이에요. 서버에 다시 연결되면 그날을 한 번 더 정산해 주세요.",
                "warn");
            band.Margin = new Padding(0, 0, 0, 12);
            stack.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            stack.Controls.Add(band, 0, stack.RowStyles.Count - 1);
            _wrapLabels.Add(band);
        }
        return stack;
    }

    /// <summary>요약 숫자 4칸 : 남은 확인 필요(색이 바뀜, 가장 크게) · 판매박사 합계 · 세븐 합계 · 차이.</summary>
    private Control BuildSummary()
    {
        var s = _result.Summary;
        var per = _result.Period;
        bool hasDiff = Math.Round(s.Diff) != 0;
        var grid = Row(4);
        grid.Padding = new Padding(0, 0, 0, 14);
        for (int i = 0; i < 4; i++) grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 25));

        _checkCard = new Card { Dock = DockStyle.Fill, Radius = 14, Padding = new Padding(18, 12, 14, 8), Margin = new Padding(0, 0, 6, 0) };
        var left = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, Margin = new Padding(0) };
        _checkTag = new Label { Text = "남은 확인 필요", AutoSize = true, Font = AppStyle.Font(10f, true), Margin = new Padding(0, 0, 0, 2) };
        _checkNum = new Label { AutoSize = true, Font = AppStyle.Font(20f, true), Margin = new Padding(0, 0, 0, 2) };
        _checkHint = new Label { AutoSize = true, Font = AppStyle.Font(9.5f), ForeColor = AppStyle.TextSecondary, Margin = new Padding(0) };
        left.Controls.Add(_checkTag); left.Controls.Add(_checkNum); left.Controls.Add(_checkHint);
        _checkCard.Controls.Add(left);
        grid.Controls.Add(_checkCard, 0, 0);

        grid.Controls.Add(AmountTile("판매박사 합계", s.PanSum, AppStyle.TextPrimary, per is null ? "판매박사 판매 전표" : $"출고 {per.PanFrom:M/d} ~ {per.PanTo:M/d}", AppStyle.TextSecondary, new Padding(6, 0, 6, 0)), 1, 0);
        grid.Controls.Add(AmountTile("세븐 합계", s.SevSum, AppStyle.TextPrimary, per is null ? "세븐 입고 · 반품" : $"입고 {per.SevFrom:M/d} ~ {per.SevTo:M/d}", AppStyle.TextSecondary, new Padding(6, 0, 6, 0)), 2, 0);
        var dc = hasDiff ? AppStyle.CheckRedText : AppStyle.OkGreenText;
        grid.Controls.Add(AmountTile("차이 (세븐 − 판매박사)", s.Diff, dc, hasDiff ? "금액이 맞지 않는 건이 있어요" : "금액이 모두 맞아요", dc, new Padding(6, 0, 0, 0)), 3, 0);
        RefreshCounts();
        return grid;
    }

    private static Control AmountTile(string label, decimal amount, Color numColor, string hint, Color hintColor, Padding margin)
    {
        var card = new Card { Dock = DockStyle.Fill, Radius = 14, Padding = new Padding(18, 12, 14, 8), Margin = margin };
        var flow = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, Margin = new Padding(0) };
        flow.Controls.Add(new Label { Text = label, AutoSize = true, Font = AppStyle.Font(10f), ForeColor = AppStyle.TextSecondary, Margin = new Padding(0, 0, 0, 4) });
        flow.Controls.Add(new Label { Text = (amount < 0 ? "−" : "") + $"{Math.Abs(amount):N0}원", AutoSize = true, Font = AppStyle.Font(16f, true), ForeColor = numColor, Margin = new Padding(0, 0, 0, 4) });
        flow.Controls.Add(new Label { Text = hint, AutoSize = true, Font = AppStyle.Font(9.5f), ForeColor = hintColor, Margin = new Padding(0) });
        card.Controls.Add(flow);
        return card;
    }

    /// <summary>아래 : 왼쪽 표 카드(필터 칩 줄 + 표) · 오른쪽 상세 칸(폭 380).</summary>
    private Control BuildMain()
    {
        var main = Row(2);
        main.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        main.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 520));
        // 좁은 화면(노트북 등)에서는 상세 칸을 줄여 표가 가로로 넘치지 않게
        main.Resize += (_, _) =>
        {
            // 2026-12-17 사용자 요청 : 표를 줄이고 상세 칸을 넓게
            // 2026-12-17 한 번 더 : 표를 더 줄이고 상세 칸을 더 넓게
            float w = main.Width >= 1450 ? 520 : main.Width >= 1150 ? 450 : main.Width >= 1000 ? 390 : 330;
            if (main.ColumnStyles[1].Width != w) main.ColumnStyles[1].Width = w;
            _tableHint.Visible = main.Width >= 1450;
        };

        var card = new Card { Dock = DockStyle.Fill, Radius = 14, Padding = new Padding(1, 1, 1, 10), Margin = new Padding(0, 0, 14, 0) };
        var inner = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2, Margin = new Padding(0), BackColor = AppStyle.CardBg };
        inner.RowStyles.Add(new RowStyle(SizeType.Absolute, 58));
        inner.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        inner.Controls.Add(BuildFilter(), 0, 0);
        inner.Controls.Add(BuildGrid(), 0, 1);
        card.Controls.Add(inner);
        main.Controls.Add(card, 0, 0);

        _side.Dock = DockStyle.Fill;
        _side.Radius = 14;
        _side.ProcessClicked += ToggleProcess;
        _side.LinkClicked += _ => LinkSelected();
        _side.MineChanged += SetMine;
        _side.ItemsClicked += r => OpenDetail(r);
        _side.InputClicked += r => OpenDetail(r, input: true);
        _side.MemoChanged += (r, memo) =>
        {
            SaveMemoOf(r, memo);
            _grid.Invalidate();   // 출고 → 입고 칸 아래 줄(✎ 메모)
        };
        main.Controls.Add(_side, 1, 0);
        return main;
    }

    /// <summary>필터 칩 줄(확인 필요 · 처리함 · 일치 · 0원 · 전체) + 오른쪽 안내 한 줄.</summary>
    private Control BuildFilter()
    {
        var row = Row(2);
        row.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        row.Padding = new Padding(14, 11, 14, 9);
        row.BackColor = AppStyle.CardBg;

        var s = _result.Summary;
        var chips = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.LeftToRight, WrapContents = false, Anchor = AnchorStyles.Left, Margin = new Padding(0), BackColor = AppStyle.CardBg };
        chips.Controls.Add(FilterButton("check", "확인 필요", PendingCount, PendingSet, danger: true));
        chips.Controls.Add(FilterButton("done", "처리함", ProcessedCount, ProcessedSet));
        chips.Controls.Add(FilterButton("ok", "일치", s.OkCount, OkSet));
        chips.Controls.Add(FilterButton("zero", "0원", s.ZeroCount, ZeroSet));
        chips.Controls.Add(FilterButton("all", "전체", s.Total, AllCategories));
        row.Controls.Add(chips, 0, 0);

        _tableHint.TextAlign = ContentAlignment.MiddleRight;
        _tableHint.AutoEllipsis = true;
        _tableHint.Font = AppStyle.Font(9.5f);
        _tableHint.ForeColor = AppStyle.Faint;
        _tableHint.Margin = new Padding(12, 0, 0, 0);
        _tableHint.BackColor = AppStyle.CardBg;
        row.Controls.Add(_tableHint, 1, 0);
        // 아래 가로줄 : AntdUI 구분선 (2026-12-17, 전에는 직접 그림)
        var host = new Panel { Dock = DockStyle.Fill, Margin = new Padding(0), BackColor = AppStyle.CardBg };
        host.Controls.Add(row);
        host.Controls.Add(new AntdUI.Divider { Dock = DockStyle.Bottom, Height = 1, ColorSplit = AppStyle.Divider, Thickness = 1f, BackColor = AppStyle.CardBg });
        return host;
    }

    private FilterChip FilterButton(string key, string label, int count, RowCategory[] set, bool danger = false)
    {
        var b = new FilterChip { Danger = danger };
        b.Set(label, count);
        b.Click += (_, _) => SetFilterFromUi(set);
        _filterButtons[key] = (b, set);
        return b;
    }

    private Control BuildGrid()
    {
        _grid.RowHeight = 42;
        _grid.RowHeightHeader = 34;
        _grid.Radius = 0;
        _grid.Font = AppStyle.Font(10f);
        _grid.ColumnFont = AppStyle.Font(9.5f);
        _grid.ColumnBack = Color.FromArgb(0xF8, 0xF9, 0xFA);
        _grid.RowSelectedBg = Color.FromArgb(0xEE, 0xF6, 0xF1);
        _grid.EmptyText = "보여 줄 건이 없어요";

        // 1366×768 화면에서도 가로 스크롤 없이 (구분은 늘 두 글자)
        // 출력·같은 날 칸 더함(2026-12-17) : 다른 칸을 조금씩 줄임
        float[] weights = [118, 140, 52, 104, 78, 78, 82, 50, 70];
        for (int i = 0; i < Headers.Length; i++)
        {
            var align = i is PanCol or SevCol or DiffCol ? AntdUI.ColumnAlign.Right
                      : i is KindCol or PrintCol or SameDayCol ? AntdUI.ColumnAlign.Center : AntdUI.ColumnAlign.Left;
            _grid.AddColumn(Headers[i], weights[i], align);
        }
        _grid.AddColumn("", 14);   // 빈 칸 : 차이 숫자가 세로 스크롤바에 붙지 않게 (2026-12-17)

        // 두 줄 칸(점포 = 이름 + 코드, 출고 → 입고 = 날짜 + 참고)은 직접 그림 · 고른 줄 왼쪽 초록 막대
        _grid.CellPaintBegin += PaintTwoLine;
        _grid.RowPaint += (_, e) =>
        {
            if (e.RowType != AntdUI.RowType.None || AntTable.RowOf(e.Record) is not { } gr || !_grid.SelectedRows.Contains(gr)) return;
            e.g.Fill(AppStyle.Pine, e.Rect.X, e.Rect.Y, 4, e.Rect.Height - 1);
        };
        // 머리글을 누르면 값 기준으로 정렬(같은 머리글을 다시 누르면 오름 ↔ 내림)
        _grid.CellClick += (_, e) => { if (e.RowType == AntdUI.RowType.Column && _grid.ColumnIndexOf(e.Column) is >= 0 and <= SameDayCol and var c) OnHeaderClick(c); };
        _grid.SelectIndexChanged += (_, _) => ShowSide();

        // 줄에서 마우스 오른쪽 버튼 : 자세히 보기 · 다른 날 건과 연결 · 메모 삭제, Delete 키 = 메모 삭제
        // 메뉴는 AntdUI 오른쪽 버튼 메뉴 (2026-12-17)
        _grid.RowDoubleClick += (row, _) => { if (row.Tag is ReconcileRow r) OpenDetail(r); };
        _grid.CellClick += (_, e) =>
        {
            if (e.Button != MouseButtons.Right || e.RowType != AntdUI.RowType.None || AntTable.RowOf(e.Record) is not { } row) return;
            if (!_grid.SelectedRows.Contains(row)) _grid.SelectedRow = row;
            var cur = row.Tag as ReconcileRow;
            var detail = new AntdUI.ContextMenuStripItem("품목별로 보기").SetID("detail");
            var link = new AntdUI.ContextMenuStripItem(cur?.Status == ReconcileStatus.연결함 ? "연결 풀기" : "다른 날 건과 연결...").SetID("link")
                .SetEnabled(cur is not null && (cur.Status == ReconcileStatus.연결함 || ReconcileLinks.CanStart(cur)));
            var del = new AntdUI.ContextMenuStripItem("메모 삭제").SetID("del").SetEnabled(SelectedRows().Any(r => r.Memo.Length > 0));
            // 메뉴가 닫힌 뒤에 창을 열도록 BeginInvoke
            var cfg = new AntdUI.ContextMenuStrip.Config(_grid, it => BeginInvoke(() =>
            {
                switch (it.ID)
                {
                    case "detail": if (CurrentRow() is { } r) OpenDetail(r); break;
                    case "link": LinkSelected(); break;
                    case "del": DeleteMemos(SelectedRows()); break;
                }
            }), [detail, link, del], 0).SetFont(AppStyle.Font(10.5f)).SetRadius(8);
            AntdUI.ContextMenuStrip.open(cfg);
        };
        _grid.KeyDown += (_, e) =>
        {
            if (e.KeyCode != Keys.Delete) return;
            e.Handled = true;
            DeleteMemos(SelectedRows());
        };
        return _grid;
    }

    /// <summary>고른 줄의 결과 행(없으면 null).</summary>
    private ReconcileRow? CurrentRow() => _grid.SelectedRow?.Tag as ReconcileRow;

    /// <summary>그 결과 행의 표 줄(이 탭에 없으면 null).</summary>
    private GridRow? GridRowOf(ReconcileRow d) => _grid.Rows.FirstOrDefault(x => ReferenceEquals(x.Tag, d));

    /// <summary>두 줄 칸 : 점포 = 이름(굵게) + 코드, 출고 → 입고 = 날짜 + 참고(작은 회색, 메모가 있으면 메모 표시).</summary>
    private void PaintTwoLine(object sender, AntdUI.TablePaintBeginEventArgs e)
    {
        if (e.RowType != AntdUI.RowType.None) return;
        int col = _grid.ColumnIndexOf(e.Column);
        if (col is not (StoreCol or DatesCol) || AntTable.RowOf(e.Record)?.Tag is not ReconcileRow d) return;
        e.Handled = true;
        string top, bottom;
        if (col == StoreCol)
        {
            top = string.IsNullOrEmpty(d.StoreName) ? d.StoreCode : d.StoreName;
            bottom = string.IsNullOrEmpty(d.StoreName) ? "" : d.StoreCode;
            if (d.Mine && CanConfirm(d)) bottom = bottom.Length > 0 ? bottom + " · 내 확인건" : "내 확인건";   // 2026-12-17
        }
        else
        {
            top = DatesText(d);
            bottom = d.Memo.Length > 0 ? "✎ " + d.Memo : NoteText(d);
        }
        bool faint = d.Status == ReconcileStatus.확인불필요0원 || !Matches(d, _cats);
        var r = e.Rect;
        var flags = AntdUI.FormatFlags.Left | AntdUI.FormatFlags.VerticalCenter | AntdUI.FormatFlags.NoWrap | AntdUI.FormatFlags.EllipsisCharacter;
        bool two = bottom.Length > 0;
        int y1 = two ? r.Y + r.Height / 2 - 19 : r.Y + (r.Height - 20) / 2;
        e.g.String(top, AppStyle.Font(10f, col == StoreCol), faint ? AppStyle.Faint : AppStyle.TextPrimary, new Rectangle(r.X, y1, r.Width, 20), flags);
        if (two)
            e.g.String(bottom, AppStyle.Font(8.5f), d.Memo.Length > 0 && col == DatesCol ? AppStyle.Attn : AppStyle.Faint,
                new Rectangle(r.X, y1 + 20, r.Width, 17), flags);
    }

    private static string DatesText(ReconcileRow d) =>
        $"{(d.PanDate is { } p ? $"{p:M/d}" : "없음")} → {(d.SevDate is { } s ? $"{s:M/d}" : "없음")}";

    /// <summary>고른 줄을 오른쪽 상세 칸에 보여 준다.</summary>
    private void ShowSide()
    {
        var d = CurrentRow();
        if (d is null) { _side.Show(null, "", Color.Empty, Color.Empty, "", false, false); return; }
        if (ReferenceEquals(_side.Row, d)) return;
        var (fore, fill) = BadgeColors(d);
        _side.Show(d, ResultText(d), fore, fill, NoteText(d), CanConfirm(d),
            d.Status == ReconcileStatus.연결함 || ReconcileLinks.CanStart(d), CanPortalInput(d));
        ShowItemsFor(d);
    }

    /// <summary>세븐 입고 이력 없음 + 입고 + 아직 포탈에 넣지 않은 건 : 상세 칸에 [포탈에 입고 넣기].</summary>
    private static bool CanPortalInput(ReconcileRow d) => Forms.CloseDetailForm.CanInput(d) && !IsPortalInput(d);

    // ---- 상세 칸 품목 비교 (2026-12-17 사용자 요청 : 창을 따로 열지 않고 다른 품목만 바로) ----

    // 판매박사 품목코드(바코드) : 품목을 세븐 상품과 짝짓는 데 씀. 한 번 읽으면 10분 동안 다시 쓴다(화면을 옮겨도)
    private static (DateTime At, IReadOnlyDictionary<long, string> Codes, string? Error)? s_barcodes;
    private bool _barcodeLoading;

    private void ShowItemsFor(ReconcileRow d)
    {
        if (!d.Status.NeedsCheck() && d.Status != ReconcileStatus.연결함)
        {
            _side.ShowItems(d.Status == ReconcileStatus.일치 ? "✓ 금액이 맞는 건이에요" : "품목 비교 없음", AppStyle.Faint, []);
            return;
        }
        if (s_barcodes is not { } bc || DateTime.Now - bc.At > TimeSpan.FromMinutes(10))
        {
            _side.ShowItems("품목을 맞춰 보는 중이에요…", AppStyle.TextSecondary, []);
            LoadBarcodes();
            return;
        }
        try
        {
            var repo = new CloseDetailRepository(_host.Db);
            var pan = d.PanDate is { } p ? repo.GetPan(d.StoreCode, d.Kind, p) : null;
            var sevDate = d.SevDate ?? d.PanDate;
            var sev = sevDate is { } sd ? repo.GetSev(d.StoreCode, sd) : null;
            if (pan is null && sev is null)
            {
                _side.ShowItems("품목 자료가 없어요 ([자세히 보기]에서 다시 받을 수 있어요)", AppStyle.Faint, []);
                return;
            }
            var v = CloseDetailBuilder.Build(d, pan, sev, bc.Codes);
            bool sevOk = v.Sev is { Ok: true };
            static string Q(decimal? q) => q is { } x ? x.ToString("#,0.##") : "-";
            static string Short(string n) => n.StartsWith("스마일)") ? n["스마일)".Length..] : n;
            static string Sign(decimal x, string fmt) => (x > 0 ? "+" : x < 0 ? "−" : "") + Math.Abs(x).ToString(fmt);
            var differ = v.Lines.Where(l => !sevOk || l.Differs).ToList();
            var lines = differ.Select(l => new CloseSidePanel.ItemLine(
                Short(l.Name), Q(l.PanQty), sevOk ? Q(l.SevQty) : "-",
                !sevOk ? "" : $"{Sign(l.QtyDiff, "#,0.##")}개 ({Sign(l.AmountDiff, "#,0")})",
                sevOk, l.Note)).ToList();
            string head; Color color;
            if (bc.Error is not null) { head = "⚠ 판매박사 바코드를 읽지 못해 품목을 짝짓지 못했어요"; color = AppStyle.Attn; }
            else if (!sevOk) { head = $"세븐 품목이 없어 판매박사 품목만 보여요 ({lines.Count}개)"; color = AppStyle.Attn; }
            else if (lines.Count == 0) { head = "✓ 품목은 모두 같아요"; color = AppStyle.OkGreenText; }
            else { head = $"● 다른 품목 {lines.Count}개 (수량 : 판매박사 → 세븐)"; color = AppStyle.CheckRedText; }
            _side.ShowItems(head, color, lines);
        }
        catch (Exception ex)
        {
            _host.Log.Error("일정산 결과: 상세 칸 품목 비교", ex);
            _side.ShowItems("품목 자료를 읽지 못했어요 ([자세히 보기]로 열어 보세요)", AppStyle.Attn, []);
        }
    }

    /// <summary>판매박사 바코드를 뒤에서 읽고, 다 읽으면 지금 고른 건의 품목 비교를 다시 그린다.</summary>
    private async void LoadBarcodes()
    {
        if (_barcodeLoading) return;
        _barcodeLoading = true;
        try
        {
            var opt = _host.CreateDefaultOptions();   // 창을 열 때처럼 조용히(비상 창 없음)
            var codes = await Task.Run(() => _host.ReadPanBarcodes(opt));
            s_barcodes = (DateTime.Now, codes, null);
        }
        catch (Exception ex)
        {
            _host.Log.Warn($"일정산 결과: 판매박사 품목코드(바코드) 읽기 실패 - {ex.Message.Replace('\n', ' ')}");
            s_barcodes = (DateTime.Now.AddMinutes(-9), new Dictionary<long, string>(), "읽기 실패");   // 1분 뒤 다시 시도
        }
        finally
        {
            _barcodeLoading = false;
            if (!IsDisposed && _side.Row is { } r)
            {
                try { ShowItemsFor(r); } catch (Exception ex) { _host.Log.Error("일정산 결과: 품목 비교 다시 그리기", ex); }
            }
        }
    }

    /// <summary>오른쪽 상세 칸을 지금 값으로 다시 그린다(처리·연결·메모가 바뀐 뒤).</summary>
    private void RefreshSide()
    {
        var d = _side.Row ?? CurrentRow();
        if (d is null) return;
        var (fore, fill) = BadgeColors(d);
        _side.Show(null, "", Color.Empty, Color.Empty, "", false, false);
        _side.Show(d, ResultText(d), fore, fill, NoteText(d), CanConfirm(d),
            d.Status == ReconcileStatus.연결함 || ReconcileLinks.CanStart(d), CanPortalInput(d));
        ShowItemsFor(d);
    }

    private static string ResultText(ReconcileRow d) => d.Status == ReconcileStatus.연결함 ? "직접 연결함" : CategoryText(ResultOf(d));

    private static (Color Fore, Color Fill) BadgeColors(ReconcileRow d) => ResultOf(d) switch
    {
        RowCategory.금액불일치 or RowCategory.세븐없음 or RowCategory.판매박사없음 => (AppStyle.CheckRedText, BadgeRedBg),
        RowCategory.일치 => (AppStyle.OkGreenText, BadgeGreenBg),
        _ => (AppStyle.TextSecondary, AppStyle.Subtle),
    };

    private static readonly Color BadgeRedBg = Color.FromArgb(0xFE, 0xE4, 0xE2);
    private static readonly Color BadgeGreenBg = Color.FromArgb(0xD5, 0xEE, 0xDD);
    private static readonly Color BadgeBlueBg = Color.FromArgb(0xDF, 0xEC, 0xFA);

    /// <summary>확인 완료를 체크할 수 있는 줄 : 확인 필요 건이면서 같은 건 키가 있는 줄(예전 하루치 결과는 안 됨).</summary>
    private static bool CanConfirm(ReconcileRow d) => d.Status.NeedsCheck() && (d.PanDate is not null || d.SevDate is not null);

    /// <summary>
    /// 처리 칸 글 : 확인 필요 / 처리함 / 포탈에 넣음 M/D (둘째 줄 금액 맞음·다름). 확인 필요가 아니면 빈 칸.
    /// 포탈 금액은 칸이 잘리지 않게 풍선 도움말로 (UI 점검 2026-12-15).
    /// </summary>
    private static string ProcessText(ReconcileRow d) => ProcessOf(d) switch
    {
        RowCategory.확인전 => "확인 필요",
        RowCategory.확인완료 => "처리함",
        RowCategory.포탈입력 => $"포탈에 넣음 {d.PortalInputAt:M/d}" + (PortalMatch(d) switch
        {
            true => "\n금액 맞음",
            false => "\n금액 다름",
            null => "",
        }),
        _ => "",
    };

    /// <summary>확인 완료(처리함)를 체크·해제하고 바로 저장한다(처리 칸·상세 칸 버튼 공통).</summary>
    private void ToggleProcess(ReconcileRow d)
    {
        if (!CanConfirm(d)) return;
        bool on = !d.Confirmed;
        bool saved = Ui.RunSafe(this, _host.Log, "확인 완료 저장", () =>
        {
            _repo.SetConfirmed(RowDay(d), d, on);
            _host.Log.Info($"확인 완료 {(on ? "체크" : "해제")}: {d.StoreName}({d.StoreCode}) {d.Kind} " +
                           $"출고 {d.PanDate?.ToString("M/d") ?? "-"} 입고 {d.SevDate?.ToString("M/d") ?? "-"}");
        });
        // 이벤트 안에서 표를 바로 바꾸지 않게 미룸. 지금 탭에 들지 않게 된 줄(확인 필요 탭에서 처리함으로 바꾼 줄 등)은
        // 바로 목록에서 빼고 그 자리의 다음 줄을 고른다 (2026-12-17 사용자 요청 : 전에는 탭을 바꿀 때까지 흐리게 남았음)
        BeginInvoke(() =>
        {
            RefreshCounts();
            var who = string.IsNullOrEmpty(d.StoreName) ? d.StoreCode : d.StoreName;
            if (saved && !Matches(d, _cats) && GridRowOf(d) is { } gone)
            {
                int at = _grid.Rows.ToList().IndexOf(gone);
                _side.Show(null, "", Color.Empty, Color.Empty, "", false, false);
                _grid.ClearSelection();
                FillGrid(keepScroll: true);
                if (_grid.Rows.Count > 0)
                {
                    _grid.SelectedRow = _grid.Rows[Math.Clamp(at, 0, _grid.Rows.Count - 1)];
                    ShowSide();
                }
                ShowTableHint(on ? $"{who} 줄을 '처리함'으로 옮겼어요 (되돌리려면 [처리함]에서 골라 [처리함 풀기])"
                                 : $"{who} 줄의 '처리함'을 풀어 '확인 필요'로 옮겼어요");
                return;
            }
            if (GridRowOf(d) is { } gridRow) { StyleRow(gridRow, d); _grid.Refresh(gridRow); }
            if (ReferenceEquals(_side.Row, d)) RefreshSide();
            if (!saved) return;
            ShowTableHint(on ? $"{who} 줄을 '처리함'으로 바꿨어요 (한 번 더 누르면 풀려요)" : $"{who} 줄의 '처리함'을 풀었어요");
        });
    }

    /// <summary>
    /// 내 확인건 체크·해제(2026-12-17 사용자 요청) : 기사가 아니라 내가 확인할 건. 바로 저장하고, 기사별 보고서에서
    /// 기사 쪽이 아니라 "내 확인건" 쪽에 따로 나온다.
    /// </summary>
    private void SetMine(ReconcileRow d, bool on)
    {
        if (!CanConfirm(d)) return;
        bool saved = Ui.RunSafe(this, _host.Log, "내 확인건 저장", () =>
        {
            _repo.SetMine(RowDay(d), d, on);
            _host.Log.Info($"내 확인건 {(on ? "체크" : "해제")}: {d.StoreName}({d.StoreCode}) {d.Kind} " +
                           $"출고 {d.PanDate?.ToString("M/d") ?? "-"} 입고 {d.SevDate?.ToString("M/d") ?? "-"}");
        });
        BeginInvoke(() =>
        {
            if (!saved) { if (ReferenceEquals(_side.Row, d)) RefreshSide(); return; }
            _grid.Invalidate();   // 점포 칸 아래 줄(내 확인건)
            var who = string.IsNullOrEmpty(d.StoreName) ? d.StoreCode : d.StoreName;
            ShowTableHint(on ? $"{who} 줄을 '내 확인건'으로 표시했어요 (기사별 보고서에서 따로 나와요)" : $"{who} 줄의 '내 확인건'을 풀었어요");
        });
    }

    /// <summary>한 줄의 처리 글·풍선 도움말·색. 지금 탭에 들지 않게 된 줄(방금 처리한 줄)은 흐리게.</summary>
    private void StyleRow(GridRow row, ReconcileRow d)
    {
        var tip = "";
        if (ProcessOf(d) == RowCategory.포탈입력)
            tip = $"{d.PortalInputAt:M/d HH:mm} 포탈에 입고를 넣었어요. 다음 일정산에서 다시 맞춰 봐요." +
                  (d.PortalAmount is { } pa ? $"\n포탈 금액 {pa:N0}원 ({(PortalMatch(d) == true ? "판매박사와 같아요" : "판매박사와 달라요")})"
                                            : "\n(넣은 뒤 금액을 받지 못했어요 : 자세히 보기 → [다시 받기])");
        else if (CanConfirm(d))
            tip = d.Confirmed ? "처리함 (오른쪽 [처리함 풀기]로 풀어요)" : "오른쪽 [처리함으로 표시]를 누르면 '처리함'으로 바뀌어요";
        row.Tip = tip.Length > 0 ? tip : null;

        // 결과 칩 : 확인 필요 빨강 · 일치 초록 · 0원 회색, 처리한 확인 필요 건은 초록 "✓ …"
        var (fore, fill) = BadgeColors(d);
        var text = ResultText(d);
        if (Processed(d)) { text = "✓ " + text; (fore, fill) = (AppStyle.OkGreenText, BadgeGreenBg); }
        row[ResultCol] = new AntdUI.CellTag(text) { Fore = fore, Back = fill, BorderWidth = 0 };

        bool pending = Pending(d);
        // 빨간 강조는 확인 필요(아직 처리 안 함)에만
        row.Back = pending ? Color.FromArgb(0xFF, 0xF8, 0xF7) : null;
        row.Cell(DiffCol).Fore = d.Diff == 0 ? AppStyle.Faint : AppStyle.CheckRedText;
        row.Cell(DiffCol).Bold = true;
        StylePrint(row, d);
        row.Fore = d.Status == ReconcileStatus.확인불필요0원 || !Matches(d, _cats) ? AppStyle.Faint : null;
    }

    /// <summary>선택한 칸들이 속한 결과 행(중복 없이).</summary>
    private List<ReconcileRow> SelectedRows() =>
        _grid.SelectedRows.Select(r => r.Tag as ReconcileRow).OfType<ReconcileRow>().Distinct().ToList();

    private void DeleteMemos(List<ReconcileRow> rows)
    {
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
            _grid.Invalidate();
            RefreshSide();
        });
    }

    // 머리글 정렬 상태 : -1이면 기본 순서(확인 필요 위로). 같은 머리글을 다시 누르면 오름 ↔ 내림.
    private int _sortCol = -1;
    private bool _sortAsc = true;

    private void OnHeaderClick(int column)
    {
        if (_sortCol == column) _sortAsc = !_sortAsc;
        else { _sortCol = column; _sortAsc = true; }
        FillGrid();
    }

    /// <summary>열별 정렬 기준 값(화면 글자가 아니라 실제 값 : 금액은 숫자, 날짜는 날짜).</summary>
    private IComparable? SortKey(ReconcileRow r, int col) => col switch
    {
        ResultCol => r.Rank,
        ProcessCol => ProcessOf(r) is { } p ? (int)p : null,
        StoreCol => string.IsNullOrEmpty(r.StoreName) ? r.StoreCode : r.StoreName,
        KindCol => r.Kind.ToString(),
        DatesCol => r.PanDate ?? r.SevDate,
        PanCol => r.PanAmount,
        SevCol => r.SevAmount,
        DiffCol => r.Diff,
        PrintCol => PrintText(r) is { Length: > 0 } t ? t : null,
        SameDayCol => SameDayText(r) is { Length: > 0 } t ? t : null,
        _ => null,
    };

    /// <summary>기본 순서의 묶음 : 확인할 건 → 처리한 건 → 일치 → 0원 (묶음 안은 엔진 순서 그대로).</summary>
    private static int Group(ReconcileRow r) =>
        Pending(r) ? 0 : Processed(r) ? 1 : r.Status == ReconcileStatus.일치 ? 2 : 3;

    private IEnumerable<ReconcileRow> Sorted(IEnumerable<ReconcileRow> rows)
    {
        if (_sortCol < 0) return rows.OrderBy(Group);   // OrderBy는 안정 정렬이라 묶음 안 순서는 그대로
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

    /// <summary>고른 항목에 드는 행(대사 결과와 처리 두 묶음을 모두 만족).</summary>
    private IEnumerable<ReconcileRow> Filtered() =>
        Sorted(_result.Rows.Where(r => Matches(r, _cats)));

    private void FillGrid() => FillGrid(keepScroll: false);

    private void FillGrid(bool keepScroll)
    {
        int top = keepScroll ? _grid.ScrollBar.ValueY : -1;
        foreach (var (b, set) in _filterButtons.Values) b.On = Is(set);
        var keep = _side.Row;

        for (int i = 0; i < Headers.Length; i++)
            _grid.SetColumnTitle(i, i != _sortCol ? Headers[i] : Headers[i] + (_sortAsc ? " ▲" : " ▼"));
        if (_printMarks is null) LoadPrintMarks();

        _grid.ClearRows();
        foreach (var d in Filtered())
        {
            var row = _grid.AddRow(
                "",   // 결과 칩은 StyleRow에서 (화면은 쉬운 말("세븐 입고 없음" 등), 엑셀은 Core 글 그대로)
                string.IsNullOrEmpty(d.StoreName) ? d.StoreCode : d.StoreName,
                d.Kind.ToString(),
                DatesText(d),
                Won(d.PanAmount),
                Won(d.SevAmount),
                d.Diff == 0 ? "0" : Won(d.Diff),
                PrintText(d),
                SameDayText(d));
            row.Tag = d;
            StyleRow(row, d);
        }
        _grid.Bind();
        if (top > 0) _grid.ScrollBar.ValueY = top;   // 체크한 뒤에도 보던 자리 그대로
        // 보던 건을 다시 고름(없으면 첫 줄)
        var again = keep is null ? null : GridRowOf(keep);
        if (again is not null) _grid.SelectedRow = again;
        else _grid.SelectFirst();
        ShowSide();
    }

    private static string Won(decimal? v) => v is not { } x ? "" : (x < 0 ? "−" : "") + Math.Abs(x).ToString("N0");

    // ---- 출력 · 같은 날 칸 (2026-12-17 사용자 요청) ----

    // 판매박사 거래명세서 인쇄 표시(점포 × 구분 × 출고일). 화면을 열 때 뒤에서 조용히 읽음(비상 창 없음). 못 읽으면 빈 사전 + _printError
    private IReadOnlyDictionary<(string Code, TradeKind Kind, DateOnly Date), PanPrintMark>? _printMarks;
    private bool _printLoading, _printError;

    /// <summary>
    /// 출력 칸 : 판매박사 전표의 거래명세서를 인쇄했는지(판매박사 T32LOGI). 판매박사 전표가 없는 줄은 빈칸.
    /// 했음 / 안 함 / 일부(인쇄 장수/전체), 읽는 중 "…", 못 읽으면 "?".
    /// </summary>
    private string PrintText(ReconcileRow d)
    {
        if (d.PanDate is not { } p) return "";
        if (_printMarks is null) return "…";
        if (_printError) return "?";
        if (!_printMarks.TryGetValue((PanmaeItemReader.CodeKey(d.StoreCode), d.Kind, p), out var m) || m.Total == 0) return "-";
        return m.Printed == m.Total ? "했음" : m.Printed == 0 ? "안 함" : $"{m.Printed}/{m.Total}";
    }

    /// <summary>
    /// 같은 날 칸 : 같은 점포의 같은 날짜(출고일, 없으면 입고일)에 반대 구분 건이 있으면
    /// 입고 줄은 "반품 있음", 반품 줄은 "입고 있음". 없으면 빈칸.
    /// </summary>
    private string SameDayText(ReconcileRow d)
    {
        var day = _result.DayOf(d);
        bool other = _result.Rows.Any(o => o.Kind != d.Kind && o.StoreCode == d.StoreCode && _result.DayOf(o) == day);
        return !other ? "" : d.Kind == TradeKind.입고 ? "반품 있음" : "입고 있음";
    }

    /// <summary>판매박사 거래명세서 인쇄 표시를 뒤에서 읽고, 다 읽으면 출력 칸만 다시 채운다.</summary>
    private async void LoadPrintMarks()
    {
        if (_printLoading) return;
        var days = _result.Rows.Select(r => r.PanDate).OfType<DateOnly>().ToList();
        if (days.Count == 0) { _printMarks = new Dictionary<(string, TradeKind, DateOnly), PanPrintMark>(); return; }
        _printLoading = true;
        try
        {
            var opt = _host.CreateDefaultOptions();   // 조용히(비상 창 없음)
            DateOnly from = days.Min(), to = days.Max();
            _printMarks = await Task.Run(() => new PanmaeItemReader(opt, _host.Log).ReadPrintMarks(from, to));
            _printError = false;
        }
        catch (Exception ex)
        {
            _host.Log.Warn($"일정산 결과: 판매박사 거래명세서 인쇄 표시 읽기 실패 - {ex.Message.Replace('\n', ' ')}");
            _printMarks = new Dictionary<(string, TradeKind, DateOnly), PanPrintMark>();
            _printError = true;
        }
        finally { _printLoading = false; }
        if (IsDisposed) return;
        // 다 읽으면 표를 다시 그림(보던 자리·고른 줄은 그대로). 칸 값만 바꾸면 AntdUI 표에 바로 보이지 않음
        try { FillGrid(keepScroll: true); }
        catch (Exception ex) { _host.Log.Error("일정산 결과: 출력 칸 다시 채우기", ex); }
    }

    /// <summary>출력 칸 색 : 안 함·일부는 주황, 했음은 초록, 나머지는 흐리게.</summary>
    private void StylePrint(GridRow row, ReconcileRow d)
    {
        var t = PrintText(d);
        row.Cell(PrintCol).Fore = t == "했음" ? AppStyle.OkGreenText : t == "안 함" || t.Contains('/') ? AppStyle.Attn : AppStyle.Faint;
        row.Cell(SameDayCol).Fore = AppStyle.Info;
    }

    /// <summary>확인할 건·처리한 건 건수(요약 카드, 필터 버튼)를 지금 처리 상태로 다시 센다.</summary>
    private void RefreshCounts()
    {
        int pending = PendingCount, done = ProcessedCount;
        if (_checkCard is not null && _checkNum is not null && _checkTag is not null && _checkHint is not null)
        {
            bool any = pending > 0;
            int check = _result.Summary.CheckCount;
            _checkCard.FillColor = any ? AppStyle.CheckRedBg : AppStyle.OkGreenBg;
            _checkCard.EdgeColor = any ? AppStyle.CheckRedBorder : AppStyle.OkGreenBorder;
            _checkTag.Text = "남은 확인 필요";
            _checkTag.ForeColor = any ? AppStyle.CheckRedText : AppStyle.OkGreenText;
            _checkNum.Text = any ? $"{pending:N0}건 남았어요" : "모두 처리했어요";
            _checkNum.ForeColor = any ? AppStyle.CheckRedText : AppStyle.OkGreenText;
            _checkHint.Text = check > 0 ? $"확인 필요 전체 {check:N0}건 중 처리함 {done:N0}건" : "확인 필요한 건이 없어요";
            _checkCard.Invalidate(true);
        }
        if (_filterButtons.TryGetValue("check", out var cb)) cb.Chip.Set("확인 필요", pending);
        if (_filterButtons.TryGetValue("done", out var db)) db.Chip.Set("처리함", done);
        if (_filterButtons.TryGetValue("ok", out var ob)) ob.Chip.Set("일치", _result.Summary.OkCount);
        if (_filterButtons.TryGetValue("all", out var ab)) ab.Chip.Set("전체", _result.Summary.Total);
        CountsChanged?.Invoke();
    }

    // ---- 다른 날 건과 연결 (2026-12-16 사용자 요청) ----

    /// <summary>고른 줄을 다른 날 건과 연결한다(짝 없는 판매박사 건 ↔ 짝 없는 세븐 건). 연결한 줄이면 풀기를 묻는다.</summary>
    private void LinkSelected()
    {
        if (CurrentRow() is not { } r)
        {
            Ui.Info(this, "표에서 연결할 줄을 먼저 한 번 눌러 골라 주세요.");
            return;
        }
        if (r.Status == ReconcileStatus.연결함) { UnlinkRow(r); return; }
        if (!ReconcileLinks.CanStart(r))
        {
            Ui.Info(this, "다른 날 건과 연결은 확인 필요 줄('세븐 입고 없음'·'판매박사 전표 없음'·'금액 불일치')에서만 할 수 있어요.\n" +
                          "(예 : 판매박사 14일 반품이 세븐에는 15일 반품으로 들어간 경우,\n 같은 매장 입고 차이와 반품 차이가 서로 지워지는 경우)");
            return;
        }
        Ui.RunSafe(this, _host.Log, "다른 날 건과 연결", () =>
        {
            var day = (r.PanDate ?? r.SevDate)!.Value;
            // 보고 있는 날짜 밖의 건도 후보가 되도록 저장된 결과에서 앞뒤 CandidateDays(10일)를 읽는다
            var pool = _repo.LoadDays(day.AddDays(-ReconcileLinks.CandidateDays), day.AddDays(ReconcileLinks.CandidateDays))
                            .SelectMany(d => d.Result.Rows).Concat(_result.Rows).ToList();
            var cands = ReconcileLinks.Candidates(pool, r)
                .GroupBy(c => c.PanKey ?? c.SevKey).Select(g => g.First()).ToList();
            if (cands.Count == 0)
            {
                Ui.Info(this, $"연결할 수 있는 건이 없어요.\n같은 매장에서 앞뒤 {ReconcileLinks.CandidateDays}일 안에 " +
                              (ReconcileLinks.CanLink(r) ? $"반대쪽 짝 없는 {r.Kind} 건이나 " : "") +
                              $"확인 필요인 {(r.Kind == TradeKind.입고 ? "반품" : "입고")} 건이 없어요.");
                return;
            }
            using var f = new Forms.CloseLinkForm(r, cands);
            if (f.ShowDialog(FindForm()) != DialogResult.OK || f.Picked is not { } other) return;
            if (ReconcileLinks.IsOffsetCandidate(r, other)) { LinkOffset(r, other); return; }
            var pan = ReconcileLinks.IsPanOnly(r) ? r : other;
            var sev = ReconcileLinks.IsPanOnly(r) ? other : r;
            var auto = $"{pan.PanDate:M/d} {pan.Kind} ↔ 세븐 {sev.SevDate:M/d} {sev.Kind} (직접 연결)";
            var old = (pan.Memo.Length > 0 ? pan.Memo : sev.Memo).Trim();
            var memo = old.Length == 0 || old.Contains(auto, StringComparison.Ordinal) ? auto : old + " / " + auto;
            var linked = _repo.Link(RowDay(r), pan, sev, memo);
            _host.Log.Info($"다른 날 건과 연결: {r.StoreName}({r.StoreCode}) {r.Kind} 판매박사 {pan.PanDate:yyyy-MM-dd} {pan.PanAmount:N0}원 ↔ " +
                           $"세븐 {sev.SevDate:yyyy-MM-dd} {sev.SevAmount:N0}원");
            ReplaceRows(r, [linked], other);
            ShowTableHint($"연결했어요 : {memo}");
        });
    }

    /// <summary>서로 지우기 연결 (2026-12-17) : 같은 매장 입고 건 ↔ 반품 건의 차이가 서로 지워짐. 두 줄 모두 '직접 연결함'이 된다.</summary>
    private void LinkOffset(ReconcileRow r, ReconcileRow other)
    {
        var (ret, inn) = r.Kind == TradeKind.반품 ? (r, other) : (other, r);
        decimal sum = ReconcileLinks.RemainDiff(r, other);
        var auto = $"{ReconcileLinks.Describe(ret)} ↔ {ReconcileLinks.Describe(inn)} 서로 지움 (직접 연결)";
        var old = (r.Memo.Length > 0 ? r.Memo : other.Memo).Trim();
        var memo = old.Length == 0 || old.Contains(auto, StringComparison.Ordinal) ? auto : old + " / " + auto;
        var otherKey = ReconcileLinks.OffsetKey(other);
        bool otherHere = _result.Rows.Any(x => ReferenceEquals(x, other) || (ReconcileLinks.CanOffsetRow(x) && ReconcileLinks.OffsetKey(x) == otherKey));
        var (a, b) = _repo.LinkOffset(RowDay(r), r, other, memo);
        _host.Log.Info($"서로 지우기 연결: {r.StoreName}({r.StoreCode}) {ReconcileLinks.Describe(ret)} ↔ {ReconcileLinks.Describe(inn)} (차이 합계 {sum:N0}원)");
        // 상대 건이 다른 날 화면에 있으면 이 화면에는 이 줄만 바꿈
        ReplaceRows(r, otherHere ? [a, b] : [a], otherHere ? other : null);
        ShowTableHint($"연결했어요 : {memo}" + (sum != 0 ? $" · 차이 {sum:N0}원이 남아요" : ""));
    }

    /// <summary>직접 연결을 푼다(확인 완료도 풀림, 메모는 남음).</summary>
    private void UnlinkRow(ReconcileRow r)
    {
        if (ReconcileLinks.IsOffset(r))
        {
            var what = r.Note.Split(" / ")[0];
            int dot = what.IndexOf(" · ", StringComparison.Ordinal);
            what = dot >= 0 ? what[(dot + 3)..] : what;
            if (!Ui.Confirm(this, $"이 연결을 풀까요?\n\n{ReconcileLinks.Describe(r)} ↔ {what}\n\n" +
                                  "두 건이 다시 '확인 필요'로 나뉘어요. 적어 둔 메모는 남아요.")) return;
            Ui.RunSafe(this, _host.Log, "연결 풀기", () =>
            {
                var (row, partnerKey) = _repo.UnlinkOffset(RowDay(r), r);
                _host.Log.Info($"세븐끼리 연결 풀기: {r.StoreName}({r.StoreCode}) 세븐 {r.Kind} {r.SevDate:yyyy-MM-dd} ↔ {partnerKey}");
                var partner = partnerKey is null ? null
                    : _result.Rows.FirstOrDefault(x => !ReferenceEquals(x, r) && ReconcileLinks.IsOffset(x) && ReconcileLinks.OffsetKey(x) == partnerKey);
                var news = new List<ReconcileRow> { row };
                if (partner is not null) { var pr = ReconcileLinks.RevertOffset(partner); pr.Memo = partner.Memo; news.Add(pr); }
                ReplaceRows(r, news, partner);
                ShowTableHint("연결을 풀었어요. 두 건이 다시 확인 필요로 나와요.");
            });
            return;
        }
        if (!Ui.Confirm(this, $"이 연결을 풀까요?\n\n판매박사 {r.PanDate:M월 d일} {r.Kind} {r.PanAmount:N0}원 ↔ 세븐 {r.SevDate:M월 d일} {r.Kind} {r.SevAmount:N0}원\n\n" +
                              "두 건이 다시 '확인 필요'로 나뉘어요. 적어 둔 메모는 남아요.")) return;
        Ui.RunSafe(this, _host.Log, "연결 풀기", () =>
        {
            var (pan, sev) = _repo.Unlink(RowDay(r), r);
            _host.Log.Info($"직접 연결 풀기: {r.StoreName}({r.StoreCode}) {r.Kind} 판매박사 {r.PanDate:yyyy-MM-dd} ↔ 세븐 {r.SevDate:yyyy-MM-dd}");
            ReplaceRows(r, [pan, sev], null);
            ShowTableHint("연결을 풀었어요. 두 건이 다시 확인 필요로 나와요.");
        });
    }

    /// <summary>줄 r을 새 줄들로 바꾸고, 함께 묶인 반대쪽 줄(other)이 이 화면에 있으면 뺀 뒤 표·건수를 다시 그린다.</summary>
    private void ReplaceRows(ReconcileRow r, IReadOnlyList<ReconcileRow> news, ReconcileRow? other)
    {
        var day = RowDay(r);
        var list = _result.Rows.ToList();
        int at = list.IndexOf(r);
        if (at < 0) at = list.Count; else list.RemoveAt(at);
        if (other is not null)
        {
            int oi = list.FindIndex(x => ReferenceEquals(x, other)
                || (ReconcileLinks.IsSevOnly(other) && ReconcileLinks.IsSevOnly(x) && x.SevKey == other.SevKey)
                || (ReconcileLinks.IsPanOnly(other) && ReconcileLinks.IsPanOnly(x) && x.PanKey == other.PanKey)
                || (ReconcileLinks.CanOffsetRow(other) && ReconcileLinks.CanOffsetRow(x) && ReconcileLinks.OffsetKey(x) == ReconcileLinks.OffsetKey(other)));
            if (oi >= 0) { list.RemoveAt(oi); if (oi < at) at--; }
        }
        list.InsertRange(at, news);
        foreach (var n in news) _rowDay[n] = day;
        _result = _result with { Rows = list, Summary = ResultFilter.Summarize(list) };
        _side.Show(null, "", Color.Empty, Color.Empty, "", false, false);
        _grid.ClearSelection();
        FillGrid(keepScroll: true);
        if (GridRowOf(news[0]) is { } pick) { _grid.SelectedRow = pick; ShowSide(); }
        RefreshCounts();
    }

    /// <summary>표 위 안내 줄에 잠깐(6초) 알림을 보인다.</summary>
    private void ShowTableHint(string text)
    {
        _tableHint.Text = text;
        _tableHint.ForeColor = AppStyle.Pine;
        _hintTimer.Stop();
        _hintTimer.Start();
    }

    /// <summary>품목별 상세 창을 연다. 창에서 메모를 고치면 표에도 넣고 저장한다.</summary>
    // 상세 창은 한 번에 하나만 (2026-12-13) : 창을 만드는 동안(판매박사 바코드 읽기 1~2초) 다시 두 번 누르면
    // 그 클릭이 대기열에 남았다가 첫 창이 뜬 뒤 처리되어 같은 상세가 두 개 뜰 수 있었다
    private bool _detailOpen;

    private void OpenDetail(ReconcileRow d, bool input = false)
    {
        if (_detailOpen) return;
        _detailOpen = true;
        try { OpenDetailCore(d, input); }
        finally
        {
            // 창을 닫은 뒤 대기열에 남은 클릭도 무시하도록 한 박자 늦게 푼다
            if (IsHandleCreated && !IsDisposed) BeginInvoke(() => _detailOpen = false);
            else _detailOpen = false;
        }
    }

    private void OpenDetailCore(ReconcileRow d, bool input = false)
    {
        _host.Log.Info($"일정산 상세 열기: {d.StoreName}({d.StoreCode}) {d.Kind} 출고 {d.PanDate?.ToString("M/d") ?? "-"} 입고 {d.SevDate?.ToString("M/d") ?? "-"}");
        Ui.RunSafe(this, _host.Log, "일정산 상세 열기", () =>
        {
            Forms.CloseDetailForm f;
            var cursor = Cursor.Current;
            Cursor.Current = Cursors.WaitCursor;   // 창을 만드는 동안(판매박사 읽기) 기다리는 중임을 보임
            try { f = new Forms.CloseDetailForm(_host, d) { StartWithInput = input }; }
            finally { Cursor.Current = cursor; }
            using var _ = f;
            // 상세 창에서 포탈에 넣거나 금액을 새로 받으면 창을 닫기 전에도 뒤의 목록을 바로 다시 그림 (2026-12-13)
            f.PortalInputChanged += () => ApplyPortalInput(d, f);
            f.ShowDialog(FindForm());
            if (f.Memo == d.Memo.Trim()) return;
            SaveMemoOf(d, f.Memo);
            _grid.Invalidate();
            RefreshSide();
        });
    }

    // ---- 포탈에 넣은 건 (2026-12-13) : 금액 칸은 늘 정산 값, 넣은 뒤 받은 포탈 금액은 처리 칸 글에만 ----

    private static bool IsPortalInput(ReconcileRow r) => r.PortalInputAt is not null && r.Status == ReconcileStatus.세븐에없음;

    /// <summary>포탈 금액이 판매박사와 같은지 (금액을 못 받았으면 null).</summary>
    private static bool? PortalMatch(ReconcileRow r) =>
        !IsPortalInput(r) || r.PortalAmount is not { } a || r.PanAmount is not { } p ? null : a == (long)Math.Round(p, MidpointRounding.AwayFromZero);

    /// <summary>결과 행들의 출고일 범위에서 포탈에 입고를 넣은 기록을 읽는다. 못 읽어도 화면은 그대로 연다.</summary>
    private void LoadPortalInputs()
    {
        var days = _result.Rows.Where(r => r.Kind == TradeKind.입고 && r.PanDate is not null).Select(r => r.PanDate!.Value).ToList();
        if (days.Count == 0) return;
        try
        {
            foreach (var (k, v) in new PortalInputRepository(_host.Db).LastSuccess(days.Min(), days.Max())) _portalInputs[k] = v;
        }
        catch (Exception ex) { _host.Log.Warn($"포탈 입고 입력 기록 읽기 실패: {ex.Message}"); }
        foreach (var r in _result.Rows) MarkPortalInput(r);
    }

    /// <summary>
    /// 그 결과를 정산한 뒤에 포탈에 넣은 세븐 입고 이력 미존재 입고 건이면 처리를 '포탈에 넣음'으로 표시한다.
    /// 넣은 뒤 다시 정산한 결과에는 붙이지 않는다(그 정산이 포탈 자료를 새로 받아 다시 맞춰 봤으므로).
    /// </summary>
    private void MarkPortalInput(ReconcileRow r)
    {
        r.PortalInputAt = null;
        r.PortalAmount = null;
        if (r.Status != ReconcileStatus.세븐에없음 || r.Kind != TradeKind.입고 || r.PanDate is not { } p) return;
        if (!_portalInputs.TryGetValue((SevenWarhApi.NormalizeStore(r.StoreCode), p), out var mark)) return;
        if (mark.At <= RanAtOf(r)) return;
        r.PortalInputAt = mark.At;
        r.PortalAmount = mark.PortalAmount;
    }

    private DateTime RanAtOf(ReconcileRow r)
    {
        var day = RowDay(r);
        return _output.Days.FirstOrDefault(d => d.Date == day)?.RanAt ?? _output.RanAt;
    }

    /// <summary>참고 칸 : 엔진 참고 + "포탈에 입고 입력함 (M/D HH:mm)" (입고 건, 판매박사 출고일 = 포탈 입고일).</summary>
    private string NoteText(ReconcileRow d)
    {
        if (d.Kind != TradeKind.입고 || d.PanDate is not { } p
            || !_portalInputs.TryGetValue((SevenWarhApi.NormalizeStore(d.StoreCode), p), out var m)) return d.Note;
        var mark = PortalInputRepository.NoteText(m.At, m.PortalAmount);
        return d.Note.Length == 0 ? mark : d.Note + " · " + mark;
    }

    /// <summary>상세 창에서 넣은 결과(시각·포탈 금액)를 이 행에 반영하고 목록·건수를 다시 그린다.</summary>
    private void ApplyPortalInput(ReconcileRow d, Forms.CloseDetailForm f)
    {
        if (d.PanDate is not { } p) return;
        var key = (SevenWarhApi.NormalizeStore(d.StoreCode), p);
        if (f.PortalInputAt is { } at)
            _portalInputs[key] = new PortalInputRepository.InputMark(at, f.PortalAmount);
        else if (d.PortalInputAt is { } at0)
            _portalInputs[key] = new PortalInputRepository.InputMark(at0, d.PortalAmount);   // [다시 받기]로 금액만 새로 받음
        else return;
        MarkPortalInput(d);
        _host.Log.Info($"결과 목록 갱신 : {d.StoreName}({d.StoreCode}) 출고 {p:M/d} → 처리 {ProcessText(d)}" +
                       (d.PortalAmount is { } a ? $", 포탈 {a:N0}원" : ""));
        RefreshCounts();
        FillGrid(keepScroll: true);
    }

    private void SaveMemoOf(ReconcileRow d, string memo)
    {
        d.Memo = memo;
        Ui.RunSafe(this, _host.Log, "확인메모 저장", () =>
        {
            _repo.SaveMemo(RowDay(d), d, memo);
            _host.Log.Info($"확인메모 저장: 기준 출고일 {_date:yyyy-MM-dd} {d.StoreName}({d.StoreCode}) {d.Kind} " +
                           $"출고 {d.PanDate?.ToString("M/d") ?? "-"} 입고 {d.SevDate?.ToString("M/d") ?? "-"} — {(memo.Length == 0 ? "(지움)" : memo)}");
        });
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
