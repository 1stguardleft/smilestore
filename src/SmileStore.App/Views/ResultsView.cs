using SmileStore.App.Forms;
using SmileStore.Core.DailyClose;
using SmileStore.Core.Excel;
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
    private readonly ReconcileResult _result;
    private readonly CloseRepository _repo;
    // 포탈에 입고를 넣은 건 : (앞자리 0 뺀 점포코드, 입고일 = 출고일) → 마지막으로 넣은 시각 (requirement 5.8 "기록")
    private readonly Dictionary<(string Store, DateOnly Date), PortalInputRepository.InputMark> _portalInputs = new();

    private readonly DataGridView _grid = new();
    private readonly Dictionary<string, (AntdUI.Button Button, RowCategory[] Set)> _filterButtons = new();
    // 칸 (2026-12-13 : 한 칸이던 "상태"를 "대사 결과"·"처리" 두 칸으로 나눔, requirement 5.7)
    private const int ResultCol = 0;
    private const int ProcessCol = 1;      // 처리 : 확인 필요 건만. 누르면 확인 완료 체크·해제
    private const int NoteCol = 9;
    private const int MemoCol = 10;

    // 요약 카드 숫자(확인 완료 체크 때 바로 다시 셈)
    private Card? _checkCard;
    private Label? _checkTag, _checkNum, _checkHint;

    // 표 위 사용 안내 한 줄. 처리 칸을 누른 직후에는 잠깐(6초) 무엇이 바뀌었는지 알려 준다
    private readonly Label _tableHint = new()
    {
        Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft, AutoEllipsis = true,
        Font = AppStyle.Font(10.5f), ForeColor = AppStyle.TextSecondary, Margin = new Padding(0), Padding = new Padding(2, 0, 0, 0),
    };
    private const string TableHintText = "처리 칸을 누르면 '처리함'으로 바뀌어요 (한 번 더 누르면 풀려요) · 메모 칸에 적으면 바로 저장돼요 · 줄을 두 번 눌러도 자세히 볼 수 있어요";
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

    /// <param name="lookupBar">조회 모드에서 상단 왼쪽에 넣을 조회 조건 막대(null이면 일정산 수행 결과 모드).</param>
    /// <param name="rangeEnd">조회 모드에서 여러 날짜를 합쳐 볼 때 끝 날짜(date ~ rangeEnd). output.Days에 날짜별 결과가 있어야 한다.</param>
    /// <param name="filter">처음 보여 줄 상태들. null이면 확인 필요(남은 건이 없으면 전체).</param>
    public ResultsView(AppHost host, MainForm shell, DateOnly date, DailyCloseOutput output, Control? lookupBar = null,
                       DateOnly? rangeEnd = null, IEnumerable<RowCategory>? filter = null, string? storeFilter = null)
    {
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
        // 상단 : 결과 모드는 [돌아가기] + 오른쪽 버튼, 조회 모드는 화면 제목(일정산 조회) + 오른쪽 버튼 (2026-12-15)
        root.RowStyles.Add(_lookup ? new RowStyle(SizeType.AutoSize) : new RowStyle(SizeType.Absolute, 48));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));       // 결과 모드 : 제목 → (비상 띠) → 설명 / 조회 모드 : 조회 조건 카드
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 124));  // 요약(확인 필요 + 금액 3개, 한 카드)
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 54));   // 필터 탭 + [고른 줄 자세히 보기]
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 30));   // 표 위 사용 안내
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));   // 표
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 32));   // 하단 안내

        root.Controls.Add(BuildTopBar(), 0, 0);
        root.Controls.Add(BuildHeader(), 0, 1);
        root.Controls.Add(BuildSummary(), 0, 2);
        root.Controls.Add(BuildFilter(), 0, 3);
        _tableHint.Text = TableHintText;
        root.Controls.Add(_tableHint, 0, 4);
        root.Controls.Add(AppStyle.InCard(BuildGrid(), new Padding(1, 1, 1, 8)), 0, 5);
        root.Controls.Add(BuildBottom(), 0, 6);
        foreach (Control c in root.Controls) c.Margin = new Padding(0);

        _hintTimer.Tick += (_, _) => { _hintTimer.Stop(); _tableHint.Text = TableHintText; _tableHint.ForeColor = AppStyle.TextSecondary; };
        Disposed += (_, _) => _hintTimer.Dispose();
        // 배치 중에 글 폭을 바꾸면 카드·머리 높이가 다시 계산되지 않아(처음 열 때 조회 카드가 크게 남았음)
        // 배치가 끝난 뒤에 맞추고 다시 배치한다 (2026-12-15)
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
                foreach (var c in _wrapLabels.Concat(_cardWrapLabels)) { c.Parent?.PerformLayout(); c.Parent?.Parent?.PerformLayout(); }
                root.PerformLayout();
            });
        }
        Resize += (_, _) => QueueFit();
        HandleCreated += (_, _) => QueueFit();

        Controls.Add(root);
        FitWrapLabels();
    }

    /// <summary>머리의 설명·비상 띠가 화면 폭을 넘지 않고 줄을 바꾸게 한다.</summary>
    private void FitWrapLabels()
    {
        int w = Math.Max(300, Math.Min(1100, ClientSize.Width - 16));
        foreach (var l in _wrapLabels) l.MaximumSize = new Size(w, 0);
        int cw = Math.Max(300, ClientSize.Width - 16 - CardPad.Horizontal - 4);
        foreach (var l in _cardWrapLabels) l.MaximumSize = new Size(cw, 0);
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

        // 돌아가기는 다른 화면과 같은 흰 버튼 (UI 점검 2026-12-15 : 예전에는 글자 링크라 눈에 잘 안 띄었음)
        var back = AppStyle.SecondaryButton("‹  돌아가기");
        back.AutoSize = false; back.Height = AppStyle.BtnNormal; AppStyle.FitWidth(back, 40, 110);
        back.Anchor = AnchorStyles.Left; back.Margin = new Padding(0);
        back.Click += (_, _) => _shell.NavigateTo(NavKey.DailyClose);
        if (_lookup)
        {
            // 다른 화면과 같은 머리 : 메뉴 이름 제목 + 한 줄 설명 (2026-12-15, 예전에는 조회 조건 막대가 맨 위였음)
            var head = AppStyle.PageHead("일정산 조회", "기간과 점포를 고르면 저장해 둔 일정산 결과를 보여 줘요");
            head.Anchor = AnchorStyles.Left | AnchorStyles.Top;
            bar.Controls.Add(head, 0, 0);
        }
        else bar.Controls.Add(back, 0, 0);

        // 이 화면의 할 일은 결과 살펴보기라 초록 버튼은 두지 않음(엑셀 저장·다시 맞춰 보기 모두 흰 버튼)
        var buttons = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.LeftToRight, WrapContents = false, Anchor = _lookup ? AnchorStyles.Right | AnchorStyles.Top : AnchorStyles.Right, Margin = new Padding(0) };
        var excel = AppStyle.SecondaryButton("엑셀로 저장");
        excel.AutoSize = false; excel.Height = AppStyle.BtnNormal; AppStyle.FitWidth(excel, 44); excel.Margin = new Padding(0);
        excel.Click += (_, _) => Ui.RunSafe(this, _host.Log, "결과 엑셀 저장", SaveExcel);
        // 조치한 뒤 지금 자료로 다시 맞춰 보기 (2026-12-13) : 같은 기준 출고일로 일정산을 다시 실행. 여러 날짜를 합쳐 볼 때는 없음
        if (_rangeEnd is null)
        {
            var again = AppStyle.SecondaryButton("지금 자료로 다시 맞춰 보기");
            again.AutoSize = false; again.Height = AppStyle.BtnNormal; AppStyle.FitWidth(again, 44);
            again.Margin = new Padding(0, 0, 8, 0);
            again.Click += (_, _) => RerunClose();
            buttons.Controls.Add(again);
        }
        buttons.Controls.Add(excel);
        bar.Controls.Add(buttons, 1, 0);
        return bar;
    }

    /// <summary>
    /// [지금 자료로 다시 맞춰 보기] : 판매박사 전표나 포탈을 고친 뒤 같은 기준 출고일로 일정산을 다시 실행해 결과를 새로 본다.
    /// 확인메모·확인 완료는 남는다.
    /// </summary>
    private void RerunClose()
    {
        _grid.EndEdit();   // 적던 메모를 먼저 저장
        if (!Ui.Confirm(this,
                $"기준 출고일 {DateText(_date)}로 일정산을 다시 실행할까요?\n\n" +
                "판매박사 전표와 세븐 포탈 자료를 지금 값으로 다시 받아 맞춰 봐요.\n" +
                "고친 건은 결과가 바뀌고, 적어 둔 확인메모는 그대로 남아요."))
        {
            _host.Log.Info($"다시 맞춰 보기 취소: 기준 출고일 {_date:yyyy-MM-dd}");
            return;
        }
        _shell.RerunDailyClose(_date);
    }

    /// <summary>
    /// 지금 보고 있는 결과(프로그램 DB의 결과·확인메모)를 엑셀 1개로 저장하고 연다(2026-12-11 : 엑셀은 DB 결과를 보여 주는 양식).
    /// 저장 위치 : 완료\일정산결과_날짜.xlsx (같은 이름이 있으면 새로 덮어씀)
    /// </summary>
    private void SaveExcel()
    {
        _grid.EndEdit();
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

    /// <summary>조회 조건 카드의 안쪽 여백.</summary>
    private static readonly Padding CardPad = new(20, 12, 20, 12);

    /// <summary>
    /// 머리 : 결과 모드는 큰 제목(기준 출고일 … 정산 결과) → (비상 띠) → 자세한 정보,
    /// 조회 모드는 조회 조건 카드(기간·점포 막대 → 고른 기간 굵게 → 자세한 정보 → 비상 띠) (2026-12-15).
    /// </summary>
    private Control BuildHeader()
    {
        var parts = new List<string>();
        if (_result.Period is { } per)
        {
            parts.Add($"정산일 {per.SettleDate:M월 d일}");
            parts.Add($"판매박사 출고일 {per.PanFrom:M월 d일} ~ {per.PanTo:M월 d일}");
            parts.Add($"세븐 입고일 {per.SevFrom:M월 d일} ~ {per.SevTo:M월 d일}");
        }
        if (_rangeEnd is not null)
            parts.Add($"날짜별 결과 {_output.Days.Count}일을 합쳐서 보여 줘요 (날짜 = 출고일, 판매박사 쪽이 없으면 입고일)");
        if (!_output.PanmaeEmergency && _output.PanmaeDbTime is { } dbt) parts.Add($"판매박사 자료 {dbt:M월 d일 HH:mm} 기준");
        parts.Add($"{(_rangeEnd is null ? "" : "마지막으로 ")}정산한 시각 {_output.RanAt:M월 d일 HH:mm}");
        var meta = MetaFlow(parts);

        Label? band = null;
        // 비상 정산이면 눈에 띄는 노란 띠 (UI 점검 2026-12-15 : 예전에는 작은 회색 설명 줄에 묻혀 있었음)
        if (_output.PanmaeEmergency)
        {
            var when = _output.PanmaeDbTime is { } et ? $"({et:M월 d일 HH:mm} 기준)" : "";
            band = AppStyle.NoticeBand(_rangeEnd is null
                ? $"비상 정산이에요 — 판매박사 서버에 접속하지 못해 이 PC 자료{when}로 맞춰 봤어요. 서버에 다시 연결되면 한 번 더 정산해 주세요."
                : "이 기간에 비상 정산한 날이 있어요 — 판매박사 서버에 접속하지 못해 이 PC 자료로 맞춰 본 날이에요. 서버에 다시 연결되면 그날을 한 번 더 정산해 주세요.",
                "warn");
            band.Margin = new Padding(0, 8, 0, 0);
        }

        if (!_lookup)
        {
            var flow = new FlowLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, FlowDirection = FlowDirection.TopDown, WrapContents = false, Anchor = AnchorStyles.Left | AnchorStyles.Top, Margin = new Padding(0), Padding = new Padding(0, 6, 0, 12), BackColor = Color.Transparent };
            flow.Controls.Add(new Label { Text = $"기준 출고일 {DateText(_date)} 정산 결과", AutoSize = true, Font = AppStyle.PageTitle(), ForeColor = AppStyle.TextPrimary, Margin = new Padding(0, 0, 0, 4) });
            if (band is not null) { band.Margin = new Padding(0, 2, 0, 8); flow.Controls.Add(band); _wrapLabels.Add(band); }
            flow.Controls.Add(meta);
            _wrapLabels.Add(meta);
            return flow;
        }

        // 조회 모드 : 제목 아래 조회 조건 카드 (기간 고르기 → 그 기간의 요약 → 표 거르기 → 표 순서로 읽히게)
        var card = new Card { Dock = DockStyle.Fill, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Padding = CardPad, Margin = new Padding(0, 0, 0, 10) };
        var stack = new FlowLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, FlowDirection = FlowDirection.TopDown, WrapContents = false, Location = new Point(CardPad.Left, CardPad.Top), Margin = new Padding(0), BackColor = Color.Transparent };
        if (_lookupBar is not null) { _lookupBar.Margin = new Padding(0, 0, 0, 10); stack.Controls.Add(_lookupBar); }
        stack.Controls.Add(new Label { Text = ScopeText(), AutoSize = true, Font = AppStyle.Font(13f, true), ForeColor = AppStyle.TextPrimary, Margin = new Padding(0, 0, 0, 4) });
        stack.Controls.Add(meta);
        _cardWrapLabels.Add(meta);
        if (band is not null) { stack.Controls.Add(band); _cardWrapLabels.Add(band); }
        card.Controls.Add(stack);
        return card;
    }

    /// <summary>조회 카드의 굵은 한 줄 : 고른 기간(+ 점포).</summary>
    private string ScopeText()
    {
        var text = _rangeEnd is { } end
            ? $"{DateText(_date)} ~ {DateText(end)}  ({end.DayNumber - _date.DayNumber + 1}일 중 결과 {_output.Days.Count}일)"
            : $"{DateText(_date)} 하루";
        if (_storeFilter is { } s)
        {
            int stores = _result.Rows.Select(r => r.StoreCode).Distinct().Count();
            text += stores == 0 ? $"  ·  점포 ‘{s}’ : 맞는 점포 없음" : $"  ·  점포 ‘{s}’ {stores}곳";
        }
        return text;
    }

    /// <summary>
    /// 자세한 정보 한 묶음 : 항목마다 따로 붙여 화면이 좁으면 항목 사이에서만 줄을 바꾼다
    /// (예전에는 한 글로 이어 써서 "12월 15 / 일"처럼 날짜 중간에서 줄이 바뀌었음, 2026-12-15).
    /// </summary>
    private static FlowLayoutPanel MetaFlow(IReadOnlyList<string> parts)
    {
        var flow = new FlowLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, FlowDirection = FlowDirection.LeftToRight, WrapContents = true, Margin = new Padding(0), BackColor = Color.Transparent };
        for (int i = 0; i < parts.Count; i++)
        {
            var text = i < parts.Count - 1 ? parts[i] + "  ·" : parts[i];
            flow.Controls.Add(new Label { Text = text, AutoSize = true, Font = AppStyle.Font(10.5f), ForeColor = AppStyle.TextSecondary, Margin = new Padding(0, 0, 8, 2) });
        }
        return flow;
    }

    /// <summary>
    /// 요약 한 카드 (UI 정리안 2026-12-11) : 왼쪽 "확인할 건이 N건 있어요"(남으면 빨강, 없으면 초록) +
    /// 오른쪽 금액 3칸(판매박사 합계 · 세븐 합계 · 차이). 일치·0원·전체 건수는 아래 필터 탭에 숫자로 보인다.
    /// </summary>
    private Control BuildSummary()
    {
        var s = _result.Summary;
        var per = _result.Period;
        bool hasDiff = Math.Round(s.Diff) != 0;

        var outer = new Panel { Dock = DockStyle.Fill, Padding = new Padding(0, 4, 0, 10), Margin = new Padding(0) };
        var card = new Card { Dock = DockStyle.Fill, Padding = new Padding(1), Margin = new Padding(0) };
        var grid = Row(4);
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 34));
        for (int i = 0; i < 3; i++) grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 22));

        // 왼쪽 : 확인할 건(색이 바뀌는 칸)
        _checkCard = new Card { Dock = DockStyle.Fill, Radius = 11, Padding = new Padding(20, 12, 16, 10), Margin = new Padding(0) };
        var left = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, Margin = new Padding(0) };
        _checkTag = new Label { Text = "확인 필요", AutoSize = true, Font = AppStyle.Font(10f, true), Margin = new Padding(0, 0, 0, 2) };
        _checkNum = new Label { AutoSize = true, Font = AppStyle.Font(16f, true), ForeColor = AppStyle.TextPrimary, Margin = new Padding(0, 0, 0, 2) };
        _checkHint = new Label { AutoSize = true, Font = AppStyle.Font(10f), ForeColor = AppStyle.TextSecondary, Margin = new Padding(0) };
        left.Controls.Add(_checkTag); left.Controls.Add(_checkNum); left.Controls.Add(_checkHint);
        _checkCard.Controls.Add(left);
        grid.Controls.Add(_checkCard, 0, 0);

        grid.Controls.Add(AmountCell("판매박사 합계", per is null ? "판매박사 판매 전표" : $"출고 {per.PanFrom:M/d}~{per.PanTo:M/d}", s.PanSum, AppStyle.TextPrimary, ""), 1, 0);
        grid.Controls.Add(AmountCell("세븐 합계", per is null ? "세븐 입고 · 반품" : $"입고 {per.SevFrom:M/d}~{per.SevTo:M/d}", s.SevSum, AppStyle.TextPrimary, ""), 2, 0);
        grid.Controls.Add(AmountCell("차이 (세븐 − 판매박사)", "", s.Diff, hasDiff ? AppStyle.CheckRedText : AppStyle.OkGreenText,
            hasDiff ? "금액이 맞지 않아요" : "금액이 모두 맞아요"), 3, 0);

        card.Controls.Add(grid);
        outer.Controls.Add(card);
        RefreshCounts();
        return outer;
    }

    /// <summary>금액 한 칸 : 왼쪽 세로 구분선 + 항목 이름(기간) + 큰 금액 + (차이 칸만) 짧은 설명.</summary>
    private static Control AmountCell(string label, string range, decimal amount, Color numColor, string hint)
    {
        var cell = new Panel { Dock = DockStyle.Fill, Margin = new Padding(0), Padding = new Padding(18, 12, 14, 8), BackColor = AppStyle.CardBg };
        cell.Paint += (_, e) => { using var p = new Pen(AppStyle.Divider); e.Graphics.DrawLine(p, 0, 10, 0, cell.Height - 10); };
        var flow = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, Margin = new Padding(0) };
        flow.Controls.Add(new Label { Text = range.Length > 0 ? $"{label} · {range}" : label, AutoSize = true, Font = AppStyle.Font(10f), ForeColor = AppStyle.TextSecondary, Margin = new Padding(0, 0, 0, 4) });
        flow.Controls.Add(new Label { Text = $"{amount:N0}원", AutoSize = true, Font = AppStyle.Font(15f, true), ForeColor = numColor, Margin = new Padding(0, 0, 0, 2) });
        if (hint.Length > 0) flow.Controls.Add(new Label { Text = hint, AutoSize = true, Font = AppStyle.Font(10f), ForeColor = numColor, Margin = new Padding(0) });
        cell.Controls.Add(flow);
        return cell;
    }

    private Control BuildFilter()
    {
        var grid = Row(2);
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));

        var s = _result.Summary;
        var tabs = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.LeftToRight, WrapContents = false, Anchor = AnchorStyles.Left, Margin = new Padding(0) };
        tabs.Controls.Add(FilterButton("check", $"확인 필요  {PendingCount}", PendingSet));
        tabs.Controls.Add(FilterButton("done", $"처리함  {ProcessedCount}", ProcessedSet));
        tabs.Controls.Add(FilterButton("ok", $"일치  {s.OkCount}", OkSet));
        tabs.Controls.Add(FilterButton("zero", $"0원  {s.ZeroCount}", ZeroSet));
        tabs.Controls.Add(FilterButton("all", $"전체  {s.Total}", AllCategories));
        grid.Controls.Add(tabs, 0, 0);

        // 상세 창을 여는 눈에 보이는 길 (UI 점검 2026-12-15 : 예전에는 두 번 누르기·오른쪽 버튼으로만 열 수 있었음)
        var detail = AppStyle.SecondaryButton("고른 줄 자세히 보기");
        detail.AutoSize = false; detail.Height = AppStyle.BtnNormal; detail.Font = AppStyle.Font(10.5f, true); AppStyle.FitWidth(detail, 40);
        detail.Anchor = AnchorStyles.Right; detail.Margin = new Padding(8, 0, 0, 0);
        detail.Click += (_, _) =>
        {
            if (_grid.CurrentRow is { } cr && cr.Tag is ReconcileRow r) OpenDetail(cr.Index, r);
            else Ui.Info(this, "표에서 자세히 볼 줄을 먼저 한 번 눌러 골라 주세요.");
        };
        grid.Controls.Add(detail, 1, 0);
        return grid;
    }

    private AntdUI.Button FilterButton(string key, string text, RowCategory[] set)
    {
        var b = AppStyle.SecondaryButton(text);
        b.AutoSize = false; b.Height = AppStyle.BtnNormal; AppStyle.FitWidth(b, 32, 80); b.Margin = new Padding(0, 0, 8, 0);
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

        // 최소 폭 합을 약 1,100으로 줄여 1536×864 화면에서 가로 스크롤이 생기지 않게 (UI 점검 2026-12-15, 예전 약 1,170)
        string[] headers = ["결과", "처리", "점포", "구분", "출고일", "입고일", "판매박사", "세븐", "차이", "참고", "확인메모 (원인/조치)"];
        float[] weights = [115, 115, 170, 44, 56, 56, 85, 85, 80, 120, 190];
        int[] minWidths = [150, 156, 130, 50, 66, 66, 88, 88, 80, 90, 140]; // 결과: '판매박사 전표 없음'이 한 줄에, 처리: '포탈에 넣음 12/14'가 한 줄에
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
            if (i is 6 or 7 or 8) col.DefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleRight;
            if (i is 3 or 4 or 5) col.DefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleCenter;
            if (i is NoteCol or MemoCol) col.DefaultCellStyle.WrapMode = DataGridViewTriState.True;
            _grid.Columns.Add(col);
        }
        foreach (var i in new[] { ResultCol, ProcessCol, 2, NoteCol, MemoCol })
            _grid.Columns[i].HeaderCell.Style.Alignment = DataGridViewContentAlignment.MiddleLeft;

        // 처리 칸 : 체크 표시 + 글을 직접 그리고, 누르면 확인 완료를 체크·해제(확인 필요 건만, 바로 저장)
        _grid.CellPainting += PaintStatusBadge;
        _grid.CellPainting += PaintProcess;
        _grid.CellClick += OnProcessClick;
        _grid.CellMouseEnter += (_, e) =>
        {
            if (e.RowIndex >= 0 && e.ColumnIndex == ProcessCol && _grid.Rows[e.RowIndex].Tag is ReconcileRow d && CanConfirm(d))
                _grid.Cursor = Cursors.Hand;
        };
        _grid.CellMouseLeave += (_, _) => _grid.Cursor = Cursors.Default;
        _grid.CellEndEdit += OnMemoEdited;
        _grid.ColumnHeaderMouseClick += OnHeaderClick;

        // 메모 삭제 : 줄에서 마우스 오른쪽 버튼 → "메모 삭제", 또는 줄을 고르고 Delete 키
        var menu = new ContextMenuStrip { Font = AppStyle.Font(10f) };
        var detail = new ToolStripMenuItem("자세히 보기 (품목별)") { Font = AppStyle.Font(10f, true) };
        detail.Click += (_, _) => { if (_grid.CurrentRow?.Tag is ReconcileRow r) OpenDetail(_grid.CurrentRow.Index, r); };
        menu.Items.Add(detail);
        var del = new ToolStripMenuItem("메모 삭제");
        del.Click += (_, _) => DeleteMemos(SelectedRows());
        menu.Items.Add(del);
        // 상세 창 (2026-12-11) : 메모·처리 칸을 뺀 칸을 두 번 누르면 품목별 상세
        _grid.CellDoubleClick += (_, e) =>
        {
            if (e.RowIndex < 0 || e.ColumnIndex is MemoCol or ProcessCol) return;
            if (_grid.Rows[e.RowIndex].Tag is ReconcileRow r) OpenDetail(e.RowIndex, r);
        };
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

    private static readonly Color BadgeRedBg = Color.FromArgb(0xFE, 0xE4, 0xE2);
    private static readonly Color BadgeGreenBg = Color.FromArgb(0xD5, 0xEE, 0xDD);
    private static readonly Color BadgeBlueBg = Color.FromArgb(0xDF, 0xEC, 0xFA);

    /// <summary>대사 결과 칸을 둥근 색 배지로 그린다(확인 필요 빨강 · 일치 초록 · 0원 회색). 처리와 관계없이 대사 결과 그대로.</summary>
    private void PaintStatusBadge(object? sender, DataGridViewCellPaintingEventArgs e)
    {
        if (e.ColumnIndex != ResultCol || e.RowIndex < 0 || e.Graphics is null) return;
        if (_grid.Rows[e.RowIndex].Tag is not ReconcileRow d) return;
        e.PaintBackground(e.CellBounds, true);

        var (fore, fill) = ResultOf(d) switch
        {
            RowCategory.금액불일치 or RowCategory.세븐없음 or RowCategory.판매박사없음 => (AppStyle.CheckRedText, BadgeRedBg),
            RowCategory.일치 => (AppStyle.OkGreenText, BadgeGreenBg),
            _ => (AppStyle.TextSecondary, AppStyle.Subtle),
        };
        var text = Convert.ToString(e.Value) ?? "";
        var font = AppStyle.Font(10f, true);
        var g = e.Graphics;
        var size = TextRenderer.MeasureText(g, text, font);
        int h = 24, w = Math.Min(e.CellBounds.Width - 14, size.Width + 16);
        var r = new Rectangle(e.CellBounds.X + 8, e.CellBounds.Y + (e.CellBounds.Height - h) / 2, w, h);
        var old = g.SmoothingMode;
        g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        using (var path = AppStyle.RoundedPath(r, h / 2))
        using (var b = new SolidBrush(fill))
            g.FillPath(b, path);
        g.SmoothingMode = old;
        TextRenderer.DrawText(g, text, font, r, fore,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis);
        e.Handled = true;
    }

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

    private static Color ProcessColor(ReconcileRow d) => ProcessOf(d) switch
    {
        RowCategory.확인전 => AppStyle.CheckRedText,
        RowCategory.확인완료 => AppStyle.OkGreenText,
        RowCategory.포탈입력 => PortalMatch(d) is false ? AppStyle.Attn : AppStyle.Info,
        _ => AppStyle.TextSecondary,
    };

    /// <summary>처리 칸 : 체크 칸(확인 완료면 체크됨) + 글. 확인 필요가 아닌 줄은 빈 칸.</summary>
    private void PaintProcess(object? sender, DataGridViewCellPaintingEventArgs e)
    {
        if (e.ColumnIndex != ProcessCol || e.RowIndex < 0 || e.Graphics is null) return;
        if (_grid.Rows[e.RowIndex].Tag is not ReconcileRow d) return;
        e.PaintBackground(e.CellBounds, true);
        e.Handled = true;
        if (ProcessOf(d) is null) return;

        var g = e.Graphics;
        int x = e.CellBounds.X + 8;
        if (CanConfirm(d))
        {
            var state = d.Confirmed ? System.Windows.Forms.VisualStyles.CheckBoxState.CheckedNormal
                                    : System.Windows.Forms.VisualStyles.CheckBoxState.UncheckedNormal;
            var box = CheckBoxRenderer.GetGlyphSize(g, state);
            CheckBoxRenderer.DrawCheckBox(g, new Point(x, e.CellBounds.Y + (e.CellBounds.Height - box.Height) / 2), state);
            x += box.Width + 6;
        }
        var r = new Rectangle(x, e.CellBounds.Y, e.CellBounds.Right - x - 4, e.CellBounds.Height);
        TextRenderer.DrawText(g, ProcessText(d), AppStyle.Font(10f, true), r, ProcessColor(d),
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.WordBreak | TextFormatFlags.EndEllipsis);
    }

    /// <summary>
    /// 처리 칸을 누르면 확인 완료(처리함)를 체크·해제하고 바로 저장한다.
    /// UI 점검 2026-12-15 : 누른 줄이 바로 사라지면 잘못 눌렀을 때 되돌리기 어려워서, 그 줄은 지금 탭에 흐리게 남겨 두고
    /// (한 번 더 누르면 되돌아감) 탭을 바꾸거나 다시 정렬할 때 정리한다. 표 위 안내 줄에 6초 동안 무엇이 바뀌었는지 보여 준다.
    /// </summary>
    private void OnProcessClick(object? sender, DataGridViewCellEventArgs e)
    {
        if (e.ColumnIndex != ProcessCol || e.RowIndex < 0) return;
        var gridRow = _grid.Rows[e.RowIndex];
        if (gridRow.Tag is not ReconcileRow d || !CanConfirm(d)) return;
        _grid.EndEdit();
        bool on = !d.Confirmed;
        bool saved = Ui.RunSafe(this, _host.Log, "확인 완료 저장", () =>
        {
            _repo.SetConfirmed(RowDay(d), d, on);
            _host.Log.Info($"확인 완료 {(on ? "체크" : "해제")}: {d.StoreName}({d.StoreCode}) {d.Kind} " +
                           $"출고 {d.PanDate?.ToString("M/d") ?? "-"} 입고 {d.SevDate?.ToString("M/d") ?? "-"}");
        });
        // 건수·줄 모양만 다시 맞춘다(이벤트 안에서 표를 바로 바꾸지 않게 미룸)
        BeginInvoke(() =>
        {
            RefreshCounts();
            if (gridRow.DataGridView == _grid && ReferenceEquals(gridRow.Tag, d))
            {
                StyleRow(gridRow, d);
                _grid.InvalidateRow(gridRow.Index);
            }
            if (!saved) return;
            var who = string.IsNullOrEmpty(d.StoreName) ? d.StoreCode : d.StoreName;
            _tableHint.Text = on
                ? $"{who} 줄을 '처리함'으로 바꿨어요. 잘못 눌렀으면 그 줄 처리 칸을 한 번 더 누르세요."
                : $"{who} 줄의 '처리함'을 풀었어요. 다시 '확인 필요'예요.";
            _tableHint.ForeColor = AppStyle.Pine;
            _hintTimer.Stop();
            _hintTimer.Start();
        });
    }

    /// <summary>한 줄의 처리 글·풍선 도움말·색. 지금 탭에 들지 않게 된 줄(방금 처리한 줄)은 흐리게.</summary>
    private void StyleRow(DataGridViewRow row, ReconcileRow d)
    {
        row.Cells[ProcessCol].Value = ProcessText(d);
        var tip = "";
        if (ProcessOf(d) == RowCategory.포탈입력)
            tip = $"{d.PortalInputAt:M/d HH:mm} 포탈에 입고를 넣었어요. 다음 일정산에서 다시 맞춰 봐요." +
                  (d.PortalAmount is { } pa ? $"\n포탈 금액 {pa:N0}원 ({(PortalMatch(d) == true ? "판매박사와 같아요" : "판매박사와 달라요")})"
                                            : "\n(넣은 뒤 금액을 받지 못했어요 : 자세히 보기 → [다시 받기])") +
                  "\n누르면 '처리함'으로 바뀌어요";
        else if (CanConfirm(d))
            tip = d.Confirmed ? "누르면 '처리함'이 풀려요" : "누르면 '처리함'으로 바뀌어요";
        row.Cells[ProcessCol].ToolTipText = tip;

        bool pending = Pending(d);
        // 빨간 강조는 확인 필요(아직 처리 안 함)에만
        row.DefaultCellStyle.BackColor = pending ? AppStyle.CheckRedBg : Color.Empty;
        row.Cells[MemoCol].Style.BackColor = pending ? AppStyle.MemoYellow : Color.Empty;
        row.DefaultCellStyle.ForeColor = d.Status == ReconcileStatus.확인불필요0원 || !Matches(d, _cats) ? AppStyle.Faint : Color.Empty;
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
    private IComparable? SortKey(ReconcileRow r, int col) => col switch
    {
        ResultCol => r.Rank,
        ProcessCol => ProcessOf(r) is { } p ? (int)p : null,
        2 => string.IsNullOrEmpty(r.StoreName) ? r.StoreCode : r.StoreName,
        3 => r.Kind.ToString(),
        4 => r.PanDate,
        5 => r.SevDate,
        6 => r.PanAmount,
        7 => r.SevAmount,
        8 => r.Diff,
        NoteCol => NoteText(r),
        MemoCol => r.Memo,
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
        int top = keepScroll ? _grid.FirstDisplayedScrollingRowIndex : -1;
        foreach (var (b, set) in _filterButtons.Values) AppStyle.SetToggle(b, Is(set));

        foreach (DataGridViewColumn c in _grid.Columns)
            c.HeaderCell.SortGlyphDirection = c.Index != _sortCol ? SortOrder.None
                : _sortAsc ? SortOrder.Ascending : SortOrder.Descending;

        _grid.Rows.Clear();
        foreach (var d in Filtered())
        {
            int idx = _grid.Rows.Add(
                CategoryText(ResultOf(d)),   // 화면은 쉬운 말("세븐 입고 없음" 등), 엑셀은 Core 글 그대로
                ProcessText(d),
                string.IsNullOrEmpty(d.StoreName) ? d.StoreCode : $"{d.StoreName} ({d.StoreCode})",
                d.Kind.ToString(),
                d.PanDate?.ToString("M/d") ?? "",
                d.SevDate?.ToString("M/d") ?? "",
                d.PanAmount?.ToString("N0") ?? "",
                d.SevAmount?.ToString("N0") ?? "",
                d.Diff.ToString("N0"),
                NoteText(d),
                d.Memo);
            var row = _grid.Rows[idx];
            row.Tag = d;
            StyleRow(row, d);
        }
        if (top >= 0 && _grid.Rows.Count > 0)
            _grid.FirstDisplayedScrollingRowIndex = Math.Min(top, _grid.Rows.Count - 1); // 체크한 뒤에도 보던 자리 그대로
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
            _checkCard.EdgeColor = _checkCard.FillColor;
            _checkTag.Text = check > 0 ? $"확인 필요 전체 {check:N0}건 · 처리함 {done:N0}건" : "확인 필요";
            _checkTag.ForeColor = any ? AppStyle.CheckRedText : AppStyle.OkGreenText;
            _checkNum.Text = any ? $"확인 필요 {pending:N0}건이 남았어요" : "확인 필요한 건이 없어요";
            _checkNum.ForeColor = any ? AppStyle.CheckRedText : AppStyle.OkGreenText;
            _checkHint.Text = any ? "빨간 줄을 살펴보고 처리 칸을 눌러 주세요."
                                  : "모두 일치하거나 처리를 마쳤어요.";
            _checkCard.Invalidate(true);
        }
        if (_filterButtons.TryGetValue("check", out var cb)) { cb.Button.Text = $"확인 필요  {pending}"; AppStyle.FitWidth(cb.Button, 32, 80); }
        if (_filterButtons.TryGetValue("done", out var db)) { db.Button.Text = $"처리함  {done}"; AppStyle.FitWidth(db.Button, 32, 80); }
    }

    /// <summary>품목별 상세 창을 연다. 창에서 메모를 고치면 표에도 넣고 저장한다.</summary>
    // 상세 창은 한 번에 하나만 (2026-12-13) : 창을 만드는 동안(판매박사 바코드 읽기 1~2초) 다시 두 번 누르면
    // 그 클릭이 대기열에 남았다가 첫 창이 뜬 뒤 처리되어 같은 상세가 두 개 뜰 수 있었다
    private bool _detailOpen;

    private void OpenDetail(int rowIndex, ReconcileRow d)
    {
        if (_detailOpen) return;
        _detailOpen = true;
        try { OpenDetailCore(rowIndex, d); }
        finally
        {
            // 창을 닫은 뒤 대기열에 남은 클릭도 무시하도록 한 박자 늦게 푼다
            if (IsHandleCreated && !IsDisposed) BeginInvoke(() => _detailOpen = false);
            else _detailOpen = false;
        }
    }

    private void OpenDetailCore(int rowIndex, ReconcileRow d)
    {
        _grid.EndEdit();
        _host.Log.Info($"일정산 상세 열기: {d.StoreName}({d.StoreCode}) {d.Kind} 출고 {d.PanDate?.ToString("M/d") ?? "-"} 입고 {d.SevDate?.ToString("M/d") ?? "-"}");
        Ui.RunSafe(this, _host.Log, "일정산 상세 열기", () =>
        {
            Forms.CloseDetailForm f;
            var cursor = Cursor.Current;
            Cursor.Current = Cursors.WaitCursor;   // 창을 만드는 동안(판매박사 읽기) 기다리는 중임을 보임
            try { f = new Forms.CloseDetailForm(_host, d); }
            finally { Cursor.Current = cursor; }
            using var _ = f;
            // 상세 창에서 포탈에 넣거나 금액을 새로 받으면 창을 닫기 전에도 뒤의 목록을 바로 다시 그림 (2026-12-13)
            f.PortalInputChanged += () => ApplyPortalInput(d, f);
            f.ShowDialog(FindForm());
            if (f.Memo == d.Memo.Trim()) return;
            // 창에서 넣은 뒤 목록을 다시 그렸으면 줄 순서가 바뀌었을 수 있어 그 건의 줄을 찾아 넣음
            var gridRow = _grid.Rows.Cast<DataGridViewRow>().FirstOrDefault(r => ReferenceEquals(r.Tag, d))
                          ?? (rowIndex < _grid.Rows.Count ? _grid.Rows[rowIndex] : null);
            if (gridRow is not null) gridRow.Cells[MemoCol].Value = f.Memo;
            SaveMemoOf(d, f.Memo);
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

    private void OnMemoEdited(object? sender, DataGridViewCellEventArgs e)
    {
        if (e.ColumnIndex != MemoCol || e.RowIndex < 0) return;
        var row = _grid.Rows[e.RowIndex];
        if (row.Tag is not ReconcileRow d) return;
        SaveMemoOf(d, Convert.ToString(row.Cells[MemoCol].Value) ?? "");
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

    private Control BuildBottom()
    {
        return new Label
        {
            Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft,
            AutoEllipsis = true,
            Font = AppStyle.Font(10f), ForeColor = AppStyle.TextSecondary, Padding = new Padding(4, 0, 0, 0),
            Text = "메모를 지우려면 줄을 고르고 Delete 키(또는 오른쪽 버튼 → 메모 삭제) · [엑셀로 저장]을 누르면 완료 폴더에 저장되고 바로 열려요",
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
