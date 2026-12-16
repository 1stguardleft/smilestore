using SmileStore.App.Controls;
using SmileStore.App.Forms;
using SmileStore.Core.Address;
using SmileStore.Core.Course;
using SmileStore.Core.Firebird;
using SmileStore.Core.Storage;

namespace SmileStore.App.Views;

/// <summary>
/// 매장 주소 화면 (requirement 8.2, 2026-12-16 사용자 요청 : 주소 현행화를 화면으로, 자동으로 안 되는 매장은 직접).
/// 세븐 매장은 세븐일레븐 홈페이지 지점찾기 주소와 이름으로 짝지어(일괄 작업 --store-address와 같은 규칙) 넣을 주소를 미리 정한다.
/// 같은 이름 여러 곳·못 찾음·개인편의점은 [직접 고치기] 창에서 지점을 고르거나 주소를 적는다.
/// [판매박사에 넣기]를 눌러야 판매박사 거래처 주소(주소1·주소2)가 바뀐다 : 조건은 전표 넣기와 같음(서버 접속 + 설정 '전표 넣기'),
/// 개발 모드 db 폴더 파일이면 그 파일에 넣음(경고 표시). 원래 주소는 pan_addr_update에 남긴다.
/// </summary>
public sealed class StoreAddressView : UserControl
{
    private readonly AppHost _host;

    private readonly DataGridView _grid = new();
    private readonly Label _summary = new() { Dock = DockStyle.Fill, Font = AppStyle.Section(), ForeColor = AppStyle.TextPrimary, TextAlign = ContentAlignment.MiddleLeft };
    private readonly Label _dbInfo = new() { AutoSize = true, Font = AppStyle.Font(10f), ForeColor = AppStyle.TextSecondary, Anchor = AnchorStyles.Right, Margin = new Padding(8, 0, 0, 0) };
    private readonly Label _notice = AppStyle.NoticeBand("", "warn");
    private readonly AntdUI.Button _reload = AppStyle.SecondaryButton("홈페이지와 다시 맞춰 보기");
    private readonly AntdUI.Button _apply = AppStyle.PineButton("판매박사에 넣기");
    private readonly AntdUI.Button _coordBtn = AppStyle.SecondaryButton("세븐 홈페이지에서 좌표 받기");
    private readonly AntdUI.Input _search = AntdKit.Input("매장 이름이나 주소로 찾기");
    private readonly ComboBox _filter = new() { DropDownStyle = ComboBoxStyle.DropDownList, Font = AppStyle.Font(11f), Width = 260, Margin = new Padding(16, 10, 0, 0) };

    private readonly List<Item> _items = [];
    private IReadOnlyList<SevenBranch> _branches = [];
    private PanmaeDbOptions? _options;
    private bool _canWrite;
    private bool _devWrite;
    private string? _whyNot;
    private bool _busy;
    private IReadOnlyDictionary<long, StoreCoord> _coords = new Dictionary<long, StoreCoord>();

    private const int ColPut = 0, ColStore = 1, ColDriver = 2, ColState = 3, ColNow = 4, ColNew = 5, ColCoord = 6, ColEdit = 7;

    private static readonly string[] Filters =
        ["손볼 곳 (같은 곳 빼고)", "넣을 곳", "확인 필요", "직접 고쳐야 할 곳", "직접 고친 곳", "이미 같은 곳", "좌표 없는 세븐 매장", "모두"];

    /// <summary>매장 1곳 : 자동 짝짓기 결과 + 사용자가 고친 주소.</summary>
    private sealed class Item(PanStore store, StoreAddressStatus status, IReadOnlyList<SevenBranch> candidates, bool personal)
    {
        public PanStore Store { get; } = store;
        public StoreAddressStatus Status { get; } = status;
        public IReadOnlyList<SevenBranch> Candidates { get; } = candidates;
        public bool Personal { get; } = personal;   // 개인편의점 : 홈페이지에 없어 직접만
        public string? Manual { get; set; }          // 직접 고친 주소
        public string ManualSource { get; set; } = "";
        public bool Skip { get; set; }               // [넣지 않기] 또는 넣기 칸을 끔

