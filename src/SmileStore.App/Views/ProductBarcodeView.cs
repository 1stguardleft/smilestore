using SmileStore.App.Portal;
using SmileStore.Core.Firebird;
using SmileStore.Core.Portal;
using SmileStore.Core.Storage;

namespace SmileStore.App.Views;

/// <summary>
/// 상품 바코드 화면 (requirement 5.8, plan 3.7) : 판매박사 상품마다 세븐 상품 바코드(13자리)를 넣는다.
/// 포탈에 입고를 넣을 때 이 바코드로 포탈 상품을 찾는다. 고칠 때마다 바로 프로그램 DB에 저장(판매박사 DB는 읽기만).
/// [포탈 상품 목록 받기]는 포탈을 조회만 해서, 넣은 바코드가 어느 세븐 상품인지 옆에 보여 준다.
/// </summary>
public sealed class ProductBarcodeView : UserControl
{
    private readonly AppHost _host;
    private readonly ProductBarcodeRepository _repo;

    private readonly DataGridView _grid = new();
    private readonly DataGridView _portalGrid = new();
    private readonly Label _count = new() { Dock = DockStyle.Fill, Font = AppStyle.Section(), ForeColor = AppStyle.TextPrimary, TextAlign = ContentAlignment.MiddleLeft };
    private readonly Label _saved = new() { AutoSize = true, Font = AppStyle.Font(9.5f, true), ForeColor = AppStyle.OkGreenText, Anchor = AnchorStyles.Right, Margin = new Padding(8, 0, 0, 0) };
    private readonly Label _portalInfo = new() { Dock = DockStyle.Top, Height = 44, Font = AppStyle.Font(9.5f), ForeColor = AppStyle.TextSecondary };
    private readonly AntdUI.Button _fetch = AppStyle.SecondaryButton("포탈 상품 목록 받기");

    private IReadOnlyList<PanProduct> _products = [];
    private PanSampleStore? _sample;
    private IReadOnlyDictionary<long, ProductBarcode> _barcodes = new Dictionary<long, ProductBarcode>();
    private IReadOnlyDictionary<string, PortalItem> _portal = new Dictionary<string, PortalItem>();
    private DateTime? _portalAt;
    private List<(long Id, string Name)> _rows = [];
    private bool _filling;

    private const int ColName = 0, ColRecent = 1, ColBarcode = 2, ColPortal = 3, ColCost = 4;

    public ProductBarcodeView(AppHost host)
    {
        _host = host;
        _repo = new ProductBarcodeRepository(host.Db);
        BackColor = AppStyle.PageBg;
        Build();
        Load += async (_, _) => await LoadAsync();
    }

