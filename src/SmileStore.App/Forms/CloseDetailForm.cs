using SmileStore.App.Controls;
using SmileStore.App.Portal;
using SmileStore.Core.DailyClose;
using SmileStore.Core.Firebird;
using SmileStore.Core.Portal;
using SmileStore.Core.Reconcile;
using SmileStore.Core.Storage;

namespace SmileStore.App.Forms;

/// <summary>
/// 일정산 결과 한 건의 상세 (2026-12-11) : 판매박사 전표 품목과 세븐 포탈 품목을 바코드로 짝지어 품목별 수량·금액 차이를 보여 준다.
/// 값은 일정산 때 저장해 둔 것(CloseDetailRepository). [다시 받기]를 누르면 지금 자료로 다시 받는다(포탈은 조회만).
/// 확인메모도 여기서 고칠 수 있다(Memo, 창을 닫을 때 호출 측이 저장).
/// <para>
/// "세븐 입고 이력 미존재" 입고 건이면 [포탈에 입고 넣기]로 판매박사 전표대로 포탈에 입고를 넣는다(requirement 5.8).
/// 2026-12-13 사용자 결정 : 창을 더 띄우지 않고 이 창 안에서 "넣기 화면"으로 바뀐다(미리 보기 = 확인 단계, 결과는 위 띠로).
/// </para>
/// </summary>
internal sealed class CloseDetailForm : Form
{
    private readonly AppHost _host;
    private readonly ReconcileRow _row;
    private CloseDetailView? _view;
    private bool _showSame;

    private readonly Label _when = new() { AutoSize = true, Font = AppStyle.Font(11f), ForeColor = AppStyle.TextSecondary, Margin = new Padding(0, 2, 0, 0) };
    private readonly Label _banner = new() { AutoSize = true, Visible = false, Font = AppStyle.Font(11f, true), Padding = new Padding(10, 6, 10, 6), Margin = new Padding(0, 8, 0, 0) };
    private readonly Label _panTitle = CardTitle("판매박사");
    private readonly Label _sevTitle = CardTitle("세븐");
    private readonly Label _diffTitle = CardTitle("차이 (세븐 − 판매박사)");
    private readonly Label _panAmt = BigNumber();
    private readonly Label _sevAmt = BigNumber();
    private readonly Label _diffAmt = BigNumber();
    private readonly Label _verdict = new() { AutoSize = true, Font = AppStyle.Font(13f, true), Margin = new Padding(0, 6, 0, 0) };
    private readonly LinkLabel _sameToggle = new() { AutoSize = true, Font = AppStyle.Font(10.5f), Anchor = AnchorStyles.Right, Margin = new Padding(0, 10, 0, 0) };
    private readonly DataGridView _grid = new();
    private readonly DataGridView _inputGrid = new() { Visible = false };
    private readonly FlowLayoutPanel _notes = new()
    {
        Dock = DockStyle.Fill, AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false,
        BackColor = AppStyle.MemoYellow, Padding = new Padding(10, 6, 10, 6), Visible = false,
    };
    // 다른 화면과 같은 둥근 입력칸 (2026-12-15, 예전에는 각진 Windows 입력칸)
    private readonly AntdUI.Input _memo = AntdKit.Input("확인메모 (원인/조치) — 적고 닫으면 저장돼요", 12f);
    private readonly Label _fetched = new() { AutoSize = true, Font = AppStyle.Font(9f), ForeColor = AppStyle.Faint, Margin = new Padding(0, 14, 0, 0) };
    // 작업 중 진행 글 : 버튼 글자에 넣으면 잘려서 버튼 옆(받은 자료 글 자리)에 따로 보여 준다 (UI 점검 2026-12-15)
    private readonly Label _progress = new() { AutoSize = true, Visible = false, Font = AppStyle.Font(11f, true), ForeColor = AppStyle.Info, Margin = new Padding(0, 11, 0, 0) };
    private readonly AntdUI.Button _refresh = AppStyle.SecondaryButton("다시 받기");
    private readonly AntdUI.Button _input = AppStyle.SecondaryButton("포탈에 입고 넣기");
    private readonly AntdUI.Button _back = AppStyle.SecondaryButton("← 돌아가기");
    // 포탈 자료를 바꾸는 유일한 버튼 : 빨강으로 [닫기]와 확실히 구분 (UI 점검 2026-12-15)
    private readonly AntdUI.Button _go = AppStyle.DangerButton("포탈에 저장하기");
    private readonly AntdUI.Button _close = AppStyle.SecondaryButton("닫기");
    private readonly Label _devBand = AppStyle.NoticeBand("개발 모드예요. 이 PC의 판매박사 자료(예전 자료일 수 있음)로 실제 파트너포탈에 저장해요.", "danger");
    private string? _barcodeError;   // 판매박사 품목코드(바코드)를 읽지 못했을 때 노란 칸에 보여 줄 안내
    // 바코드 = 판매박사 품목코드 (requirement 5.8). 창을 연 뒤 뒤에서 읽는다(창이 멈춰 보이지 않게, UI 점검 2026-12-15)
    private IReadOnlyDictionary<long, string> _barcodes = new Dictionary<long, string>();
    private bool _barcodeLoading;
    private const string BarcodeErrorText = "판매박사 품목코드(바코드)를 읽지 못해 품목을 세븐 상품과 짝짓지 못했어요. 판매박사 서버에 연결되는지 확인한 뒤 [다시 받기]를 눌러 주세요.";
    private const string UnknownErrorTail = "계속 안 되면 [문제 기록] 화면을 사진 찍어 보내 주세요.";

    // 넣기 화면 상태 : 미리 보기에 쓴 판매박사 품목·바코드·계획 (null이면 보통 화면)
    private sealed record InputState(WarhQuery Query, PanStoreDayItems Pan, IReadOnlyDictionary<long, string> Barcodes, WarhInputPlan Plan);
    private InputState? _pending;
    private bool _busy;   // 포탈·판매박사 작업 중(창 닫기·다른 버튼 막음)

    /// <summary>창을 닫을 때의 확인메모.</summary>
    public string Memo => _memo.Text.Trim();

    /// <summary>이 창에서 포탈에 입고를 넣었으면 그 시각(결과 화면 상태·참고 칸 표시용).</summary>
    public DateTime? PortalInputAt { get; private set; }

    /// <summary>포탈에 넣었거나 넣은 건의 포탈 금액을 새로 받았을 때(창을 닫기 전에 결과 목록을 바로 다시 그리게, 2026-12-13).</summary>
    public event Action? PortalInputChanged;

    /// <summary>이 창에서 넣은 뒤 [조회] 탭 합계로 다시 받은 포탈 입고 금액(못 받았으면 null).</summary>
    public long? PortalAmount { get; private set; }

    // 화면에 보일 "포탈에 넣음" 정보 : 이 창에서 넣었으면 그것, 아니면 결과 화면이 알려 준 것(정산 뒤에 넣은 건)
    private DateTime? InputAt => PortalInputAt ?? _row.PortalInputAt;
    private long? InputAmount => PortalInputAt is not null ? PortalAmount : _row.PortalAmount;

