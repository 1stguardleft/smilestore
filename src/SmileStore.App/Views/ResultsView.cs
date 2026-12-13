using SmileStore.App.Forms;
using SmileStore.Core.DailyClose;
using SmileStore.Core.Excel;
using SmileStore.Core.Portal;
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
    // 포탈에 입고를 넣은 건 : (앞자리 0 뺀 점포코드, 입고일 = 출고일) → 마지막으로 넣은 시각 (requirement 5.8 "기록")
    private readonly Dictionary<(string Store, DateOnly Date), PortalInputRepository.InputMark> _portalInputs = new();

    private readonly DataGridView _grid = new();
    private readonly Dictionary<string, (AntdUI.Button Button, RowCategory[] Set)> _filterButtons = new();
    private const int MemoCol = 9;
    private const int ConfirmCol = 10;     // 확인 완료 체크(확인 필요 건만)

    // 요약 카드 숫자(확인 완료 체크 때 바로 다시 셈)
    private Card? _checkCard;
    private Label? _checkTag, _checkNum, _checkHint;

    /// <summary>아직 확인이 남은 건 : 확인 필요 상태이면서 확인 완료 체크가 없는 건.</summary>
    private static bool Pending(ReconcileRow r) => r.Status.NeedsCheck() && !r.Confirmed && r.PortalInputAt is null;

    /// <summary>일치로 관리하는 건 : 원래 일치 + 확인 완료로 체크한 확인 필요 건.</summary>
    private static bool AsOk(ReconcileRow r) => r.Status == ReconcileStatus.일치 || (r.Status.NeedsCheck() && r.Confirmed);

    private int PendingCount => _result.Rows.Count(Pending);

    /// <summary>확인 완료로 체크해 일치로 넘긴 건(강제 일치).</summary>
    private static bool ForcedOk(ReconcileRow r) => r.Status.NeedsCheck() && r.Confirmed;
    private int ForcedCount => _result.Rows.Count(ForcedOk);

    // 일치 목록 안에서 "확인 완료 건만 보기" 토글(일치 필터일 때만 보임)
    private AntdUI.Button? _forcedToggle;
    private int OkCount => _result.Rows.Count(AsOk);

    /// <summary>일정산 조회 화면 안에서 쓰는 모드(DB에 저장된 결과를 보여 줌, '돌아가기' 없음).</summary>
    private readonly bool _lookup;
    private readonly Control? _lookupBar;

    /// <summary>조회 모드에서 여러 날짜를 합쳐 볼 때 끝 날짜(_date ~ _rangeEnd). 하루만 보면 null.</summary>
    private readonly DateOnly? _rangeEnd;

    /// <summary>여러 날짜를 합쳐 볼 때 각 행이 어느 날짜 결과에서 왔는지(메모·확인 완료 저장용).</summary>
    private readonly Dictionary<ReconcileRow, DateOnly> _rowDay = new(ReferenceEqualityComparer.Instance);

    /// <summary>필터 탭·토글을 사용자가 바꿨을 때(조회 화면의 상태 고르기와 맞추기용).</summary>
    public event Action<IReadOnlySet<RowCategory>>? FilterChanged;

    /// <summary>
    /// 화면에 보이는 상태(행마다 정확히 하나). 확인 필요 건을 확인 완료로 체크하면 '일치 (확인 완료)'로 넘어간다.
    /// 세븐 입고 이력 미존재 건을 정산 뒤 포탈에 넣었으면 '포탈에 입고 넣음'(확인 필요 건수에서 빠짐, 다음 정산 때 다시 대사).
    /// 상태 필터는 이 중 여러 개를 골라 보는 방식이고, 표 위 탭은 자주 쓰는 묶음이다.
    /// </summary>
    public enum RowCategory { 금액불일치, 세븐없음, 판매박사없음, 포탈입력, 확인완료, 일치, 영원 }

    public static string CategoryText(RowCategory c) => c switch
    {
        RowCategory.금액불일치 => "금액 불일치",
        RowCategory.세븐없음 => "세븐 입고 이력 미존재",
        RowCategory.판매박사없음 => "판매박사 판매 전표 미존재",
        RowCategory.포탈입력 => "포탈에 입고 넣음 (다음 정산 때 확인)",
        RowCategory.확인완료 => "일치 (확인 완료)",
        RowCategory.일치 => "일치",
        _ => "확인 불필요 (0원)",
    };

    public static RowCategory CategoryOf(ReconcileRow r) =>
        r.Status.NeedsCheck() && r.Confirmed ? RowCategory.확인완료
        : r.Status == ReconcileStatus.세븐에없음 && r.PortalInputAt is not null ? RowCategory.포탈입력
        : r.Status switch
        {
            ReconcileStatus.금액다름 => RowCategory.금액불일치,
            ReconcileStatus.세븐에없음 => RowCategory.세븐없음,
            ReconcileStatus.판매박사에없음 => RowCategory.판매박사없음,
            ReconcileStatus.확인불필요0원 => RowCategory.영원,
            _ => RowCategory.일치,
        };

    public static readonly RowCategory[] AllCategories = Enum.GetValues<RowCategory>();
    // 포탈에 넣은 건은 확인 필요 목록에 함께 보이되(무엇을 넣었는지 보이게) 건수에는 세지 않는다
    private static readonly RowCategory[] CheckSet = [RowCategory.금액불일치, RowCategory.세븐없음, RowCategory.판매박사없음, RowCategory.포탈입력];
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
    /// <param name="rangeEnd">조회 모드에서 여러 날짜를 합쳐 볼 때 끝 날짜(date ~ rangeEnd). output.Days에 날짜별 결과가 있어야 한다.</param>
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
            foreach (var de in output.Days)
            {
                foreach (var r in de.Result.Rows) _rowDay[r] = de.Date;
                _repo.ApplyMemos(de.Date, de.Result.Rows);
            }
        }
        else _repo.ApplyMemos(_date, _result.Rows);
        LoadPortalInputs();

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
        var root = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 6, BackColor = AppStyle.PageBg };
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, _lookup ? 48 : 40));   // 상단바(조회 모드는 날짜 고르기)
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 84));   // 제목
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 124));  // 요약(확인할 건 + 금액 3개, 한 카드)
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 54));   // 필터
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));   // 표
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 32));   // 하단 안내

        root.Controls.Add(BuildTopBar(), 0, 0);
        root.Controls.Add(BuildHeader(), 0, 1);
        root.Controls.Add(BuildSummary(), 0, 2);
        root.Controls.Add(BuildFilter(), 0, 3);
        root.Controls.Add(AppStyle.InCard(BuildGrid(), new Padding(1, 1, 1, 8)), 0, 4);
        root.Controls.Add(BuildBottom(), 0, 5);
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
        var excel = AppStyle.PineButton("엑셀로 저장");
        excel.AutoSize = false; excel.Height = 36; excel.Font = AppStyle.Font(10f, true); AppStyle.FitWidth(excel, 44); excel.Margin = new Padding(0);
        excel.Click += (_, _) => Ui.RunSafe(this, _host.Log, "결과 엑셀 저장", SaveExcel);
        buttons.Controls.Add(excel);
        bar.Controls.Add(buttons, 1, 0);
        return bar;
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
            parts.Add($"날짜별 결과 {_output.Days.Count}일을 합쳐서 보여 줘요 (날짜 = 출고일, 판매박사 쪽이 없으면 입고일)");
        if (_output.PanmaeDbTime is { } dbt) parts.Add($"판매박사 DB {dbt:M월 d일 HH:mm} 기준");
        parts.Add($"{(_rangeEnd is null ? "" : "마지막으로 ")}정산한 시각 {_output.RanAt:M월 d일 HH:mm}");
        var sub = string.Join("  ·  ", parts);
        flow.Controls.Add(new Label { Text = sub, AutoSize = true, Font = AppStyle.Font(9.5f), ForeColor = AppStyle.Faint, Margin = new Padding(1, 0, 0, 0) });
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
        _checkTag = new Label { Text = "확인 필요", AutoSize = true, Font = AppStyle.Font(9.5f, true), Margin = new Padding(0, 0, 0, 2) };
        _checkNum = new Label { AutoSize = true, Font = AppStyle.Font(16f, true), ForeColor = AppStyle.TextPrimary, Margin = new Padding(0, 0, 0, 2) };
        _checkHint = new Label { AutoSize = true, Font = AppStyle.Font(9.5f), ForeColor = AppStyle.TextSecondary, Margin = new Padding(0) };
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
        flow.Controls.Add(new Label { Text = range.Length > 0 ? $"{label} · {range}" : label, AutoSize = true, Font = AppStyle.Font(9.5f), ForeColor = AppStyle.TextSecondary, Margin = new Padding(0, 0, 0, 4) });
        flow.Controls.Add(new Label { Text = $"{amount:N0}원", AutoSize = true, Font = AppStyle.Font(15f, true), ForeColor = numColor, Margin = new Padding(0, 0, 0, 2) });
        if (hint.Length > 0) flow.Controls.Add(new Label { Text = hint, AutoSize = true, Font = AppStyle.Font(9f), ForeColor = numColor, Margin = new Padding(0) });
        cell.Controls.Add(flow);
        return cell;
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
        tabs.Controls.Add(FilterButton("ok", $"일치  {OkCount}", OkSet));
        tabs.Controls.Add(FilterButton("zero", $"0원  {s.ZeroCount}", ZeroSet));
        tabs.Controls.Add(FilterButton("all", $"전체  {s.Total}", AllCategories));
        grid.Controls.Add(tabs, 0, 0);

        grid.Controls.Add(new Label
        {
            Text = "확인 완료에 체크하면 '일치'로 넘어가요.",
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

    private AntdUI.Button FilterButton(string key, string text, RowCategory[] set)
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
        _grid.CellPainting += PaintStatusBadge;
        _grid.CellValueChanged += OnConfirmChanged;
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
        // 상세 창 (2026-12-11) : 메모·확인 완료 칸을 뺀 칸을 두 번 누르면 품목별 상세
        _grid.CellDoubleClick += (_, e) =>
        {
            if (e.RowIndex < 0 || e.ColumnIndex is MemoCol or ConfirmCol) return;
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

    /// <summary>상태 칸을 둥근 색 배지로 그린다(글자와 색을 함께 : 확인 필요 빨강 · 일치 초록 · 0원 회색).</summary>
    private void PaintStatusBadge(object? sender, DataGridViewCellPaintingEventArgs e)
    {
        if (e.ColumnIndex != 0 || e.RowIndex < 0 || e.Graphics is null) return;
        if (_grid.Rows[e.RowIndex].Tag is not ReconcileRow d) return;
        e.PaintBackground(e.CellBounds, true);

        var cat = CategoryOf(d);
        var (fore, fill) = cat switch
        {
            RowCategory.금액불일치 or RowCategory.세븐없음 or RowCategory.판매박사없음 => (AppStyle.CheckRedText, BadgeRedBg),
            RowCategory.확인완료 or RowCategory.일치 => (AppStyle.OkGreenText, BadgeGreenBg),
            RowCategory.포탈입력 => PortalMatch(d) switch
            {
                true => (AppStyle.OkGreenText, BadgeGreenBg),
                false => (AppStyle.Attn, AppStyle.AttnBadgeBg),
                null => (AppStyle.Info, BadgeBlueBg),
            },
            _ => (AppStyle.TextSecondary, AppStyle.Subtle),
        };
        var text = Convert.ToString(e.Value) ?? "";
        var font = AppStyle.Font(9.5f, true);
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
        0 => AsOk(r) ? (int)ReconcileStatus.일치 : r.PortalInputAt is not null && r.Status == ReconcileStatus.세븐에없음 ? 7 : r.Rank,
        1 => string.IsNullOrEmpty(r.StoreName) ? r.StoreCode : r.StoreName,
        2 => r.Kind.ToString(),
        3 => r.PanDate,
        4 => ShownSevDate(r),
        5 => r.PanAmount,
        6 => ShownSevAmount(r),
        7 => ShownDiff(r),
        8 => NoteText(r),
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
                StatusText(d),
                string.IsNullOrEmpty(d.StoreName) ? d.StoreCode : $"{d.StoreName} ({d.StoreCode})",
                d.Kind.ToString(),
                d.PanDate?.ToString("M/d") ?? "",
                ShownSevDate(d)?.ToString("M/d") ?? "",
                d.PanAmount?.ToString("N0") ?? "",
                ShownSevAmount(d)?.ToString("N0") ?? "",
                ShownDiff(d).ToString("N0"),
                NoteText(d),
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
            else if (d.PortalInputAt is { } pin && d.Status == ReconcileStatus.세븐에없음)
            {
                // 포탈에 넣은 건 : 빨간 바탕 대신 그대로, 입고일·세븐·차이는 넣은 뒤 받은 포탈 금액(파란 글씨) (다음 정산에서 다시 맞춰 봄)
                row.Cells[0].Style.Font = AppStyle.Font(10f, true);
                row.Cells[0].ToolTipText = $"원래 상태 : {d.Status.ToDisplay()} · {pin:M/d HH:mm} 포탈에 입고 넣음 (다음 일정산에서 다시 맞춰 봐요)";
                foreach (var c in new[] { 4, 6, 7 })
                {
                    row.Cells[c].Style.ForeColor = AppStyle.Info;
                    row.Cells[c].ToolTipText = d.PortalAmount is null
                        ? "포탈에 넣은 뒤 금액을 받지 못했어요 (상세 → [다시 받기])"
                        : $"포탈에 넣은 뒤 받은 금액이에요 ({pin:M/d HH:mm}). 정산 결과는 다음 일정산 때 바뀌어요";
                }
                if (PortalMatch(d) is false) row.Cells[7].Style.ForeColor = AppStyle.Attn;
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
        if (_checkCard is not null && _checkNum is not null && _checkTag is not null && _checkHint is not null)
        {
            bool any = pending > 0;
            _checkCard.FillColor = any ? AppStyle.CheckRedBg : AppStyle.OkGreenBg;
            _checkCard.EdgeColor = _checkCard.FillColor;
            _checkTag.Text = "확인 필요";
            _checkTag.ForeColor = any ? AppStyle.CheckRedText : AppStyle.OkGreenText;
            _checkNum.Text = any ? $"확인할 건이 {pending:N0}건 있어요" : "확인할 건이 없어요";
            _checkNum.ForeColor = any ? AppStyle.CheckRedText : AppStyle.OkGreenText;
            _checkHint.Text = any ? "빨간 줄을 확인하고 메모를 남기거나 '확인 완료'에 체크하세요. 줄을 두 번 누르면 품목별로 자세히 볼 수 있어요." : "모든 건이 일치하거나 확인을 마쳤어요.";
            _checkCard.Invalidate(true);
        }
        if (_filterButtons.TryGetValue("check", out var cb)) { cb.Button.Text = $"확인 필요  {pending}"; AppStyle.FitWidth(cb.Button, 32, 80); }
        if (_filterButtons.TryGetValue("ok", out var ob)) { ob.Button.Text = $"일치  {ok}"; AppStyle.FitWidth(ob.Button, 32, 80); }
        if (_forcedToggle is not null) { _forcedToggle.Text = $"확인 완료 건만 보기  {ForcedCount}"; AppStyle.FitWidth(_forcedToggle, 40); }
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

    // ---- 포탈에 넣은 건의 화면 값 (2026-12-13) : 저장된 정산 결과 대신 넣은 뒤 받은 포탈 금액으로 보여 줌 ----

    private static bool IsPortalInput(ReconcileRow r) => r.PortalInputAt is not null && r.Status == ReconcileStatus.세븐에없음;

    /// <summary>포탈 금액이 판매박사와 같은지 (금액을 못 받았으면 null).</summary>
    private static bool? PortalMatch(ReconcileRow r) =>
        !IsPortalInput(r) || r.PortalAmount is not { } a || r.PanAmount is not { } p ? null : a == (long)Math.Round(p, MidpointRounding.AwayFromZero);

    private static DateOnly? ShownSevDate(ReconcileRow r) => IsPortalInput(r) ? r.SevDate ?? r.PanDate : r.SevDate;
    private static decimal? ShownSevAmount(ReconcileRow r) => IsPortalInput(r) && r.PortalAmount is { } a ? a : r.SevAmount;
    private static decimal ShownDiff(ReconcileRow r) =>
        IsPortalInput(r) && r.PortalAmount is { } a ? a - (r.PanAmount ?? 0) : r.Diff;

    private static string StatusText(ReconcileRow r) => CategoryOf(r) != RowCategory.포탈입력 ? CategoryText(CategoryOf(r)) : PortalMatch(r) switch
    {
        true => "포탈에 넣음 · 금액 일치",
        false => "포탈에 넣음 · 금액 다름",
        null => CategoryText(RowCategory.포탈입력),
    };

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
    /// 그 결과를 정산한 뒤에 포탈에 넣은 세븐 입고 이력 미존재 입고 건이면 '포탈에 입고 넣음'으로 표시한다.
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
        _host.Log.Info($"결과 목록 갱신 : {d.StoreName}({d.StoreCode}) 출고 {p:M/d} → {StatusText(d)}" +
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
            Font = AppStyle.Font(9f), ForeColor = AppStyle.Faint, Padding = new Padding(4, 0, 0, 0),
            Text = $"줄을 두 번 누르면(또는 오른쪽 버튼 → 자세히 보기) 품목별 상세가 열려요. 메모는 자동으로 저장돼요. 지우려면 오른쪽 버튼 → 메모 삭제(또는 Delete 키).   엑셀이 필요하면 [엑셀로 저장]을 누르세요 (완료 폴더에 저장되고 바로 열려요)",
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