    private void Build()
    {
        var root = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2, BackColor = AppStyle.PageBg };
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 86));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        var titleBox = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false, Anchor = AnchorStyles.Left, Margin = new Padding(0) };
        titleBox.Controls.Add(new Label { Text = "포탈에 입고를 넣을 때 판매박사 상품을 세븐 상품과 바코드로 짝지어요", AutoSize = true, Font = AppStyle.Font(10f), ForeColor = AppStyle.TextSecondary, Margin = new Padding(0, 0, 0, 2) });
        titleBox.Controls.Add(new Label { Text = "상품 바코드", AutoSize = true, Font = AppStyle.PageTitle(), ForeColor = AppStyle.TextPrimary, Margin = new Padding(0) });
        root.Controls.Add(titleBox, 0, 0);

        var body = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, Margin = new Padding(0) };
        body.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        body.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        body.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 400));

        // 왼쪽 : 판매박사 상품 표
        AppStyle.StyleGrid(_grid);
        _grid.AllowUserToAddRows = false;
        _grid.AllowUserToDeleteRows = false;
        _grid.AllowUserToResizeRows = false;
        _grid.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
        _grid.MultiSelect = false;
        _grid.EditMode = DataGridViewEditMode.EditOnKeystrokeOrF2;
        _grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "판매박사 상품", ReadOnly = true, AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill, SortMode = DataGridViewColumnSortMode.NotSortable });
        _grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "최근 8주", Width = 90, ReadOnly = true, SortMode = DataGridViewColumnSortMode.NotSortable, DefaultCellStyle = { Alignment = DataGridViewContentAlignment.MiddleRight } });
        _grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "세븐 바코드 (13자리)", Width = 190, MaxInputLength = 20, SortMode = DataGridViewColumnSortMode.NotSortable, DefaultCellStyle = { BackColor = AppStyle.MemoYellow, Font = AppStyle.Font(11f, true) } });
        _grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "포탈 상품", Width = 230, ReadOnly = true, SortMode = DataGridViewColumnSortMode.NotSortable });
        _grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "세븐 원가", Width = 90, ReadOnly = true, SortMode = DataGridViewColumnSortMode.NotSortable, DefaultCellStyle = { Alignment = DataGridViewContentAlignment.MiddleRight, Format = "N0" } });
        _grid.CellDoubleClick += (_, e) => { if (e.RowIndex >= 0 && e.ColumnIndex == ColBarcode) _grid.BeginEdit(true); };
        _grid.CellValueChanged += OnBarcodeChanged;

        var titleRow = new TableLayoutPanel { Dock = DockStyle.Top, Height = 34, ColumnCount = 2, RowCount = 1, Margin = new Padding(0) };
        titleRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        titleRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        titleRow.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        titleRow.Controls.Add(_count, 0, 0);
        titleRow.Controls.Add(_saved, 1, 0);
        var hint = new Label
        {
            Text = "노란 칸을 누르고 바코드 13자리를 넣은 뒤 Enter를 누르면 저장돼요 · 지우려면 칸을 비우세요 · " +
                   "오른쪽 포탈 상품을 두 번 누르면 고른 상품에 그 바코드가 들어가요 · 여러 상품이 같은 바코드여도 돼요",
            Dock = DockStyle.Top, Height = 44, Font = AppStyle.Small(), ForeColor = AppStyle.TextSecondary,
        };
        var card = new Card { Dock = DockStyle.Fill, Padding = new Padding(16, 10, 8, 8), Margin = new Padding(0, 0, 16, 0) };
        _grid.Dock = DockStyle.Fill;
        card.Controls.Add(_grid);
        card.Controls.Add(new Panel { Dock = DockStyle.Top, Height = 6 });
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
            if (e.RowIndex >= 0) Ui.RunSafe(this, _host.Log, "포탈 상품 바코드 넣기", () => UsePortalBarcode(e.RowIndex));
        };
        _fetch.Height = 40; _fetch.Dock = DockStyle.Top;
        _fetch.Click += async (_, _) => await FetchPortalAsync();
        var side = new Card { Dock = DockStyle.Fill, Padding = new Padding(16, 12, 12, 8), Margin = new Padding(0) };
        _portalGrid.Dock = DockStyle.Fill;
        side.Controls.Add(_portalGrid);
        side.Controls.Add(new Panel { Dock = DockStyle.Top, Height = 6 });
        side.Controls.Add(_portalInfo);
        side.Controls.Add(_fetch);
        side.Controls.Add(new Label { Text = "포탈 상품 목록", Dock = DockStyle.Top, Height = 34, Font = AppStyle.Section(), ForeColor = AppStyle.TextPrimary, TextAlign = ContentAlignment.MiddleLeft });
        body.Controls.Add(side, 1, 0);

        root.Controls.Add(body, 0, 1);
        foreach (Control c in root.Controls) c.Margin = new Padding(0);
        Controls.Add(root);
    }

    private async Task LoadAsync()
    {
        _count.Text = "판매박사 상품을 읽는 중...";
        try
        {
            var options = _host.CreatePanmaeOptions();
            var today = DateOnly.FromDateTime(DateTime.Today);
            var (products, sample) = await Task.Run(() => new PanmaeItemReader(options, _host.Log).ReadProducts(today));
            _products = products;
            _sample = sample;
        }
        catch (PanmaeReadException ex)
        {
            _host.Log.Warn($"상품 바코드 화면: 판매박사 상품 읽기 실패 - {ex.Message.Replace('\n', ' ')}");
            Ui.Warn(this, ex.Message + "\n\n이미 넣은 바코드만 보여 드려요.");
        }
        catch (Exception ex)
        {
            _host.Log.Error("상품 바코드 화면: 판매박사 상품 읽기", ex);
            Ui.Error(this, $"판매박사 상품을 읽지 못했습니다.\n\n{ex.Message}\n\n이미 넣은 바코드만 보여 드려요.");
        }
        Ui.RunSafe(this, _host.Log, "상품 바코드 불러오기", () =>
        {
            _barcodes = _repo.GetAll();
            (_portal, _portalAt) = _repo.GetPortalItems();
            Fill(0);
            FillPortal();
        });
    }

    private void Fill(int select)
    {
        _filling = true;
        try
        {
            // 판매박사 상품 + 바코드는 있는데 지금 판매박사 목록에 없는 상품(지워진 상품 등)
            _rows = _products.Select(p => (p.Id, p.Name)).ToList();
            var known = _rows.Select(r => r.Id).ToHashSet();
            _rows.AddRange(_barcodes.Values.Where(b => !known.Contains(b.PanItemId)).Select(b => (b.PanItemId, b.PanItemName + " (판매박사 목록에 없음)")));
            var recent = _products.ToDictionary(p => p.Id, p => p.RecentLines);

            _grid.Rows.Clear();
            foreach (var (id, name) in _rows)
            {
                var barcode = _barcodes.GetValueOrDefault(id)?.Barcode;
                var lines = recent.GetValueOrDefault(id);
                int r = _grid.Rows.Add(name, lines > 0 ? $"{lines}번" : "", barcode ?? "", "", "");
                PaintPortalCell(_grid.Rows[r], barcode);
                if (lines == 0) _grid.Rows[r].Cells[ColName].Style.ForeColor = AppStyle.GrayText;
            }
            int done = _rows.Count(r => _barcodes.ContainsKey(r.Id));
            _count.Text = _rows.Count == 0 ? "판매박사 상품이 없어요" : $"판매박사 상품 {_rows.Count}개 · 바코드 넣은 상품 {done}개";
            if (_grid.Rows.Count > 0)
            {
                int idx = Math.Clamp(select, 0, _grid.Rows.Count - 1);
                _grid.ClearSelection();
                _grid.Rows[idx].Selected = true;
                _grid.CurrentCell = _grid.Rows[idx].Cells[ColBarcode];
            }
        }
        finally { _filling = false; }
    }

    /// <summary>넣은 바코드가 포탈 목록의 어느 상품인지 표시(목록을 받은 적이 없으면 안내).</summary>
    private void PaintPortalCell(DataGridViewRow row, string? barcode)
    {
        var cell = row.Cells[ColPortal];
        row.Cells[ColCost].Value = null;
        cell.Style.ForeColor = AppStyle.TextPrimary;
        if (barcode is null) { cell.Value = ""; return; }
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
            ? $"{at:M월 d일 HH:mm}에 받음 · {_portal.Count}개\n두 번 누르면 왼쪽에서 고른 상품에 넣어요"
            : "아직 받지 않았어요. 위 버튼을 누르면 포탈에서\n상품 목록을 읽어 와요 (조회만, 30초쯤)";
    }

    private void OnBarcodeChanged(object? sender, DataGridViewCellEventArgs e)
    {
        if (_filling || e.RowIndex < 0 || e.RowIndex >= _rows.Count || e.ColumnIndex != ColBarcode) return;
        var input = _grid.Rows[e.RowIndex].Cells[ColBarcode].Value as string;
        int row = e.RowIndex;
        BeginInvoke(() => Ui.RunSafe(this, _host.Log, "상품 바코드 저장", () => SaveBarcode(row, input)));
    }

    private void SaveBarcode(int row, string? input)
    {
        var (id, name) = _rows[row];
        var b = ProductBarcodeRepository.Normalize(input);
        if (b is null)
        {
            if (!_barcodes.ContainsKey(id)) return;
            _repo.Remove(id);
            _host.Log.Info($"상품 바코드 지움: {name} ({id})");
            Reload(row, $"‘{name}’ 바코드 지움");
            return;
        }
        if (!ProductBarcodeRepository.IsValid(b))
        {
            Ui.Warn(this, $"바코드는 숫자 13자리로 넣어 주세요.\n(넣은 값 : {input?.Trim()}, {b.Length}자리)");
            Reload(row, null);
            return;
        }
        if (_barcodes.GetValueOrDefault(id)?.Barcode == b) return;
        _repo.Set(id, name, b);
        var portalName = _portal.GetValueOrDefault(b)?.ItemName;
        _host.Log.Info($"상품 바코드 저장: {name} ({id}) → {b}" + (portalName is null ? "" : $" ({portalName})"));
        Reload(row, $"‘{name}’ 바코드 저장");
    }

    private void Reload(int row, string? savedText)
    {
        _barcodes = _repo.GetAll();
        Fill(row);
        if (savedText is not null) _saved.Text = $"✓ {savedText}됨 ({DateTime.Now:HH:mm:ss})";
    }

    private void UsePortalBarcode(int portalRow)
    {
        var barcode = _portalGrid.Rows[portalRow].Cells[1].Value as string;
        var portalName = _portalGrid.Rows[portalRow].Cells[0].Value as string;
        int row = _grid.CurrentRow?.Index ?? -1;
        if (barcode is null) return;
        if (row < 0 || row >= _rows.Count)
        {
            Ui.Warn(this, "왼쪽 표에서 바코드를 넣을 판매박사 상품을 먼저 골라 주세요.");
            return;
        }
        var (id, name) = _rows[row];
        var old = _barcodes.GetValueOrDefault(id)?.Barcode;
        if (old == barcode) return;
        if (old is not null && !Ui.Confirm(this, $"‘{name}’의 바코드를 바꿀까요?\n\n{old} → {barcode} ({portalName})")) return;
        SaveBarcode(row, barcode);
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
                await using var client = await PortalWarhClient.OpenAsync(_host.Settings, _host.Log, progress);
                return await client.Api.RetrieveAsync(q);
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
            Ui.Error(this, $"포탈 상품 목록을 받지 못했습니다.\n\n{ex.Message}\n\n문제가 계속되면 개발자에게 logs 폴더의 기록을 전달해 주세요.");
            FillPortal();
        }
        finally
        {
            _fetch.Text = oldText;
            _fetch.Enabled = true;
        }
    }
}