        /// <summary>넣을 주소 (없으면 null).</summary>
        public string? NewAddress => Manual ?? (Status is StoreAddressStatus.Change or StoreAddressStatus.Check && Candidates.Count == 1 ? Candidates[0].Address : null);

        public string Source => Manual is not null ? ManualSource : Candidates.Count == 1 ? Candidates[0].Name : "";

        public PanAddressChange? Change => NewAddress is { } a ? StoreAddressMatcher.ToChange(Store, a, Source) : null;

        /// <summary>판매박사에 넣을 매장인지 (넣을 주소가 있고 지금과 다르며, 끄지 않음).</summary>
        public bool Put => !Skip && Change is not null;

        public bool NeedsHand => Manual is null && Status is StoreAddressStatus.Many or StoreAddressStatus.NotFound;

        public string StateText =>
            Manual is not null ? (Change is null ? "직접 고침 (지금과 같음)" : "직접 고침")
            : Personal ? "직접 적기 (개인편의점)"
            : Status switch
            {
                StoreAddressStatus.Same => "이미 같음",
                StoreAddressStatus.Change => Store.Address.Length == 0 ? "새로 넣음" : "바꿈",
                StoreAddressStatus.Check => "확인 필요",
                StoreAddressStatus.Many => $"같은 이름 {Candidates.Count}곳 : 고르기",
                _ => "홈페이지에 없음 : 직접 적기",
            };
    }

    public StoreAddressView(AppHost host)
    {
        _host = host;
        BackColor = AppStyle.PageBg;
        Build();
        Load += async (_, _) => await LoadAsync(fetchBranches: true);
    }

