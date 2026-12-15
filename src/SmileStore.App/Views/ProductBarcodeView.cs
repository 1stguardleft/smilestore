using SmileStore.App.Controls;
using SmileStore.App.Portal;
using SmileStore.Core.Firebird;
using SmileStore.Core.Portal;
using SmileStore.Core.Storage;

namespace SmileStore.App.Views;

/// <summary>
/// 상품 바코드 화면 (requirement 5.8, plan 3.7) : 판매박사 상품마다 세븐 상품 바코드(13자리)를 보여 준다(보기 전용).
/// 바코드는 판매박사 상품의 품목코드(JAEPUMCODE)에서 읽는다(2026-12-12 변경). 입력·수정은 메인 PC 판매박사에서 하고,
/// 이 화면을 다시 열거나 [다시 읽기]를 누르면 판매박사에서 다시 읽는다(UI 점검 2026-12-15 : 찾기·'바코드 없는 것만'·복사 알림). 포탈 입고 입력·일정산 상세·재고 채우기가 이 바코드로 포탈 상품을 찾는다.
/// 포탈 상품 목록 [목록 받기]는 포탈을 조회만 해서, 판매박사 바코드가 어느 세븐 상품인지 옆에 보여 준다.
/// </summary>
public sealed class ProductBarcodeView : UserControl
{
    private readonly AppHost _host;
    private readonly ProductBarcodeRepository _repo;

    private readonly DataGridView _grid = new();
    private readonly DataGridView _portalGrid = new();
    private readonly Label _count = new() { Dock = DockStyle.Fill, Font = AppStyle.Section(), ForeColor = AppStyle.TextPrimary, TextAlign = ContentAlignment.MiddleLeft };
    private readonly Label _dbInfo = new() { AutoSize = true, Font = AppStyle.Font(10f), ForeColor = AppStyle.TextSecondary, Anchor = AnchorStyles.Right, Margin = new Padding(8, 0, 0, 0) };
    private readonly Label _portalInfo = new() { Dock = DockStyle.Top, Height = 50, Font = AppStyle.Font(10f), ForeColor = AppStyle.TextSecondary };
    private readonly AntdUI.Button _fetch = AppStyle.SecondaryButton("목록 받기");
    private readonly AntdUI.Button _reload = AppStyle.SecondaryButton("판매박사에서 다시 읽기");
    private readonly AntdUI.Input _search = AntdKit.Input("이름이나 바코드로 찾기");
    private readonly AntdUI.Checkbox _onlyMissing = AntdKit.Check("바코드 없는 것만", 10.5f);
    private bool _busy;          // 판매박사 상품을 읽는 중 (다시 읽기를 겹쳐 하지 않게)
    private bool _notRead;       // 판매박사에 연결하지 않았거나 못 읽어 상품 목록이 비어 있음

    private IReadOnlyList<PanProduct> _products = [];
    private PanSampleStore? _sample;
    private IReadOnlyDictionary<string, PortalItem> _portal = new Dictionary<string, PortalItem>();
    private DateTime? _portalAt;
    private string _dbText = "";

    private const int ColName = 0, ColRecent = 1, ColBarcode = 2, ColPortal = 3, ColCost = 4;

    public ProductBarcodeView(AppHost host)
    {
        _host = host;
        _repo = new ProductBarcodeRepository(host.Db);
        BackColor = AppStyle.PageBg;
        Build();
        Load += async (_, _) => await LoadAsync();
    }

    /// <summary>판매박사 상품을 다시 읽는다(셸이 이 화면으로 올 때·[다시 읽기]). 읽는 중이면 아무것도 안 함.</summary>
    public void Reload()
    {
        if (_busy || IsDisposed) return;
        _ = LoadAsync();
    }