    /// <summary>포탈 입고 입력 대상 : 세븐 입고 이력 미존재 × 입고 (반품·금액 불일치 등은 제외, requirement 5.8).</summary>
    public static bool CanInput(ReconcileRow r) => r.Status == ReconcileStatus.세븐에없음 && r.Kind == TradeKind.입고 && r.PanDate is not null;

    public CloseDetailForm(AppHost host, ReconcileRow row)
    {
        _host = host;
        _row = row;
        Text = Ui.Title + " - 일정산 상세";
        if (AppStyle.AppIcon is { } icon) Icon = icon;
        StartPosition = FormStartPosition.CenterParent;
        MinimizeBox = false;
        // 다른 화면과 같이 옅은 회색 바탕 + 흰 둥근 카드 (2026-12-15)
        BackColor = AppStyle.PageBg;
        Font = AppStyle.Body();
        ClientSize = new Size(900, 680);
        MinimumSize = new Size(760, 540);
        Padding = new Padding(28, 20, 28, 14);

        var root = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 6 };
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));          // 점포 · 구분 · 날짜 · 결과 띠
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 106));     // 금액 3칸 (흰 카드 하나)
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));      // 한 줄 결론 + 품목 표 / 넣을 내용 표 (흰 카드 하나)
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));          // 안내 (있을 때만)
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 34));      // "확인메모"
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 44));      // 메모 칸

        var head = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false, Margin = new Padding(0, 0, 0, 12) };
        head.Controls.Add(new Label
        {
            Text = $"{row.StoreName} · {row.Kind}", AutoSize = true, Font = AppStyle.Font(18f, true), ForeColor = AppStyle.TextPrimary, Margin = new Padding(0),
        });
        head.Controls.Add(_when);
        head.Controls.Add(_banner);
        _devBand.Visible = false;
        _devBand.Margin = new Padding(0, 8, 0, 0);
        head.Controls.Add(_devBand);
        root.Controls.Add(head, 0, 0);

        // 금액 3칸 : 흰 둥근 카드 하나에 세로 줄로 나눔 (일정산 결과 요약 카드와 같은 모양, 2026-12-15)
        var amountCard = new Card { Dock = DockStyle.Fill, Padding = new Padding(1), Margin = new Padding(0, 0, 0, 12) };
        var cards = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 5, RowCount = 1, Margin = new Padding(0), BackColor = AppStyle.CardBg };
        cards.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        cards.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 33.3f));
        cards.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 1));
        cards.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 33.3f));
        cards.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 1));
        cards.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 33.3f));
        cards.Controls.Add(AmountCell(_panTitle, _panAmt), 0, 0);
        cards.Controls.Add(VLine(), 1, 0);
        cards.Controls.Add(AmountCell(_sevTitle, _sevAmt), 2, 0);
        cards.Controls.Add(VLine(), 3, 0);
        cards.Controls.Add(AmountCell(_diffTitle, _diffAmt), 4, 0);
        amountCard.Controls.Add(cards);
        root.Controls.Add(amountCard, 0, 1);

        // 한 줄 결론 + 품목 표 : 흰 둥근 카드 하나 (예전에는 바탕에 바로 놓임)
        var itemCard = new Card { Dock = DockStyle.Fill, Padding = new Padding(16, 10, 16, 10), Margin = new Padding(0) };
        var itemLayout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2, Margin = new Padding(0), BackColor = AppStyle.CardBg };
        itemLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        itemLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        var vbar = new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 2, RowCount = 1, Margin = new Padding(0, 0, 0, 6), BackColor = AppStyle.CardBg };
        vbar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        vbar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        vbar.Controls.Add(_verdict, 0, 0);
        _sameToggle.LinkClicked += (_, _) => { _showSame = !_showSame; if (_view is not null) ShowView(_view); };
        vbar.Controls.Add(_sameToggle, 1, 0);
        itemLayout.Controls.Add(vbar, 0, 0);

        // 품목 표와 넣을 내용 표는 같은 자리에서 바꿔 보여 준다
        BuildGrid();
        BuildInputGrid();
        var grids = new Panel { Dock = DockStyle.Fill, Margin = new Padding(0), BackColor = AppStyle.CardBg };
        grids.Controls.Add(_grid);
        grids.Controls.Add(_inputGrid);
        itemLayout.Controls.Add(grids, 0, 1);
        itemCard.Controls.Add(itemLayout);
        root.Controls.Add(itemCard, 0, 2);
        _notes.Margin = new Padding(0, 10, 0, 0);
        root.Controls.Add(_notes, 0, 3);
        root.Controls.Add(new Label { Text = "확인메모", Dock = DockStyle.Fill, Font = AppStyle.Font(11f, true), ForeColor = AppStyle.TextPrimary, TextAlign = ContentAlignment.BottomLeft, Padding = new Padding(2, 0, 0, 4) }, 0, 4);
        _memo.Text = row.Memo;
        _memo.Dock = DockStyle.Fill; _memo.Margin = new Padding(0);
        root.Controls.Add(_memo, 0, 5);

        // 아래 버튼 : 보통 화면 [포탈에 입고 넣기] [다시 받기] [닫기] / 넣기 화면 [← 돌아가기] [포탈에 저장하기 (N개, 금액)]
        var bar = new TableLayoutPanel { Dock = DockStyle.Bottom, Height = 58, ColumnCount = 6, RowCount = 1, Padding = new Padding(0, 10, 0, 0) };
        bar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        for (int i = 0; i < 5; i++) bar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        _close.Height = AppStyle.BtnNormal; AppStyle.FitWidth(_close, 40, 110); _close.DialogResult = DialogResult.OK; _close.Margin = new Padding(8, 0, 0, 0);
        _refresh.Height = AppStyle.BtnNormal; AppStyle.FitWidth(_refresh, 40, 110); _refresh.Margin = new Padding(0);   // [닫기]와 같은 크기·줄 (2026-12-15)
        _refresh.Click += async (_, _) => await RefreshAsync();
        _input.Height = AppStyle.BtnNormal; _input.Margin = new Padding(0, 0, 8, 0);
        _input.ForeColor = AppStyle.Pine;
        _input.Font = AppStyle.Font(10.5f, true);
        AppStyle.FitWidth(_input, 36);
        _input.Click += async (_, _) => await PreviewInputAsync();
        _back.Height = AppStyle.BtnNormal; _back.Margin = new Padding(0, 0, 8, 0); AppStyle.FitWidth(_back, 36);
        _back.Click += (_, _) => LeaveInput();
        _go.Height = AppStyle.BtnNormal; _go.Margin = new Padding(0);
        _go.Click += async (_, _) => await SaveInputAsync();
        // 왼쪽 칸 : 평소엔 받은 자료 시각, 작업 중엔 진행 글 (둘 중 하나만 보임)
        var info = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false, Margin = new Padding(0) };
        info.Controls.Add(_fetched);
        info.Controls.Add(_progress);
        bar.Controls.Add(info, 0, 0);
        bar.Controls.Add(_input, 1, 0);
        bar.Controls.Add(_refresh, 2, 0);
        bar.Controls.Add(_close, 3, 0);
        bar.Controls.Add(_back, 4, 0);
        bar.Controls.Add(_go, 5, 0);
        AcceptButton = _close;
        CancelButton = _close;

        Controls.Add(root);
        Controls.Add(bar);
        SetMode(input: false);
        _barcodeLoading = true;   // 창을 먼저 보이고(Shown) 뒤에서 바코드를 읽은 뒤 품목을 다시 그린다
        ShowView(LoadDetail());
        UpdateButtons();
        if (_row.PortalInputAt is { } done)
            ShowBanner($"{done:M/d HH:mm} 포탈에 입고를 넣은 건이에요. " + AmountCheck(_row.PortalAmount, _row.PanAmount) + " 다음 일정산에서 다시 맞춰 봐요.",
                       _row.PortalAmount is { } a0 && _row.PanAmount is { } p0 && a0 != Math.Round(p0) ? Tone.Warn : Tone.Info);
        Shown += async (_, _) => { _grid.ClearSelection(); _memo.Focus(); await LoadBarcodesAsync(); };
        Resize += (_, _) => FitWrapWidth();

        // 포탈에 넣는 중에는 닫지 않음 (저장 결과를 확인·기록해야 함)
        FormClosing += (_, e) =>
        {
            if (!_busy) return;
            e.Cancel = true;
            ShowBanner("지금 작업 중이에요. 끝날 때까지 기다려 주세요.", Tone.Info);
        };
    }

    private static Label BigNumber() => new()
    {
        Dock = DockStyle.Fill, Font = AppStyle.Font(19f, true), ForeColor = AppStyle.TextPrimary, TextAlign = ContentAlignment.MiddleLeft,
    };

    private static Label CardTitle(string text) => new()
    {
        Text = text, Dock = DockStyle.Top, Height = 24, Font = AppStyle.Font(10f), ForeColor = AppStyle.TextSecondary,
    };

    private static Control AmountCell(Label title, Label number)
    {
        var p = new Panel { Dock = DockStyle.Fill, BackColor = AppStyle.CardBg, Padding = new Padding(20, 14, 12, 10), Margin = new Padding(0) };
        number.BackColor = p.BackColor;
        title.BackColor = p.BackColor;
        p.Controls.Add(number);
        p.Controls.Add(title);
        return p;
    }

    /// <summary>금액 칸 사이 세로 줄(위아래 여백을 두고 옅게).</summary>
    private static Control VLine()
    {
        var p = new Panel { Dock = DockStyle.Fill, Margin = new Padding(0, 16, 0, 16), BackColor = AppStyle.Divider };
        return p;
    }

    private static void StyleGrid(DataGridView g)
    {
        AppStyle.StyleGrid(g);
        g.Dock = DockStyle.Fill;
        g.ReadOnly = true;
        g.AllowUserToAddRows = false;
        g.AllowUserToDeleteRows = false;
        g.AllowUserToResizeRows = false;
        g.RowHeadersVisible = false;
        g.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
        g.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill;
        g.DefaultCellStyle.Font = AppStyle.Font(12f);
        g.DefaultCellStyle.SelectionBackColor = Color.FromArgb(0xEE, 0xF2, 0xF6);
        g.DefaultCellStyle.SelectionForeColor = AppStyle.TextPrimary;
        g.RowTemplate.Height = 40;
        g.ColumnHeadersHeight = 36;
    }

    private void BuildGrid()
    {
        StyleGrid(_grid);
        string[] heads = ["품목", "판매박사", "세븐", "차이", "참고"];
        float[] w = [170, 80, 80, 150, 200];
        for (int i = 0; i < heads.Length; i++)
        {
            var c = new DataGridViewTextBoxColumn { HeaderText = heads[i], FillWeight = w[i], SortMode = DataGridViewColumnSortMode.NotSortable };
            if (i is 1 or 2 or 3) { c.DefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleRight; c.HeaderCell.Style.Alignment = DataGridViewContentAlignment.MiddleRight; }
            if (i == 4) c.DefaultCellStyle = new DataGridViewCellStyle { Font = AppStyle.Font(10f), ForeColor = AppStyle.TextSecondary, WrapMode = DataGridViewTriState.True };
            _grid.Columns.Add(c);
        }
    }

    /// <summary>넣을 내용 표 : 판매박사 상품 · 포탈 상품 · 지금 → 넣을 수량 · 세븐 금액 · 판매박사 금액 · 문제.</summary>
    private void BuildInputGrid()
    {
        StyleGrid(_inputGrid);
        _inputGrid.DefaultCellStyle.Font = AppStyle.Font(11.5f);
        _inputGrid.RowTemplate.Height = 38;
        string[] heads = ["판매박사 상품", "포탈 상품", "지금 → 넣을 수량", "세븐 금액", "판매박사 금액", "문제"];
        float[] w = [170, 150, 120, 95, 95, 190];
        for (int i = 0; i < heads.Length; i++)
        {
            var c = new DataGridViewTextBoxColumn { HeaderText = heads[i], FillWeight = w[i], SortMode = DataGridViewColumnSortMode.NotSortable };
            if (i is 2 or 3 or 4) { c.DefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleRight; c.HeaderCell.Style.Alignment = DataGridViewContentAlignment.MiddleRight; }
            if (i == 5) c.DefaultCellStyle = new DataGridViewCellStyle { Font = AppStyle.Font(10f), ForeColor = AppStyle.CheckRedText, WrapMode = DataGridViewTriState.True };
            _inputGrid.Columns.Add(c);
        }
    }

    private CloseDetailView LoadDetail()
    {
        var repo = new CloseDetailRepository(_host.Db);
        var pan = _row.PanDate is { } p ? repo.GetPan(_row.StoreCode, _row.Kind, p) : null;
        var sevDate = _row.SevDate ?? _row.PanDate;
        var sev = sevDate is { } s ? repo.GetSev(_row.StoreCode, s) : null;
        // 바코드는 미리 읽어 둔 것(_barcodes)을 쓴다 : 판매박사 서버 읽기는 LoadBarcodesAsync·다시 받기에서 뒤에서
        return CloseDetailBuilder.Build(_row, pan, sev, _barcodes);
    }

    /// <summary>
    /// 창을 연 뒤 판매박사 품목코드(바코드)를 뒤에서 읽고 품목을 다시 그린다 (UI 점검 2026-12-15).
    /// 창을 열 때라 비상 창은 띄우지 않는다 : 서버(개발 모드는 db 폴더 파일)에서 조용히 읽고, 못 읽으면 안내만.
    /// </summary>
    private async Task LoadBarcodesAsync()
    {
        _barcodeLoading = true;
        UpdateButtons();
        ShowProgress("판매박사 바코드 읽는 중…");
        try
        {
            PanmaeDbOptions opt;
            try { opt = _host.CreateDefaultOptions(); }   // 설정 읽기(화면 스레드)
            catch (PanmaeReadException ex)
            {
                _host.Log.Warn($"일정산 상세: 판매박사 품목코드(바코드) 읽기 실패 - {ex.Message.Replace('\n', ' ')}");
                (_barcodes, _barcodeError) = (new Dictionary<long, string>(), BarcodeErrorText);
                return;
            }
            // 서버 읽기는 뒤에서 : 화면은 건드리지 않고 결과만 돌려받는다
            var (codes, error) = await Task.Run(() => ReadBarcodes(opt));
            (_barcodes, _barcodeError) = (codes, error);
        }
        catch (Exception ex)
        {
            _host.Log.Error("일정산 상세: 판매박사 품목코드(바코드) 읽기", ex);
            (_barcodes, _barcodeError) = (new Dictionary<long, string>(), BarcodeErrorText);
        }
        finally
        {
            _barcodeLoading = false;
            if (!IsDisposed)
            {
                ShowProgress(null);
                UpdateButtons();
                // 넣기 화면으로 바뀌지 않았을 때만 품목을 다시 그림
                if (!_inputGrid.Visible)
                {
                    try { ShowView(LoadDetail()); }
                    catch (Exception ex) { _host.Log.Error("일정산 상세 품목 다시 그리기", ex); }
                }
            }
        }
    }

    /// <summary>판매박사 품목코드(바코드) 읽기. 화면을 건드리지 않아 뒤(Task.Run)에서 불러도 된다. 못 읽으면 (빈 목록, 안내).</summary>
    private (IReadOnlyDictionary<long, string> Codes, string? Error) ReadBarcodes(PanmaeDbOptions opt)
    {
        try { return (_host.ReadPanBarcodes(opt), null); }
        catch (PanmaeReadException ex)
        {
            _host.Log.Warn($"일정산 상세: 판매박사 품목코드(바코드) 읽기 실패 - {ex.Message.Replace('\n', ' ')}");
            return (new Dictionary<long, string>(), BarcodeErrorText);
        }
    }

    private static string Won(decimal? v) => v is { } d ? d.ToString("#,0") + "원" : "-";
    private static string Qty(decimal? v) => v is { } d ? d.ToString("#,0.##") + "개" : "-";
    private static string SignedWon(decimal v) => (v > 0 ? "+" : "") + v.ToString("#,0") + "원";
    private static string ShortName(string n) => n.StartsWith("스마일)") ? n["스마일)".Length..] : n;

    // ---- 화면 모드 · 띠 · 안내 ----

    /// <summary>보통 화면 / 넣기 화면에 맞춰 표·버튼을 바꾼다.</summary>
    private void SetMode(bool input)
    {
        _grid.Visible = !input;
        _inputGrid.Visible = input;
        _input.Visible = !input && CanInput(_row) && InputAt is null;
        _refresh.Visible = !input;
        _close.Visible = !input;
        _back.Visible = input;
        _go.Visible = input && _pending is { Plan.CanSave: true };
        _devBand.Visible = _go.Visible && _host.IsDevelopment;   // 개발 모드에서도 실제 포탈에 저장함(2026-12-13) : 빨간 띠로 경고
        _sameToggle.Visible = !input && _sameToggle.Visible;
        _panTitle.Text = "판매박사";
        _sevTitle.Text = input ? "세븐 (넣은 뒤 예상)" : "세븐";
        _diffTitle.Text = "차이 (세븐 − 판매박사)";
        Text = Ui.Title + (input ? " - 포탈에 입고 넣기" : " - 일정산 상세");
        if (input) { CancelButton = null; AcceptButton = null; }
        else { CancelButton = _close; AcceptButton = _close; }
    }

    private enum Tone { Ok, Bad, Warn, Info }

    /// <summary>위쪽 결과 띠(초록 성공 · 빨강 실패 · 파랑 안내). null이면 숨김.</summary>
    private void ShowBanner(string? text, Tone tone = Tone.Info)
    {
        _banner.Visible = text is not null;
        if (text is null) return;
        _banner.Text = text;
        (_banner.ForeColor, _banner.BackColor) = tone switch
        {
            Tone.Ok => (AppStyle.OkGreenText, AppStyle.OkGreenBg),
            Tone.Bad => (AppStyle.CheckRedText, AppStyle.CheckRedBg),
            Tone.Warn => (AppStyle.Attn, AppStyle.AttnBg),
            _ => (AppStyle.Info, Color.FromArgb(0xEA, 0xF1, 0xFB)),
        };
        FitWrapWidth();
    }

    /// <summary>노란 안내 칸. 줄마다 색을 줄 수 있다. 비면 숨김.</summary>
    private void SetNotes(IReadOnlyList<(string Text, Color Color)> lines, int max)
    {
        _notes.SuspendLayout();
        _notes.Controls.Clear();
        foreach (var (t, c) in lines.Take(max))
            _notes.Controls.Add(new Label { Text = t, AutoSize = true, Font = AppStyle.Font(10.5f), ForeColor = c, Margin = new Padding(0, 1, 0, 1) });
        if (lines.Count > max)
            _notes.Controls.Add(new Label { Text = $"… 그 밖에 {lines.Count - max}개 (자세한 내용은 [문제 기록] 화면)", AutoSize = true, Font = AppStyle.Font(10f), ForeColor = AppStyle.TextSecondary });
        _notes.Visible = lines.Count > 0;
        _notes.ResumeLayout();
        FitWrapWidth();
    }

    // 긴 안내가 창 너비에서 줄바꿈되도록
    private void FitWrapWidth()
    {
        int w = Math.Max(300, ClientSize.Width - Padding.Horizontal - 30);
        _banner.MaximumSize = new Size(w, 0);
        _devBand.MaximumSize = new Size(w, 0);
        foreach (Control c in _notes.Controls) c.MaximumSize = new Size(w - 20, 0);
    }

    // ---- 보통 화면 ----

    private void ShowView(CloseDetailView v)
    {
        _view = v;
        bool sevOk = v.Sev is { Ok: true };
        string D(DateOnly? d) => d is { } x ? $"{x.Month}월 {x.Day}일" : "없음";
        _when.Text = $"출고 {D(v.PanDate)}  →  세븐 입고 {D(_row.SevDate)}" +
                     (_row.Kind == TradeKind.반품 ? "      (반품 수량·금액은 + 로 보여 줘요)" : "");

        // 금액 3칸 : 결과 표와 같은 값(반품은 + 로). 포탈에 넣은 건은 세븐 칸에 넣은 뒤 다시 받은 포탈 금액
        decimal? pan = _row.PanAmount is { } pa ? Math.Abs(pa) : null, sev = _row.SevAmount is { } sa ? Math.Abs(sa) : null;
        _sevTitle.Text = "세븐";
        if (InputAt is not null && _row.Kind == TradeKind.입고)
        {
            _sevTitle.Text = InputAmount is null ? "세븐 (포탈에 넣은 뒤 · 금액 못 받음)" : "세븐 (포탈에 넣은 뒤)";
            sev = InputAmount;
        }
        _panAmt.Text = Won(pan);
        _sevAmt.Text = Won(sev);
        var diff = (sev ?? 0) - (pan ?? 0);
        _diffAmt.Text = diff == 0 ? "0원" : SignedWon(diff);
        _diffAmt.ForeColor = diff == 0 ? AppStyle.OkGreenText : AppStyle.CheckRedText;
        if (sev is null && InputAt is not null) { _diffAmt.Text = "-"; _diffAmt.ForeColor = AppStyle.TextSecondary; }

        string At(DateTime? t) => t is { } x ? x.ToString("M/d HH:mm") : "없음";
        _fetched.Text = $"받은 자료 : 판매박사 {At(v.Pan?.FetchedAt)} · 세븐 {At(v.Sev?.FetchedAt)}";

        // 바코드를 읽는 동안은 품목을 짝짓지 못해 틀린 차이가 보이므로 표를 비워 둔다
        if (_barcodeLoading)
        {
            _verdict.Text = "품목을 맞춰 보는 중이에요…";
            _verdict.ForeColor = AppStyle.TextSecondary;
            _sameToggle.Visible = false;
            _grid.Rows.Clear();
            SetNotes([], 2);
            return;
        }

        // 한 줄 결론 + 다른 품목만 (같은 품목은 눌러서 보기)
        var differ = v.Lines.Where(l => !sevOk || l.Differs).ToList();
        var same = v.Lines.Where(l => sevOk && !l.Differs).ToList();
        if (!sevOk)
        {
            _verdict.Text = "세븐 품목이 없어 판매박사 품목만 보여 줘요";
            _verdict.ForeColor = AppStyle.Attn;
        }
        else if (differ.Count == 0)
        {
            _verdict.Text = "✓ 품목은 모두 같아요";
            _verdict.ForeColor = AppStyle.OkGreenText;
        }
        else
        {
            _verdict.Text = $"● 다른 품목 {differ.Count}개 : " + string.Join(", ", differ.Take(3).Select(l => ShortName(l.Name))) + (differ.Count > 3 ? " …" : "");
            _verdict.ForeColor = AppStyle.CheckRedText;
        }
        _sameToggle.Visible = same.Count > 0;
        _sameToggle.Text = _showSame ? "같은 품목 숨기기" : $"같은 품목 {same.Count}개도 보기";

        _grid.Rows.Clear();
        foreach (var l in _showSame ? differ.Concat(same) : differ)
        {
            string diffText = !sevOk ? "" : l.QtyDiff == 0 && l.AmountDiff == 0 ? "같음"
                : $"{(l.QtyDiff > 0 ? "+" : "")}{l.QtyDiff:#,0.##}개  ({SignedWon(l.AmountDiff)})";
            int i = _grid.Rows.Add(ShortName(l.Name), Qty(l.PanQty), sevOk ? Qty(l.SevQty) : "-", diffText, NoteOf(l));
            var row = _grid.Rows[i];
            if (sevOk && l.Differs)
            {
                row.Cells[3].Style.ForeColor = AppStyle.CheckRedText;
                row.Cells[3].Style.SelectionForeColor = AppStyle.CheckRedText;
                row.Cells[3].Style.Font = AppStyle.Font(12f, true);
                row.Cells[0].Style.Font = AppStyle.Font(12f, true);
            }
            else if (sevOk)
            {
                row.DefaultCellStyle.ForeColor = AppStyle.TextSecondary;
                row.Cells[3].Style.ForeColor = AppStyle.OkGreenText;
                row.Cells[3].Style.SelectionForeColor = AppStyle.OkGreenText;
            }
        }
        if (_grid.Rows.Count == 0) _grid.Rows.Add("(품목 없음)", "", "", "", "");
        _grid.ClearSelection();   // 처음부터 한 줄이 골라져 있으면 색이 가려 보임

        // 안내는 있을 때만 노란 칸으로 (최대 2줄)
        var notes = (_barcodeError is null ? [] : new[] { _barcodeError })
            .Concat(v.Notes.Where(n => !n.StartsWith("세븐 입고 이력이 없는 건이라")))
            .Select(n => (n, AppStyle.TextPrimary)).ToList();
        SetNotes(notes, 2);
    }

    /// <summary>참고 칸 : 판매박사 상품 이름이 다를 때·바코드 미등록·조정·반품·전표 여러 장.</summary>
    private static string NoteOf(CloseDetailLine l)
    {
        var parts = new List<string>();
        if (l.PanNames.Length > 0 && !l.PanNames.Replace(" ", "").StartsWith(ShortName(l.Name).Replace(" ", ""))) parts.Add($"판매박사 : {l.PanNames}");
        if (l.Note.Length > 0) parts.Add(l.Note);
        return string.Join(" · ", parts);
    }

    /// <summary>작업 중에는 버튼을 막는다. 진행 글은 <see cref="ShowProgress"/>로 버튼 옆에.</summary>
    private void SetBusy(bool busy)
    {
        _busy = busy;
        if (!busy) ShowProgress(null);
        UpdateButtons();
        _memo.Enabled = !busy;
        UseWaitCursor = busy;
    }

    /// <summary>버튼 켜기/끄기 : 작업 중엔 모두, 바코드 읽는 중엔 [닫기]만 빼고.</summary>
    private void UpdateButtons()
    {
        bool off = _busy || _barcodeLoading;
        foreach (var b in new[] { _refresh, _input, _back, _go }) b.Enabled = !off;
        _close.Enabled = !_busy;
    }

    /// <summary>진행 글을 버튼 옆에 보여 준다(받은 자료 글 대신). null이면 숨기고 받은 자료 글을 다시 보임.</summary>
    private void ShowProgress(string? text)
    {
        _progress.Visible = text is not null;
        _progress.Text = text ?? "";
        _fetched.Visible = text is null;
    }

    /// <summary>지금 자료로 다시 받는다 : 판매박사는 서버(비상 때 이 PC DB), 세븐은 포탈 조회만(로그인 30초쯤).</summary>
    private async Task RefreshAsync()
    {
        if (_busy || _barcodeLoading) return;
        var old = _refresh.Text;
        SetBusy(true);
        _refresh.Text = "받는 중…";   // 버튼 글은 짧게, 자세한 진행은 옆 글(ShowProgress)
        ShowProgress("판매박사 서버 연결 중…");
        try
        {
            var panOpt = await PanmaeGate.AcquireAsync(_host, this, "일정산 상세 다시 받기");
            if (panOpt is null) return;
            var repo = new CloseDetailRepository(_host.Db);
            var row = _row;
            _host.Log.Info($"일정산 상세 다시 받기: {row.StoreName}({row.StoreCode}) {row.Kind} 출고 {row.PanDate:yyyy-MM-dd} 입고 {row.SevDate:yyyy-MM-dd}");
            var progress = new Progress<string>(s => ShowProgress(s));
            var (pan, wants) = CloseDetailBuilder.Targets([row with { Status = ReconcileStatus.금액다름 }]);
            (IReadOnlyDictionary<long, string> Codes, string? Error) bc = (_barcodes, _barcodeError);
            await Task.Run(async () =>
            {
                ((IProgress<string>)progress).Report("판매박사 읽는 중...");
                repo.SavePan(new PanmaeItemReader(panOpt, _host.Log).ReadStoreDays(pan), DateTime.Now);
                bc = ReadBarcodes(panOpt);   // 바코드도 뒤에서 다시 읽음(화면 스레드에서 읽으면 창이 멈춤)
                if (wants.Count == 0) return;
                var today = DateOnly.FromDateTime(DateTime.Today);
                var got = await _host.Portal.UseAsync(async client =>
                {
                    var got = new List<SevDayItems>();
                    foreach (var (code, name, date) in wants)
                    {
                        var list = await client.Api.RetrieveAsync(WarhQuery.ForDate(code, name, date, today));
                        got.Add(new SevDayItems(code, date, true, "", DateTime.Now, list.Items));
                    }
                    // 포탈에 넣은 건이면 [조회] 탭 합계 금액도 다시 받아 기록 (2026-12-13)
                    if (InputAt is { } ia && row.Kind == TradeKind.입고 && row.PanDate is { } pd)
                    {
                        try
                        {
                            var tq = WarhQuery.ForDate(row.StoreCode.Trim(), row.StoreName, pd, today);
                            var totals = await client.Api.RetrieveTotalsAsync(tq);
                            var amount = (long)Math.Round(totals.InAmount, MidpointRounding.AwayFromZero);
                            if (PortalInputAt is not null) PortalAmount = amount; else row.PortalAmount = amount;
                            new PortalInputRepository(_host.Db).SetPortalAmount(ia, tq, totals.InAmount);
                            _host.Log.Info($"일정산 상세 다시 받기: 포탈 입고 금액 {amount:N0}원 ({totals.InQty}개)");
                        }
                        catch (SevenDataException ex) when (ex is not SevenSessionExpiredException)
                        {
                            _host.Log.Warn($"일정산 상세 다시 받기: 포탈 합계 금액 받기 실패 - {ex.Message.Replace('\n', ' ')}");
                        }
                    }
                    return got;
                }, new Progress<string>(s => ((IProgress<string>)progress).Report(s + "...")));
                repo.SaveSev(got);
            });
            (_barcodes, _barcodeError) = bc;
            ShowView(LoadDetail());
            if (InputAt is { } done)
                ShowBanner($"{done:M/d HH:mm} 포탈에 입고를 넣은 건이에요. " + AmountCheck(InputAmount, row.PanAmount) + " 다음 일정산에서 다시 맞춰 봐요.",
                           InputAmount is { } a1 && row.PanAmount is { } p1 && a1 != Math.Round(p1) ? Tone.Warn : Tone.Info);
            else ShowBanner(null);
            if (InputAt is not null) NotifyInputChanged();
        }
        catch (Exception ex) when (ex is SevenDataException or PanmaeReadException)
        {
            _host.Log.Warn($"일정산 상세 다시 받기 실패: {ex.Message.Replace('\n', ' ')}");
            ShowBanner("자료를 다시 받지 못했어요. " + ex.Message.Replace("\n", " "), Tone.Bad);
        }
        catch (Exception ex)
        {
            // 원문은 로그에만 (UI 점검 2026-12-15)
            _host.Log.Error("일정산 상세 다시 받기", ex);
            Ui.Error(this, "자료를 다시 받지 못했어요.\n\n잠시 뒤 [다시 받기]를 한 번 더 눌러 주세요. " + UnknownErrorTail);
        }
        finally
        {
            _refresh.Text = old;
            SetBusy(false);
        }
    }

    // ---- 세븐 포탈 입고 입력 (requirement 5.8, plan 10-3·10-4) ----
    // 1) [포탈에 입고 넣기] : 판매박사 품목·바코드 읽기 → 포탈 조회 → 입력 계획 → 이 창이 "넣기 화면"으로 바뀜
    // 2) [포탈에 입력 (N개, 금액)] : 넣기 직전 포탈을 다시 조회해 같은 계획인지 확인 → 저장 → 응답에서 새 수량 확인 (로그인 끊김에도 다시 하지 않음)
    // 3) 기록(portal_warh_input·로그) → 보통 화면으로 돌아와 최신 포탈 자료로 다시 그리고 초록 띠. 개발 모드도 저장(2026-12-13 사용자 결정)

    private string Where => $"{_row.StoreName}({_row.StoreCode}) 출고 {_row.PanDate:yyyy-MM-dd}";

    private async Task PreviewInputAsync()
    {
        if (_busy || _barcodeLoading || !CanInput(_row)) return;
        var shipDate = _row.PanDate!.Value;
        var old = _input.Text;
        SetBusy(true);
        ShowBanner(null);
        _input.Text = "준비 중…";   // 버튼 글은 짧게, 자세한 진행은 옆 글
        var report = (IProgress<string>)new Progress<string>(s => ShowProgress(s));
        try
        {
            _host.Log.Info($"포탈 입고 넣기 시작: {Where}" + (_host.IsDevelopment ? " (개발 모드)" : ""));
            // 포탈에 쓰는 작업이라 비상(이 PC의 오래됐을 수 있는 자료)으로는 하지 않음 (requirement 5.3)
            report.Report("판매박사 서버 연결 중...");
            var panOpt = await PanmaeGate.AcquireAsync(_host, this, "포탈에 입고 넣기", PanmaeNeed.Write);
            if (panOpt is null) return;
            report.Report("판매박사 읽는 중...");
            var (pan, barcodes) = await Task.Run(() =>
            {
                var reader = new PanmaeItemReader(panOpt, _host.Log);
                return (reader.ReadStoreDay(_row.StoreCode, shipDate), reader.ReadBarcodes());
            });
            // 포탈 조회는 결과 행의 원래 점포코드(앞자리 0 포함)로 (CloseDetailBuilder.Targets와 같은 규칙)
            var q = WarhQuery.ForDate(_row.StoreCode.Trim(), _row.StoreName, shipDate, DateOnly.FromDateTime(DateTime.Today));
            var list = await _host.Portal.UseAsync(c => c.Api.RetrieveAsync(q), new Progress<string>(s => report.Report(s + "...")));
            var plan = WarhInputPlanner.Build(pan, barcodes, list);
            _host.Log.Info("포탈 입고 넣기 미리 보기\n" + plan.Describe());
            _pending = new InputState(q, pan, barcodes, plan);
            ShowInput(plan);
        }
        catch (Exception ex) when (ex is SevenDataException or PanmaeReadException)
        {
            _host.Log.Warn($"포탈 입고 넣기 미리 보기 실패: {Where} - {ex.Message.Replace('\n', ' ')}");
            ShowBanner("포탈에 넣을 내용을 만들지 못했어요. " + ex.Message.Replace("\n", " "), Tone.Bad);
        }
        catch (Exception ex)
        {
            _host.Log.Error("포탈 입고 넣기 미리 보기", ex);
            Ui.Error(this, "포탈에 넣을 내용을 만들지 못했어요.\n\n포탈 자료는 바뀌지 않았어요. " + UnknownErrorTail);
        }
        finally
        {
            _input.Text = old;
            SetBusy(false);
        }
    }

    /// <summary>넣기 화면 : 금액 3칸 · 한 줄 결론 · 넣을 내용 표 · 못 넣는 이유/주의 · [포탈에 입력 (N개, 금액)].</summary>
    private void ShowInput(WarhInputPlan plan)
    {
        var changes = plan.Changes;
        var date = plan.Portal.Query.WarhDate;

        _panAmt.Text = Won(plan.PanTotal);
        _sevAmt.Text = plan.CanSave ? Won(plan.PortalTotal) : "-";
        var diff = plan.PortalTotal - plan.PanTotal;
        _diffAmt.Text = !plan.CanSave ? "-" : diff == 0 ? "0원" : SignedWon(diff);
        _diffAmt.ForeColor = !plan.CanSave ? AppStyle.TextSecondary : diff == 0 ? AppStyle.OkGreenText : AppStyle.Attn;

        if (plan.CanSave)
        {
            _verdict.Text = $"{date.Month}월 {date.Day}일 입고로 상품 {changes.Count}개를 포탈에 넣어요. 아래 내용을 확인하고 [포탈에 저장하기]를 눌러 주세요.";
            _verdict.ForeColor = AppStyle.TextPrimary;
        }
        else
        {
            _verdict.Text = "● 이 건은 포탈에 넣을 수 없어요. 아래 이유를 확인해 주세요.";
            _verdict.ForeColor = AppStyle.CheckRedText;
        }
        _verdict.MaximumSize = new Size(Math.Max(300, ClientSize.Width - Padding.Horizontal - 30), 0);

        _inputGrid.Rows.Clear();
        foreach (var l in plan.Lines.OrderBy(l => l.Problem is null))   // 문제 있는 줄을 위로
        {
            var qty = l.Portal is null ? $"{l.PanQty:#,0.##}개" : $"{l.OldQty} → {l.NewQty}개";
            int i = _inputGrid.Rows.Add(string.Join(" + ", l.PanNames), l.Portal?.ItemName is { } pn ? ShortName(pn) : "", qty,
                                        l.PortalAmount is { } a ? $"{a:N0}" : "", $"{l.PanAmount:N0}", l.Problem ?? "");
            var row = _inputGrid.Rows[i];
            row.Cells[1].ToolTipText = l.Barcode is null ? "" : $"바코드 {l.Barcode}";
            if (l.Problem is not null)
            {
                row.DefaultCellStyle.BackColor = AppStyle.CheckRedBg;
                row.DefaultCellStyle.SelectionBackColor = AppStyle.CheckRedBg;
            }
            else if (l.PortalAmount is { } pa && pa != (long)Math.Round(l.PanAmount))
            {
                row.Cells[3].Style.ForeColor = AppStyle.Attn;
                row.Cells[3].Style.Font = AppStyle.Font(11.5f, true);
            }
        }
        if (_inputGrid.Rows.Count == 0) _inputGrid.Rows.Add("(품목 없음)", "", "", "", "", "");
        _inputGrid.ClearSelection();

        // 안내 : 못 넣는 이유 → 주의 (개발 모드 경고는 위 빨간 띠 _devBand, SetMode에서)
        var notes = new List<(string, Color)>();
        notes.AddRange(plan.Blockers.Select(b => ("● " + b, AppStyle.CheckRedText)));
        if (_row.PanAmount is { } rp && Math.Round(rp) != plan.PanTotal)
            notes.Add(($"주의 : 일정산 때 판매박사 금액({rp:N0}원)과 지금 판매박사 금액({plan.PanTotal:N0}원)이 달라요. 전표가 바뀌었을 수 있어요.", AppStyle.Attn));
        notes.AddRange(plan.Warnings.Select(w => ("주의 : " + w, AppStyle.Attn)));
        SetNotes(notes, 6);

        _go.Text = $"포탈에 저장하기 ({changes.Count}개, {plan.PortalTotal:N0}원)";
        AppStyle.FitWidth(_go, 40);
        _fetched.Text = $"판매박사·포탈 {DateTime.Now:M/d HH:mm} 기준 · 넣은 결과는 다음 일정산에서 다시 맞춰 봐요";
        SetMode(input: true);
        // 처음 포커스는 늘 [← 돌아가기] : Enter 한 번으로 포탈에 저장되지 않게 (UI 점검 2026-12-15)
        _back.Focus();
    }

    /// <summary>[← 돌아가기] : 넣지 않고 보통 화면으로.</summary>
    private void LeaveInput()
    {
        if (_busy) return;
        if (_pending is not null)
            _host.Log.Info($"포탈 입고 넣기 안 함: {Where} ({(_pending.Plan.CanSave ? "사용자가 돌아감" : "넣을 수 없는 건")})");
        _pending = null;
        SetMode(input: false);
        if (_view is not null) ShowView(_view);
    }

    private async Task SaveInputAsync()
    {
        if (_busy || _pending is not { Plan.CanSave: true } st) return;
        // 포탈 데이터를 바꾸는 유일한 일 : 한 번 더 묻는다(처음 포커스는 [취소], requirement 5.8 사용자 확인 후에만 저장)
        var count = st.Plan.Changes.Count;
        if (!Ui.ConfirmDanger(this, "포탈에 입고 넣기",
                $"세븐 포탈에 입고 {count}개({st.Plan.PortalTotal:N0}원)를 저장할까요?\n저장하면 포탈 자료가 바뀌어요. 잘못 넣었으면 포탈에서 직접 고쳐야 해요.",
                "포탈에 저장"))
        {
            _host.Log.Info($"포탈 입고 넣기 확인 창에서 취소: {Where}");
            _back.Focus();
            return;
        }
        var dev = _host.IsDevelopment;
        var old = _go.Text;
        SetBusy(true);
        _go.Text = "저장 중…";   // 버튼 글은 짧게, 자세한 진행은 옆 글
        var report = (IProgress<string>)new Progress<string>(s => ShowProgress(s));
        IReadOnlyList<WarhChange> sending = [];
        WarhList? before = null;
        try
        {
            var planned = st.Plan.Changes;
            var saved = await _host.Portal.UseAsync(async c =>
            {
                report.Report("포탈 다시 확인 중...");
                var fresh = await c.Api.RetrieveAsync(st.Query);
                var again = WarhInputPlanner.Build(st.Pan, st.Barcodes, fresh);
                if (!again.CanSave)
                    throw new SevenDataException("그사이 포탈 자료가 바뀌어 넣지 않았어요. " + string.Join(" / ", again.Blockers.Take(2)));
                if (!SameChanges(planned, again.Changes))
                    throw new SevenDataException("그사이 포탈 상품 목록이 바뀌어 넣지 않았어요. 다시 해 주세요.");
                sending = again.Changes;
                before = fresh;
                report.Report("포탈에 넣는 중...");
                return await c.Api.SaveAsync(fresh, again.Changes);
            }, null, retryOnExpired: false);

            var at = DateTime.Now;
            RecordInput(at, st.Query, sending, true, null, dev);
            _host.Log.Info($"포탈 입고 넣기 성공: {Where} 상품 {sending.Count}개 " +
                           string.Join(", ", sending.Select(c => $"{c.ItemName}({c.Barcode}) {c.OldQty}→{c.NewQty}")) + (dev ? " (개발 모드)" : ""));
            PortalInputAt = at;
            _pending = null;
            _barcodes = st.Barcodes;   // 넣을 때 읽은 최신 바코드로 품목을 다시 그림
            _barcodeError = null;

            // 넣은 뒤 포탈을 다시 조회 (조회만, 2026-12-13 사용자 요청) : 상품 목록 + [조회] 탭 합계 금액(포탈이 계산한 금액)
            // 못 받아도 입력은 성공으로 두고 저장 응답 목록을 쓴다
            var items = saved.Items;
            try
            {
                var (fresh, totals) = await _host.Portal.UseAsync(async c =>
                {
                    report.Report("포탈 금액 다시 받는 중...");
                    return (await c.Api.RetrieveAsync(st.Query), await c.Api.RetrieveTotalsAsync(st.Query));
                });
                items = fresh.Items;
                PortalAmount = (long)Math.Round(totals.InAmount, MidpointRounding.AwayFromZero);
                _host.Log.Info($"포탈 입고 넣은 뒤 다시 받음: {Where} 포탈 입고 {totals.InQty}개 {totals.InAmount:N0}원 ({totals.InRows}행)" +
                               (totals.ReturnRows > 0 ? $", 반품 {totals.ReturnQty}개 {totals.ReturnAmount:N0}원" : "") +
                               $" / 판매박사 {st.Plan.PanTotal:N0}원");
                try { new PortalInputRepository(_host.Db).SetPortalAmount(at, st.Query, totals.InAmount); }
                catch (Exception ex) { _host.Log.Error("포탈 입고 금액 기록", ex); }
            }
            catch (Exception ex)
            {
                _host.Log.Warn($"포탈 입고 넣은 뒤 다시 받기 실패: {Where} - {ex.Message.Replace('\n', ' ')}");
            }

            // 반품은 입고와 별개 기록이라 그대로여야 함(2026-12-13). 입고는 이미 들어갔으므로 실패로 하지 않고 알린다
            var rtChanged = before is null ? [] : SevenWarhApi.ReturnsChanged(before, new WarhList(st.Query, items, before.Raw));
            if (rtChanged.Count > 0)
                _host.Log.Warn($"포탈 입고 넣은 뒤 반품수량이 달라짐: {Where} " + string.Join(", ", rtChanged));

            // 보통 화면으로 돌아와 최신 포탈 목록으로 세븐 품목을 다시 그림
            try { new CloseDetailRepository(_host.Db).SaveSev([new SevDayItems(st.Query.StoreCode, st.Query.WarhDate, true, "", DateTime.Now, items)]); }
            catch (Exception ex) { _host.Log.Warn($"포탈 입고 넣은 뒤 상세 저장 실패: {ex.Message}"); }
            SetMode(input: false);
            ShowView(LoadDetail());
            bool same = PortalAmount is { } got && got == st.Plan.PanTotal;
            // 띠 글은 1~2문장으로 짧게 (자세한 금액·반품 내용은 로그에)
            ShowBanner(rtChanged.Count > 0
                    ? $"✓ {at:M/d HH:mm} 포탈에 입고를 넣었어요. 그런데 반품수량이 달라 보여요. 포탈 화면에서 반품을 확인해 주세요."
                    : $"✓ {at:M/d HH:mm} 포탈에 입고 {sending.Count}개를 넣었어요. " + AmountCheck(PortalAmount, st.Plan.PanTotal),
                rtChanged.Count == 0 && (PortalAmount is null || same) ? Tone.Ok : Tone.Warn);
            NotifyInputChanged();
        }
        catch (Exception ex)
        {
            bool known = ex is SevenDataException or PanmaeReadException;
            _host.Log.Warn($"포탈 입고 넣기 실패: {Where} - {ex.Message.Replace('\n', ' ')}" + (sending.Count > 0 ? " (저장 요청을 보낸 뒤)" : ""));
            if (!known) _host.Log.Error("포탈 입고 넣기", ex);
            if (sending.Count > 0) RecordInput(DateTime.Now, st.Query, sending, false, ex.Message.Replace('\n', ' '), dev);

            // 계획이 낡았을 수 있으니 보통 화면으로 돌아가 다시 누르면 새로 계산하게 함
            _pending = null;
            SetMode(input: false);
            if (_view is not null) ShowView(_view);
            // 알 수 없는 오류의 원문은 로그에만 (UI 점검 2026-12-15)
            var msg = "포탈에 넣지 못했어요. " + (known ? ex.Message.Replace("\n", " ") : "뜻밖의 문제가 생겼어요.") +
                      (sending.Count == 0 ? "" : " 포탈에 들어갔는지 [다시 받기]로 확인해 주세요. (다시 넣으려 해도 포탈에 이미 수량이 있으면 넣지 않아요.)");
            ShowBanner(msg, Tone.Bad);
            if (!known)
                Ui.Error(this, "포탈에 넣지 못했어요.\n\n" +
                               (sending.Count == 0 ? "포탈 자료는 바뀌지 않았어요. " : "포탈에 들어갔는지 [다시 받기]로 확인해 주세요. ") + UnknownErrorTail);
        }
        finally
        {
            _go.Text = old;
            SetBusy(false);
            _input.Visible = CanInput(_row) && InputAt is null && !_inputGrid.Visible;
        }
    }

    private void NotifyInputChanged()
    {
        try { PortalInputChanged?.Invoke(); }
        catch (Exception ex) { _host.Log.Error("결과 목록 다시 그리기", ex); }
    }

    /// <summary>포탈 금액과 판매박사 금액 비교 글.</summary>
    private static string AmountCheck(long? portal, decimal? pan)
    {
        if (portal is not { } p) return "포탈 금액은 다시 받지 못했어요.";
        if (pan is not { } d) return $"포탈 금액 {p:N0}원.";
        var diff = p - (long)Math.Round(d, MidpointRounding.AwayFromZero);
        return diff == 0 ? $"포탈 금액 {p:N0}원으로 판매박사와 같아요."
                         : $"포탈 금액 {p:N0}원, 판매박사 {d:N0}원과 {Math.Abs(diff):N0}원 달라요.";
    }

    private void RecordInput(DateTime at, WarhQuery q, IReadOnlyList<WarhChange> changes, bool success, string? message, bool dev)
    {
        try { new PortalInputRepository(_host.Db).Record(at, q, changes, success, message, dev); }
        catch (Exception ex) { _host.Log.Error("포탈 입고 입력 기록 저장", ex); }
    }

    /// <summary>미리 보기 때와 넣기 직전의 변경이 같은지(바코드·바꾸기 전·후 수량). 행 번호는 다시 조회하면 바뀔 수 있어 보지 않는다.</summary>
    private static bool SameChanges(IReadOnlyList<WarhChange> a, IReadOnlyList<WarhChange> b) =>
        a.Count == b.Count &&
        a.OrderBy(c => c.Barcode, StringComparer.Ordinal).Select(c => (c.Barcode, c.OldQty, c.NewQty))
         .SequenceEqual(b.OrderBy(c => c.Barcode, StringComparer.Ordinal).Select(c => (c.Barcode, c.OldQty, c.NewQty)));
}