    private void Build()
    {
        var root = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3, BackColor = AppStyle.PageBg };
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        var titleBox = AppStyle.PageHead("매장 주소", "판매박사 매장 주소를 세븐일레븐 홈페이지 주소로 맞춰요. 자동으로 못 찾은 매장은 직접 고쳐요");
        titleBox.Anchor = AnchorStyles.Left | AnchorStyles.Top;
        var head = new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 4, RowCount = 1, Margin = new Padding(0) };
        head.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        head.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        head.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        head.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        head.Controls.Add(titleBox, 0, 0);
        _reload.Height = AppStyle.BtnBig; AppStyle.FitWidth(_reload, 40, 120); _reload.Anchor = AnchorStyles.Right | AnchorStyles.Top; _reload.Margin = new Padding(12, 4, 0, 0);
        _reload.Click += async (_, _) => await LoadAsync(fetchBranches: true);
        _apply.Height = AppStyle.BtnBig; AppStyle.FitWidth(_apply, 48, 180); _apply.Anchor = AnchorStyles.Right | AnchorStyles.Top; _apply.Margin = new Padding(12, 4, 0, 0);
        _apply.Click += async (_, _) => await ApplyAsync();
        // 좌표 받기 (2026-12-16) : 세븐 PC 홈페이지 지도 점포찾기에서 서울·인천·경기 지점 좌표를 받아 프로그램 DB에 저장
        _coordBtn.Height = AppStyle.BtnBig; AppStyle.FitWidth(_coordBtn, 40, 120); _coordBtn.Anchor = AnchorStyles.Right | AnchorStyles.Top; _coordBtn.Margin = new Padding(12, 4, 0, 0);
        _coordBtn.Click += async (_, _) => await FetchCoordsAsync();
        head.Controls.Add(_coordBtn, 1, 0);
        head.Controls.Add(_reload, 2, 0);
        head.Controls.Add(_apply, 3, 0);
        root.Controls.Add(head, 0, 0);

        _notice.Visible = false;
        root.Controls.Add(_notice, 0, 1);

        AppStyle.StyleGrid(_grid);
        _grid.AllowUserToAddRows = false;
        _grid.AllowUserToDeleteRows = false;
        _grid.AllowUserToResizeRows = false;
        _grid.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
        _grid.MultiSelect = false;
        _grid.Columns.Add(new DataGridViewCheckBoxColumn { HeaderText = "넣기", Width = 64, SortMode = DataGridViewColumnSortMode.NotSortable });
        _grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "매장", Width = 230, ReadOnly = true, SortMode = DataGridViewColumnSortMode.NotSortable });
        _grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "기사", Width = 90, ReadOnly = true, SortMode = DataGridViewColumnSortMode.NotSortable });
        _grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "상태", Width = 200, ReadOnly = true, SortMode = DataGridViewColumnSortMode.NotSortable });
        _grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "판매박사 지금 주소", AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill, FillWeight = 45, ReadOnly = true, SortMode = DataGridViewColumnSortMode.NotSortable });
        _grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "넣을 주소", AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill, FillWeight = 55, ReadOnly = true, SortMode = DataGridViewColumnSortMode.NotSortable });
        _grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "좌표", Width = 110, ReadOnly = true, SortMode = DataGridViewColumnSortMode.NotSortable });
        _grid.Columns.Add(new DataGridViewButtonColumn { HeaderText = "", Text = "직접 고치기", UseColumnTextForButtonValue = true, Width = 120, FlatStyle = FlatStyle.Flat });
        _grid.CurrentCellDirtyStateChanged += (_, _) => { if (_grid.IsCurrentCellDirty) _grid.CommitEdit(DataGridViewDataErrorContexts.Commit); };
        _grid.CellValueChanged += (_, e) =>
        {
            if (e.RowIndex < 0 || e.ColumnIndex != ColPut || _grid.Rows[e.RowIndex].Tag is not Item it) return;
            it.Skip = !(bool)(_grid.Rows[e.RowIndex].Cells[ColPut].Value ?? false);
            UpdateSummary();
        };
        _grid.CellContentClick += (_, e) => { if (e.RowIndex >= 0 && e.ColumnIndex == ColEdit) Ui.RunSafe(this, _host.Log, "매장 주소 직접 고치기", () => Edit(e.RowIndex)); };
        _grid.CellDoubleClick += (_, e) => { if (e.RowIndex >= 0 && e.ColumnIndex != ColPut && e.ColumnIndex != ColEdit) Ui.RunSafe(this, _host.Log, "매장 주소 직접 고치기", () => Edit(e.RowIndex)); };

        var titleRow = new TableLayoutPanel { Dock = DockStyle.Top, Height = 34, ColumnCount = 2, RowCount = 1, Margin = new Padding(0) };
        titleRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        titleRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        titleRow.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        titleRow.Controls.Add(_summary, 0, 0);
        titleRow.Controls.Add(_dbInfo, 1, 0);
        var hint = new Label
        {
            Text = "'넣기'가 켜진 매장만 [판매박사에 넣기]로 들어가요 · 같은 이름이 여러 곳이거나 홈페이지에 없는 매장은 [직접 고치기]로 지점을 고르거나 주소를 적어 주세요",
            Dock = DockStyle.Top, Height = 46, Font = AppStyle.Font(10f), ForeColor = AppStyle.TextSecondary,
        };

        var filterRow = new TableLayoutPanel { Dock = DockStyle.Top, Height = 56, ColumnCount = 3, RowCount = 1, Margin = new Padding(0) };
        filterRow.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 320));
        filterRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        filterRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        filterRow.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        _search.Dock = DockStyle.Fill; _search.Margin = new Padding(0, 0, 0, 8);
        _search.TextChanged += (_, _) => { if (!_busy) Fill(); };
        _filter.Items.AddRange(Filters);
        _filter.SelectedIndex = 0;
        _filter.SelectedIndexChanged += (_, _) => { if (!_busy) Fill(); };
        filterRow.Controls.Add(_search, 0, 0);
        filterRow.Controls.Add(_filter, 1, 0);

        var card = new Card { Dock = DockStyle.Fill, Padding = new Padding(22, 14, 16, 12), Margin = new Padding(0) };
        _grid.Dock = DockStyle.Fill;
        card.Controls.Add(_grid);
        card.Controls.Add(new Panel { Dock = DockStyle.Top, Height = 6 });
        card.Controls.Add(filterRow);
        card.Controls.Add(hint);
        card.Controls.Add(titleRow);
        root.Controls.Add(card, 0, 2);

        foreach (Control c in root.Controls) c.Margin = new Padding(0, 0, 0, c == _notice ? 10 : 0);
        Controls.Add(root);
        UpdateSummary();
    }

    // ---- 읽기 ----

    /// <param name="fetchBranches">홈페이지 지점 목록도 다시 받을지 (넣은 뒤에는 받아 둔 목록을 그대로 씀)</param>
    private async Task LoadAsync(bool fetchBranches)
    {
        if (_busy) return;
        _busy = true;
        SetBusy(true, "판매박사 매장과 세븐일레븐 홈페이지 지점을 읽는 중...");
        try
        {
            var options = await PanmaeGate.AcquireAsync(_host, this, "매장 주소");
            if (options is null)
            {
                _summary.Text = "판매박사에 연결되면 [홈페이지와 다시 맞춰 보기]를 눌러 주세요";
                return;
            }
            _options = options;
            _devWrite = _host.IsDevelopment && _host.UsesDevFile;   // 개발 모드 db 폴더 파일 (운영 판매박사와 무관한 복사본)
            _canWrite = _devWrite || _host.CanWritePanSlips(options);
            _whyNot = _canWrite ? null
                : PanmaeAccess.WriteBlockReason(options) ?? "설정 › 판매박사 서버 접속의 '발주서에서 판매박사에 전표 넣기'가 꺼져 있어요.";

            var stores = (await Task.Run(() => new CourseSourceReader(options, _host.Log).ReadStoresOnly()))
                         .Where(s => s.IsCourseTarget).ToList();

            string? branchError = null;
            if (fetchBranches || _branches.Count == 0)
            {
                try
                {
                    var b = await SevenBranchSite.FetchAllAsync();
                    _host.Log.Info($"매장 주소 화면: 세븐 홈페이지 지점 {b.Count}곳 받음");
                    if (b.Count < 1000)
                    {
                        _host.Log.Warn($"매장 주소 화면: 홈페이지 지점이 {b.Count}곳뿐 (모양이 바뀌었을 수 있음)");
                        branchError = "세븐일레븐 홈페이지 지점 목록을 제대로 읽지 못했어요(홈페이지 모양이 바뀌었을 수 있어요).";
                        b = [];
                    }
                    _branches = b;
                }
                catch (Exception ex)
                {
                    _host.Log.Warn($"매장 주소 화면: 세븐 홈페이지 지점 받기 실패 - {ex.Message}");
                    branchError = "세븐일레븐 홈페이지에 연결하지 못했어요. 인터넷 연결을 확인해 주세요.";
                    _branches = [];
                }
            }

            // 고친 주소는 다시 맞춰 봐도 남김 (같은 매장)
            var manual = _items.Where(i => i.Manual is not null || i.Skip).ToDictionary(i => i.Store.Id);
            _items.Clear();
            var matched = StoreAddressMatcher.Match(stores.Where(s => s.IsSeven), _branches);
            foreach (var r in matched)
                _items.Add(new Item(r.Store, _branches.Count == 0 ? StoreAddressStatus.NotFound : r.Status, _branches.Count == 0 ? [] : r.Candidates, false));
            foreach (var s in stores.Where(s => !s.IsSeven))
                _items.Add(new Item(s, StoreAddressStatus.NotFound, [], true));
            foreach (var it in _items)
                if (manual.TryGetValue(it.Store.Id, out var old)) { it.Manual = old.Manual; it.ManualSource = old.ManualSource; it.Skip = old.Skip; }

            var saved = options.SourceTime();
            _dbInfo.Text = options.IsServer ? $"판매박사 자료 : 서버에서 {saved:M월 d일 HH:mm}에 읽음"
                : options.Emergency ? $"⚠ 비상 : 이 PC 판매박사 자료 ({options.DataTime:M월 d일 HH:mm} 기준)"
                : $"판매박사 자료 : {saved:M월 d일 HH:mm} 저장본 (개발 모드 db 폴더)";
            _coords = new StoreCoordRepository(_host.Db).GetAll();
            ShowNotice(branchError);
            _host.Log.Info($"매장 주소 화면: 매장 {_items.Count}곳, 넣을 곳 {_items.Count(i => i.Put)}, 직접 고쳐야 할 곳 {_items.Count(i => i.NeedsHand)}");
        }
        catch (PanmaeReadException ex)
        {
            _host.Log.Warn($"매장 주소 화면: 판매박사 매장 읽기 실패 - {ex.Message.Replace('\n', ' ')}");
            Ui.Warn(this, ex.Message);
        }
        catch (Exception ex)
        {
            _host.Log.Error("매장 주소 화면: 읽기", ex);
            Ui.Error(this, "매장 주소를 읽지 못했어요.\n잠시 뒤 [홈페이지와 다시 맞춰 보기]를 눌러 보고, 또 안 되면 [문제 기록] 화면을 사진 찍어 보내 주세요.");
        }
        finally
        {
            _busy = false;
            if (!IsDisposed) { SetBusy(false, null); Fill(); }
        }
    }

    /// <summary>
    /// 세븐 PC 홈페이지 지도 점포찾기에서 서울·인천·경기 지점 좌표를 받아 세븐 매장과 짝지어 프로그램 DB에 저장 (2026-12-16 사용자 요청).
    /// 판매박사는 바꾸지 않는다. 지역 이름만 보내고 우리 매장 이름·주소는 보내지 않는다.
    /// </summary>
    private async Task FetchCoordsAsync()
    {
        if (_busy) return;
        var seven = _items.Where(i => !i.Personal).Select(i => i.Store).ToList();
        if (seven.Count == 0) { Ui.Info(this, "판매박사 세븐 매장을 먼저 읽어야 해요.\n[홈페이지와 다시 맞춰 보기]를 눌러 주세요."); return; }
        if (!Ui.Confirm(this, "세븐일레븐 홈페이지에서 서울·인천·경기 점포 좌표를 받아요.\n지역마다 차례로 받아 1~2분쯤 걸려요. 판매박사는 바꾸지 않아요.\n\n받을까요?")) return;
        _busy = true;
        SetBusy(true, "세븐일레븐 홈페이지에서 좌표를 받는 중...");
        try
        {
            var progress = new Progress<string>(t => { if (!IsDisposed) _summary.Text = "좌표 받는 중 : " + t; });
            var (branches, failed, regions) = await SevenBranchSite.FetchCapitalMapAsync(progress);
            _host.Log.Info($"좌표 받기: 지역 {regions}곳, 지점 {branches.Count}곳, 못 받은 지역 {failed.Count}" + (failed.Count > 0 ? $" ({string.Join(", ", failed)})" : ""));
            if (branches.Count < 500)
            {
                Ui.Warn(this, $"세븐일레븐 홈페이지에서 지점을 {branches.Count}곳만 받았어요. 홈페이지 모양이 바뀌었을 수 있어요.\n좌표는 저장하지 않았어요.");
                return;
            }
            var rows = StoreCoordMatcher.Match(seven, branches);
            var at = DateTime.Now;
            new StoreCoordRepository(_host.Db).Save(at, rows);
            _coords = new StoreCoordRepository(_host.Db).GetAll();
            var miss = rows.Where(r => r.Pick is null).ToList();
            foreach (var r in miss) _host.Log.Info($"  좌표 못 찾음: {r.Store.FullName}({r.Store.Id}) - {r.How}");
            int byAddr = rows.Count(r => r.How is "주소" or "이름·주소");
            Ui.Info(this,
                $"세븐 매장 {seven.Count}곳 중 {rows.Count - miss.Count}곳의 좌표를 저장했어요." +
                (byAddr > 0 ? $"\n(그중 {byAddr}곳은 주소로 가려 짝지었어요)" : "") +
                (miss.Count > 0 ? $"\n\n못 찾은 곳 {miss.Count}곳 : 목록 칸에서 '좌표 없는 세븐 매장'을 골라 보세요.\n대개 홈페이지 이름과 판매박사 이름이 달라서예요." : "") +
                (failed.Count > 0 ? $"\n\n받지 못한 지역 {failed.Count}곳이 있어요({string.Join(", ", failed.Take(5))}{(failed.Count > 5 ? " …" : "")}). 잠시 뒤 다시 받아 보세요." : ""));
            if (miss.Count > 0) _filter.SelectedIndex = 6;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or InvalidOperationException)
        {
            _host.Log.Warn($"좌표 받기 실패: {ex.Message}");
            Ui.Warn(this, ex is InvalidOperationException ? ex.Message : "세븐일레븐 홈페이지에 연결하지 못했어요. 인터넷 연결을 확인하고 다시 해 주세요.");
        }
        catch (Exception ex)
        {
            _host.Log.Error("좌표 받기", ex);
            Ui.Error(this, "좌표를 받지 못했어요.\n잠시 뒤 다시 해 보고, 또 안 되면 [문제 기록] 화면을 사진 찍어 보내 주세요.");
        }
        finally
        {
            _busy = false;
            if (!IsDisposed) { SetBusy(false, null); Fill(); }
        }
    }

    private void ShowNotice(string? branchError)
    {
        var lines = new List<string>();
        if (branchError is not null) lines.Add(branchError + " 주소는 [직접 고치기]로 적을 수 있어요.");
        if (!_canWrite && _whyNot is not null) lines.Add("판매박사에 넣을 수 없어요 : " + _whyNot);
        else if (_devWrite) lines.Add("개발 모드 : [판매박사에 넣기]를 누르면 개발 db 폴더의 판매박사 DB 파일에 넣어요.");
        _notice.Text = string.Join("\n", lines);
        _notice.Visible = lines.Count > 0;
    }

    private void SetBusy(bool busy, string? text)
    {
        _reload.Enabled = !busy;
        _coordBtn.Enabled = !busy;
        _apply.Enabled = !busy;
        if (text is not null) _summary.Text = text;
    }

    // ---- 표 ----

    private bool Matches(Item it)
    {
        bool ok = _filter.SelectedIndex switch
        {
            0 => it.Put || it.NeedsHand || it.Manual is not null || it.Status == StoreAddressStatus.Check && !it.Skip,
            1 => it.Put,
            2 => it.Status == StoreAddressStatus.Check && it.Manual is null,
            3 => it.NeedsHand,
            4 => it.Manual is not null,
            5 => it.Status == StoreAddressStatus.Same && it.Manual is null,
            6 => !it.Personal && !_coords.ContainsKey(it.Store.Id),
            _ => true,
        };
        if (!ok) return false;
        var q = _search.Text.Trim();
        if (q.Length == 0) return true;
        return it.Store.FullName.Contains(q, StringComparison.CurrentCultureIgnoreCase)
               || it.Store.Address.Contains(q, StringComparison.CurrentCultureIgnoreCase)
               || (it.NewAddress?.Contains(q, StringComparison.CurrentCultureIgnoreCase) ?? false);
    }

    /// <summary>손볼 곳(직접 고쳐야 할 곳 → 확인 필요 → 넣을 곳) 먼저, 그 안에서 기사·이름 순.</summary>
    private static int Order(Item it) =>
        it.NeedsHand ? 0 : it.Status == StoreAddressStatus.Check && it.Manual is null ? 1 : it.Put ? 2 : it.Manual is not null ? 3 : 4;

    private void Fill(long? keep = null)
    {
        keep ??= _grid.CurrentRow?.Tag is Item cur ? cur.Store.Id : null;
        _grid.Rows.Clear();
        foreach (var it in _items.Where(Matches).OrderBy(Order).ThenBy(i => i.Store.Driver, StringComparer.CurrentCulture)
                                 .ThenBy(i => i.Store.Name, StringComparer.CurrentCulture))
        {
            var change = it.Change;
            int r = _grid.Rows.Add(it.Put, it.Store.FullName, it.Store.Driver.Length > 0 ? it.Store.Driver : "(없음)", it.StateText,
                                   it.Store.Address.Length > 0 ? it.Store.Address : "(비어 있음)",
                                   change is null ? (it.NewAddress is null ? "" : "(지금과 같음)") : $"{change.NewAddr1} {change.NewAddr2}".Trim());
            var row = _grid.Rows[r];
            row.Tag = it;
            var put = row.Cells[ColPut];
            put.ReadOnly = change is null;   // 넣을 주소가 없으면 켤 수 없음
            if (change is null) put.Style.BackColor = AppStyle.Subtle;
            var state = row.Cells[ColState];
            if (it.NeedsHand) { state.Style.ForeColor = AppStyle.Problem; state.Style.Font = AppStyle.Font(10.5f, true); }
            else if (it.Status == StoreAddressStatus.Check && it.Manual is null) { state.Style.ForeColor = AppStyle.Attn; state.Style.Font = AppStyle.Font(10.5f, true); state.ToolTipText = "지금 주소와 동·도로 이름이 하나도 안 겹쳐요(대개 지번 ↔ 도로명). 다른 매장이 아닌지 한 번 봐 주세요."; }
            else if (it.Manual is not null) state.Style.ForeColor = AppStyle.Info;
            else if (change is null) state.Style.ForeColor = AppStyle.GrayText;
            if (it.Store.Address.Length == 0) row.Cells[ColNow].Style.ForeColor = AppStyle.GrayText;
            if (it.Manual is not null) row.Cells[ColNew].Style.ForeColor = AppStyle.Info;
            var coord = row.Cells[ColCoord];
            if (_coords.TryGetValue(it.Store.Id, out var co))
            {
                coord.Value = $"있음 ({co.FetchedAt:M/d})";
                coord.Style.ForeColor = AppStyle.OkGreenText;
                coord.ToolTipText = $"홈페이지 지점 : {co.BranchName}\n{co.BranchAddress}\n위도 {co.Lat:0.00000}, 경도 {co.Lng:0.00000}";
            }
            else
            {
                coord.Value = it.Personal ? "-" : "없음";
                coord.Style.ForeColor = it.Personal ? AppStyle.GrayText : AppStyle.Attn;
            }
            if (keep == it.Store.Id) { _grid.ClearSelection(); row.Selected = true; _grid.CurrentCell = row.Cells[ColStore]; }
        }
        if (keep is null) _grid.ClearSelection();
        UpdateSummary();
    }

    private void UpdateSummary()
    {
        int put = _items.Count(i => i.Put);
        _apply.Text = put > 0 ? $"판매박사에 넣기 ({put}곳)" : "판매박사에 넣기";
        AppStyle.FitWidth(_apply, 48, 180);
        if (_busy) return;
        _apply.Enabled = put > 0 && _canWrite;
        if (_items.Count == 0) return;
        _summary.Text = $"매장 {_items.Count}곳 · 넣을 곳 {put} · 직접 고쳐야 할 곳 {_items.Count(i => i.NeedsHand)} · " +
                        $"확인 필요 {_items.Count(i => i.Status == StoreAddressStatus.Check && i.Manual is null)} · 이미 같은 곳 {_items.Count(i => i.Change is null && i.NewAddress is not null || i.Status == StoreAddressStatus.Same && i.Manual is null)}";
        _summary.ForeColor = _items.Any(i => i.NeedsHand) ? AppStyle.Attn : AppStyle.TextPrimary;
    }

    private void Edit(int rowIndex)
    {
        if (_busy || _grid.Rows[rowIndex].Tag is not Item it) return;
        using var f = new StoreAddressEditForm(it.Store, _branches, it.Candidates, it.Manual ?? it.NewAddress);
        if (f.ShowDialog(FindForm()) != DialogResult.OK) return;
        if (f.Cleared)
        {
            it.Manual = null;
            it.ManualSource = "";
            it.Skip = true;
        }
        else
        {
            it.Manual = f.Address;
            it.ManualSource = f.Source;
            it.Skip = false;
        }
        _host.Log.Info($"매장 주소 직접 고침: {it.Store.FullName}({it.Store.Id}) → {(f.Cleared ? "넣지 않음" : $"\"{f.Address}\" [{f.Source}]")}");
        Fill(it.Store.Id);
    }

    // ---- 넣기 ----

    private async Task ApplyAsync()
    {
        if (_busy || _options is null) return;
        if (!_canWrite) { Ui.Warn(this, "판매박사에 넣을 수 없어요.\n" + _whyNot); return; }
        var put = _items.Where(i => i.Put).ToList();
        var changes = put.Select(i => i.Change!).ToList();
        if (changes.Count == 0) { Ui.Info(this, "넣을 매장이 없어요."); return; }
        int check = put.Count(i => i.Status == StoreAddressStatus.Check && i.Manual is null);
        int hand = put.Count(i => i.Manual is not null);
        var msg = $"판매박사 매장 주소 {changes.Count}곳을 바꿔요." +
                  (hand > 0 ? $"\n그중 직접 고친 곳 {hand}곳" : "") +
                  (check > 0 ? $"\n그중 확인 필요 {check}곳(지금 주소와 동·도로 이름이 안 겹침)" : "") +
                  "\n\n주소1·주소2만 바꾸고 다른 칸은 그대로예요. 원래 주소는 이 프로그램에 남겨 둬요." +
                  (_devWrite ? "\n(개발 모드 : 개발 db 폴더 판매박사 DB 파일에 넣어요)" : "");
        if (!Ui.ConfirmDanger(this, "판매박사에 주소 넣기", msg, $"{changes.Count}곳 넣기")) return;

        _busy = true;
        SetBusy(true, "판매박사에 주소를 넣는 중...");
        try
        {
            var options = _options;
            var at = DateTime.Now;
            await Task.Run(() => new PanStoreAddressWriter(options, _host.Log).Update(changes));
            try { new StoreAddressRepository(_host.Db).Record(at, options.SourceDbPath, changes, _host.IsDevelopment); }
            catch (Exception ex)
            {
                _host.Log.Error("매장 주소 넣기 기록 저장", ex);
                Ui.Warn(this, "주소는 넣었지만 원래 주소 기록을 이 프로그램에 남기지 못했어요.\n원래 주소는 [문제 기록]에 남아 있어요.");
            }
            foreach (var i in put) { i.Manual = null; i.ManualSource = ""; i.Skip = false; }
            Ui.Info(this, $"판매박사에 매장 주소 {changes.Count}곳을 넣었어요.");
        }
        catch (PanAddressWriteException ex)
        {
            _host.Log.Warn($"매장 주소 넣기 실패: {ex.Message.Replace('\n', ' ')}");
            Ui.Warn(this, ex.Message);
        }
        catch (Exception ex)
        {
            _host.Log.Error("매장 주소 넣기", ex);
            Ui.Error(this, "판매박사에 주소를 넣지 못했어요.\n잠시 뒤 다시 해 보고, 또 안 되면 [문제 기록] 화면을 사진 찍어 보내 주세요.");
        }
        finally
        {
            _busy = false;
            if (!IsDisposed) SetBusy(false, null);
        }
        // 넣었거나 그사이 판매박사에서 바뀌었으면 매장을 다시 읽는다 (홈페이지 목록은 받아 둔 것)
        if (!IsDisposed) await LoadAsync(fetchBranches: false);
    }
}