    private void Build()
    {
        var root = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2, BackColor = AppStyle.PageBg };
        // 모든 화면 공통 머리 : 큰 제목 → 그 아래 한 줄 설명 (UI 점검 2026-12-15)
        // 오른쪽 위에 이 화면의 할 일 [판매박사에서 다시 읽기] (다른 화면과 같은 배치, 2026-12-15)
        var titleBox = AppStyle.PageHead("상품 바코드", "포탈에 입고를 넣을 때 판매박사 상품을 세븐 상품과 바코드로 짝지어요");
        titleBox.Anchor = AnchorStyles.Left | AnchorStyles.Top;
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        var head = new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 2, RowCount = 1, Margin = new Padding(0) };
        head.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        head.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        head.Controls.Add(titleBox, 0, 0);
        _reload.Height = AppStyle.BtnNormal; AppStyle.FitWidth(_reload, 40, 120); _reload.Anchor = AnchorStyles.Right | AnchorStyles.Top; _reload.Margin = new Padding(12, 4, 0, 0);
        _reload.Click += (_, _) => Reload();
        head.Controls.Add(_reload, 1, 0);
        root.Controls.Add(head, 0, 0);

        var body = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, Margin = new Padding(0) };
        body.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        body.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        body.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 400));

        // 왼쪽 : 판매박사 상품 표 (보기 전용)
        AppStyle.StyleGrid(_grid);
        _grid.AllowUserToAddRows = false;
        _grid.AllowUserToDeleteRows = false;
        _grid.AllowUserToResizeRows = false;
        _grid.ReadOnly = true;
        _grid.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
        _grid.MultiSelect = false;
        _grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "판매박사 상품", AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill, SortMode = DataGridViewColumnSortMode.NotSortable });
        _grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "최근 8주", Width = 110, SortMode = DataGridViewColumnSortMode.NotSortable, DefaultCellStyle = { Alignment = DataGridViewContentAlignment.MiddleRight } });
        _grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "세븐 바코드 (품목코드)", Width = 190, SortMode = DataGridViewColumnSortMode.NotSortable, DefaultCellStyle = { Font = AppStyle.Font(11f, true) } });
        _grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "포탈 상품", Width = 230, SortMode = DataGridViewColumnSortMode.NotSortable });
        _grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "세븐 원가", Width = 90, SortMode = DataGridViewColumnSortMode.NotSortable, DefaultCellStyle = { Alignment = DataGridViewContentAlignment.MiddleRight, Format = "N0" } });

        var titleRow = new TableLayoutPanel { Dock = DockStyle.Top, Height = 34, ColumnCount = 2, RowCount = 1, Margin = new Padding(0) };
        titleRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        titleRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        titleRow.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        titleRow.Controls.Add(_count, 0, 0);
        titleRow.Controls.Add(_dbInfo, 1, 0);
        var hint = new Label
        {
            Text = "메인 PC 판매박사에서 상품의 품목코드 칸에 세븐 바코드 13자리를 넣고 [판매박사에서 다시 읽기]를 누르면 보여요 · " +
                   "여러 상품이 같은 바코드여도 돼요",
            Dock = DockStyle.Top, Height = 46, Font = AppStyle.Font(10f), ForeColor = AppStyle.TextSecondary,
        };

        // 찾기 · 바코드 없는 것만 (다시 읽기는 화면 오른쪽 위로, 2026-12-15)
        var filterRow = new TableLayoutPanel { Dock = DockStyle.Top, Height = 56, ColumnCount = 3, RowCount = 1, Margin = new Padding(0) };
        filterRow.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 320));
        filterRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        filterRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        filterRow.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        _search.Dock = DockStyle.Fill; _search.Margin = new Padding(0, 0, 0, 8);   // 높이 48 = 설정 화면 입력칸과 같은 크기 _search.Font = AppStyle.Font(11f);
        _search.TextChanged += (_, _) => { if (!_busy) Fill(0); };
        _onlyMissing.Anchor = AnchorStyles.Left; _onlyMissing.Margin = new Padding(16, 0, 0, 0);
        _onlyMissing.CheckedChanged += (_, _) => { if (!_busy) Fill(0); };
        filterRow.Controls.Add(_search, 0, 0);
        filterRow.Controls.Add(_onlyMissing, 1, 0);

        var card = new Card { Dock = DockStyle.Fill, Padding = new Padding(22, 14, 16, 12), Margin = new Padding(0, 0, 16, 0) };
        _grid.Dock = DockStyle.Fill;
        card.Controls.Add(_grid);
        card.Controls.Add(new Panel { Dock = DockStyle.Top, Height = 6 });
        card.Controls.Add(filterRow);
        card.Controls.Add(hint);
        card.Controls.Add(titleRow);
        body.Controls.Add(card, 0, 0);

        // 오른쪽 : 받아 둔 포탈 상품 목록
        AppStyle.StyleGrid(_portalGrid);
        _portalGrid.AllowUserToAddRows = false;
        _portalGrid.AllowUserToDeleteRows = false;
        _portalGrid.AllowUserToResizeRows = false;
        _portalGrid.ReadOnly = true;
        _portalGrid.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
        _portalGrid.MultiSelect = false;
        _portalGrid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "포탈 상품", AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill });
        _portalGrid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "바코드", Width = 140 });
        _portalGrid.CellDoubleClick += (_, e) =>
        {
            if (e.RowIndex >= 0) Ui.RunSafe(this, _host.Log, "포탈 상품 바코드 복사", () => CopyPortalBarcode(e.RowIndex));
        };
        // 제목 줄 오른쪽에 [목록 받기] (예전에는 카드 폭 가득한 버튼, 2026-12-15)
        _fetch.Height = AppStyle.BtnNormal; AppStyle.FitWidth(_fetch, 36); _fetch.Anchor = AnchorStyles.Right; _fetch.Margin = new Padding(0);
        _fetch.Click += async (_, _) => await FetchPortalAsync();
        var side = new Card { Dock = DockStyle.Fill, Padding = new Padding(22, 14, 16, 12), Margin = new Padding(0) };
        _portalGrid.Dock = DockStyle.Fill;
        var sideTitle = new TableLayoutPanel { Dock = DockStyle.Top, Height = AppStyle.BtnNormal + 4, ColumnCount = 2, RowCount = 1, Margin = new Padding(0) };
        sideTitle.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        sideTitle.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        sideTitle.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        sideTitle.Controls.Add(new Label { Text = "포탈 상품 목록", Dock = DockStyle.Fill, Font = AppStyle.Section(), ForeColor = AppStyle.TextPrimary, TextAlign = ContentAlignment.MiddleLeft, Margin = new Padding(0) }, 0, 0);
        sideTitle.Controls.Add(_fetch, 1, 0);
        side.Controls.Add(_portalGrid);
        side.Controls.Add(new Panel { Dock = DockStyle.Top, Height = 6 });
        side.Controls.Add(_portalInfo);
        side.Controls.Add(sideTitle);
        body.Controls.Add(side, 1, 0);

        root.Controls.Add(body, 0, 1);
        foreach (Control c in root.Controls) c.Margin = new Padding(0);
        Controls.Add(root);
    }

    private async Task LoadAsync()
    {
        if (_busy) return;
        _busy = true;
        _reload.Enabled = false;
        _count.Text = "판매박사 상품을 읽는 중...";
        try
        {
            var options = await PanmaeGate.AcquireAsync(_host, this, "상품 바코드 보기");
            if (options is null)
            {
                // 그만둠(안내는 이미 함) : 받아 둔 포탈 상품 목록만 아래에서 보여 준다
                _products = [];
                _notRead = true;
                _dbText = "판매박사에 연결되면 [판매박사에서 다시 읽기]를 눌러 주세요";
            }
            else
            {
                var today = DateOnly.FromDateTime(DateTime.Today);
                var (products, sample) = await Task.Run(() => new PanmaeItemReader(options, _host.Log).ReadProducts(today));
                _products = products;
                _sample = sample;
                _notRead = false;
                var saved = options.SourceTime();
                _dbText = options.IsServer ? $"판매박사 자료 : 서버에서 {saved:M월 d일 HH:mm}에 읽음"
                    : options.Emergency ? $"⚠ 비상 : 이 PC 판매박사 자료 ({options.DataTime:M월 d일 HH:mm} 기준)"
                    : $"판매박사 자료 : {saved:M월 d일 HH:mm} 저장본";
            }
        }
        catch (PanmaeReadException ex)
        {
            _host.Log.Warn($"상품 바코드 화면: 판매박사 상품 읽기 실패 - {ex.Message.Replace('\n', ' ')}");
            _notRead = _products.Count == 0;
            Ui.Warn(this, ex.Message);
        }
        catch (Exception ex)
        {
            _host.Log.Error("상품 바코드 화면: 판매박사 상품 읽기", ex);
            _notRead = _products.Count == 0;
            Ui.Error(this, "판매박사 상품을 읽지 못했어요.\n잠시 뒤 [판매박사에서 다시 읽기]를 눌러 보고, 또 안 되면 [문제 기록] 화면을 사진 찍어 보내 주세요.");
        }
        finally
        {
            _busy = false;
            if (!IsDisposed) _reload.Enabled = true;
        }
        if (IsDisposed) return;
        Ui.RunSafe(this, _host.Log, "상품 바코드 불러오기", () =>
        {
            (_portal, _portalAt) = _repo.GetPortalItems();
            Fill(0);
            FillPortal();
        });
    }

    /// <summary>찾기 글자·'바코드 없는 것만'에 맞는 상품인지.</summary>
    private bool Matches(PanProduct p)
    {
        if (_onlyMissing.Checked && p.Barcode is not null) return false;
        var q = _search.Text.Trim();
        if (q.Length == 0) return true;
        return p.Name.Contains(q, StringComparison.CurrentCultureIgnoreCase)
               || (p.Barcode?.Contains(q, StringComparison.OrdinalIgnoreCase) ?? false);
    }

    private void Fill(int select)
    {
        _grid.Rows.Clear();
        int shown = 0;
        foreach (var p in _products)
        {
            if (!Matches(p)) continue;
            shown++;
            var name = p.InMaster ? p.Name : p.Name + " (판매박사 목록에 없음)";
            int r = _grid.Rows.Add(name, p.RecentLines > 0 ? $"{p.RecentLines}회 판매" : "", p.Barcode ?? "", "", "");
            PaintPortalCell(_grid.Rows[r], p.Barcode);
            if (p.RecentLines == 0) _grid.Rows[r].Cells[ColName].Style.ForeColor = AppStyle.GrayText;
        }
        int done = _products.Count(p => p.Barcode is not null);
        bool filtered = _onlyMissing.Checked || _search.Text.Trim().Length > 0;
        _count.Text = _notRead ? "판매박사에 연결하지 않아 상품을 못 읽었어요"
            : _products.Count == 0 ? "판매박사 상품이 없어요"
            : $"판매박사 상품 {_products.Count}개 · 바코드 있는 상품 {done}개" + (filtered ? $" · 찾은 상품 {shown}개" : "");
        _count.ForeColor = _notRead ? AppStyle.Attn : AppStyle.TextPrimary;
        _dbInfo.Text = _dbText;
        if (_grid.Rows.Count > 0)
        {
            int idx = Math.Clamp(select, 0, _grid.Rows.Count - 1);
            _grid.ClearSelection();
            _grid.Rows[idx].Selected = true;
            _grid.CurrentCell = _grid.Rows[idx].Cells[ColName];
        }
    }

    /// <summary>판매박사 바코드가 포탈 목록의 어느 상품인지 표시(13자리가 아니면 빨강, 목록을 받은 적이 없으면 안내).</summary>
    private void PaintPortalCell(DataGridViewRow row, string? barcode)
    {
        var cell = row.Cells[ColPortal];
        row.Cells[ColCost].Value = null;
        cell.Style.ForeColor = AppStyle.TextPrimary;
        if (barcode is null) { cell.Value = ""; return; }
        if (!ProductBarcodeRepository.IsValid(barcode))
        {
            cell.Value = "바코드가 13자리 숫자가 아니에요";
            cell.Style.ForeColor = AppStyle.CheckRedText;
            row.Cells[ColBarcode].Style.ForeColor = AppStyle.CheckRedText;
            return;
        }
        if (_portalAt is null)
        {
            cell.Value = "포탈 목록을 받으면 보여요";
            cell.Style.ForeColor = AppStyle.GrayText;
            return;
        }
        if (_portal.TryGetValue(barcode, out var p))
        {
            cell.Value = p.ItemName;
            row.Cells[ColCost].Value = p.CostPrice;
        }
        else
        {
            cell.Value = "포탈 목록에 없는 바코드";
            cell.Style.ForeColor = AppStyle.CheckRedText;
        }
    }

    private void FillPortal()
    {
        _portalGrid.Rows.Clear();
        foreach (var p in _portal.Values.OrderBy(p => p.ItemName, StringComparer.CurrentCulture))
            _portalGrid.Rows.Add(p.ItemName ?? "", p.Barcode);
        _portalInfo.Text = _portalAt is { } at
            ? $"{at:M월 d일 HH:mm}에 받음 · {_portal.Count}개\n두 번 누르면 바코드를 복사해요 (판매박사에 붙여 넣기)"
            : "아직 받지 않았어요. 위 버튼을 누르면 포탈에서\n상품 목록을 읽어 와요 (조회만, 30초쯤)";
    }

    /// <summary>포탈 상품의 바코드를 클립보드에 복사한다(판매박사 품목코드 칸에 붙여 넣는 용도).</summary>
    private void CopyPortalBarcode(int portalRow)
    {
        var barcode = _portalGrid.Rows[portalRow].Cells[1].Value as string;
        var portalName = _portalGrid.Rows[portalRow].Cells[0].Value as string;
        if (string.IsNullOrEmpty(barcode)) return;
        Clipboard.SetText(barcode);
        _dbInfo.Text = $"✓ {portalName} 바코드 복사함 ({barcode})";
        if (FindForm() is { } form)
            AntdUI.Message.success(form, "바코드를 복사했어요", AppStyle.Font(10.5f), 2);
    }

    /// <summary>포탈 [입고 및 조정] 목록을 조회만 해서 상품 목록으로 저장한다(최근 세븐 입고 점포 하나로 조회).</summary>
    private async Task FetchPortalAsync()
    {
        if (_sample is null)
        {
            Ui.Warn(this, "최근 8주 판매박사에 세븐일레븐 입고 전표가 없어 포탈 목록을 받을 점포를 찾지 못했어요.");
            return;
        }
        var oldText = _fetch.Text;
        _fetch.Enabled = false;
        _fetch.Text = "받는 중...";
        try
        {
            var q = WarhQuery.ForDate(_sample.StoreCode, _sample.StoreName, _sample.Date, DateOnly.FromDateTime(DateTime.Today));
            _host.Log.Info($"===== 포탈 상품 목록 받기 (조회만): {q.StoreCode} {q.StoreName} {q.WarhDate:yyyy-MM-dd} =====");
            var progress = new Progress<string>(s => _portalInfo.Text = $"파트너포탈 · {s}...");
            var list = await Task.Run(async () =>
            {
                return await _host.Portal.UseAsync(client => client.Api.RetrieveAsync(q), progress);
            });
            var check = WarhListCheck.Check(list);
            if (list.Items.Count == 0)
            {
                Ui.Warn(this, "포탈 상품 목록이 비어 있어요. 잠시 뒤 다시 받아 주세요.");
                return;
            }
            _repo.SavePortalItems(list.Items);
            (_portal, _portalAt) = _repo.GetPortalItems();
            _host.Log.Info($"포탈 상품 목록 저장: {list.Items.Count}개 (바코드 빈 행 {check.NoBarcode.Count}, 같은 바코드 {check.DupBarcode.Count})");
            FillPortal();
            Fill(_grid.CurrentRow?.Index ?? 0);
            if (!check.BarcodeOk)
                Ui.Warn(this, $"포탈 상품 중 바코드가 없거나 같은 바코드가 여러 개인 상품이 있어요.\n그 상품은 포탈에 입고를 넣을 수 없어요.\n\n{WarhListCheck.Report(check, list).Split('\n').Take(6).Aggregate((a, b) => a + "\n" + b)}");
        }
        catch (SevenDataException ex)
        {
            _host.Log.Warn($"포탈 상품 목록 받기 실패: {ex.Message.Replace('\n', ' ')}");
            Ui.Warn(this, ex.Message);
            FillPortal();
        }
        catch (Exception ex)
        {
            _host.Log.Error("포탈 상품 목록 받기", ex);
            Ui.Error(this, "포탈 상품 목록을 받지 못했어요.\n잠시 뒤 다시 받아 보고, 또 안 되면 [문제 기록] 화면을 사진 찍어 보내 주세요.");
            FillPortal();
        }
        finally
        {
            _fetch.Text = oldText;
            _fetch.Enabled = true;
        }
    }
}
