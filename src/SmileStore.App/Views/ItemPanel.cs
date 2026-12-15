using SmileStore.Core.Course;
using SmileStore.Core.Firebird;
using SmileStore.Core.Storage;

namespace SmileStore.App.Views;

/// <summary>
/// 발주서 품목 관리 (requirement 8.4) : 모든 코스 공통 품목의 이름·순서·사용 여부. 고칠 때마다 바로 저장.
/// </summary>
internal sealed class ItemPanel : UserControl
{
    private readonly AppHost _host;
    private readonly CourseRepository _repo;
    private readonly CourseCatalog _catalog;
    private readonly DataGridView _grid = new();
    private readonly Label _saved = new() { AutoSize = true, Font = AppStyle.Small(), ForeColor = AppStyle.OkGreenText, Margin = new Padding(12, 12, 0, 0) };
    private readonly Label _count = new() { Dock = DockStyle.Top, Height = 34, Font = AppStyle.Section(), ForeColor = AppStyle.TextPrimary, TextAlign = ContentAlignment.MiddleLeft };
    private List<OrderItem> _items = [];
    private Dictionary<long, string> _productNames = [];   // 판매박사 상품 목록(JAEPUM) 이름 : 최근 안 팔린 상품 이름도 보이게
    private bool _filling;

    private const int ColName = 1, ColUse = 2;

    public ItemPanel(AppHost host, CourseRepository repo, CourseCatalog catalog)
    {
        _host = host;
        _repo = repo;
        _catalog = catalog;
        BackColor = AppStyle.PageBg;
        Build();
        _items = _repo.GetItems().ToList();
        Fill(0);
        Load += async (_, _) => await LoadProductNamesAsync();
    }

    /// <summary>판매박사 상품 이름을 읽어 둔다(실패해도 화면은 그대로, 이름 칸만 "최근 판매 없음"으로 보임).</summary>
    private async Task LoadProductNamesAsync()
    {
        try
        {
            // 화면을 열 때라 비상 창은 띄우지 않는다 : 서버(개발 모드는 db 폴더 파일)에서 조용히 읽고, 못 읽으면 이름 칸만 비움
            var (products, _) = await ReadProductsAsync(_host.CreateDefaultOptions());
            _productNames = products.ToDictionary(p => p.Id, p => p.Name);
            if (!IsDisposed) Fill(Math.Max(0, Selected));
        }
        catch (Exception ex) { _host.Log.Warn($"발주서 품목 : 판매박사 상품 이름 읽기 실패 {ex.Message}"); }
    }

    private Task<(IReadOnlyList<PanProduct> Products, PanSampleStore? Sample)> ReadProductsAsync(PanmaeDbOptions options)
    {
        var today = DateOnly.FromDateTime(DateTime.Today);
        return Task.Run(() => new PanmaeItemReader(options, _host.Log).ReadProducts(today));
    }

    private void Build()
    {
        // [왼쪽 : 품목 표(제목·저장 표시 → 도구줄 → 표) | 오른쪽 : 추가·제안 버튼 + 한 매장 칸 미리 보기] (UI 정리안 2026-12-11)
        var t = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, Margin = new Padding(0) };
        t.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        t.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        t.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 320));

        AppStyle.StyleGrid(_grid);
        _grid.AllowUserToAddRows = false;
        _grid.AllowUserToDeleteRows = false;
        _grid.AllowUserToResizeRows = false;
        _grid.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
        _grid.MultiSelect = false;
        _grid.EditMode = DataGridViewEditMode.EditOnF2;
        _grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "순서", Width = 70, ReadOnly = true, SortMode = DataGridViewColumnSortMode.NotSortable, DefaultCellStyle = { Alignment = DataGridViewContentAlignment.MiddleCenter } });
        _grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "발주서에 찍히는 이름", Width = 240, SortMode = DataGridViewColumnSortMode.NotSortable, MaxInputLength = 20, DefaultCellStyle = { BackColor = AppStyle.MemoYellow, Font = AppStyle.Font(10.5f, true) } });
        _grid.Columns.Add(new DataGridViewCheckBoxColumn { HeaderText = "발주서에 넣기", Width = 130, SortMode = DataGridViewColumnSortMode.NotSortable });
        _grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "판매박사 품목", ReadOnly = true, AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill, SortMode = DataGridViewColumnSortMode.NotSortable });
        _grid.Columns[ColUse].HeaderCell.Style.Alignment = DataGridViewContentAlignment.MiddleCenter;
        _grid.CellDoubleClick += (_, e) => { if (e.RowIndex >= 0 && e.ColumnIndex == ColName) _grid.BeginEdit(true); };
        _grid.CurrentCellDirtyStateChanged += (_, _) =>
        {
            if (_grid.IsCurrentCellDirty && _grid.CurrentCell is DataGridViewCheckBoxCell) _grid.CommitEdit(DataGridViewDataErrorContexts.Commit);
        };
        _grid.CellValueChanged += OnCellChanged;
        _grid.CellPainting += PaintSwitch;

        var titleRow = new TableLayoutPanel { Dock = DockStyle.Top, Height = 34, ColumnCount = 2, RowCount = 1, Margin = new Padding(0) };
        titleRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        titleRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        titleRow.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        _count.Dock = DockStyle.Fill;
        titleRow.Controls.Add(_count, 0, 0);
        _saved.Anchor = AnchorStyles.Right; _saved.Margin = new Padding(8, 0, 0, 0); _saved.Font = AppStyle.Font(9.5f, true);
        titleRow.Controls.Add(_saved, 1, 0);
        var hint = new Label
        {
            Text = "모든 코스의 발주서에 같은 품목이 이 순서대로 찍혀요 · '발주서에 넣기'를 끄면 빠져요 · 이름 칸을 두 번 누르면 고칠 수 있어요",
            Dock = DockStyle.Top, Height = 48, Font = AppStyle.Font(10f), ForeColor = AppStyle.TextSecondary,   // 좁으면 두 줄로 (UI 점검 2026-12-15)
        };

        var toolbar = new FlowLayoutPanel
        {
            Dock = DockStyle.Top, Height = 52, FlowDirection = FlowDirection.LeftToRight, WrapContents = false,
            Padding = new Padding(10, 8, 0, 0), Margin = new Padding(0), BackColor = Color.FromArgb(0xF7, 0xF8, 0xF9),
        };
        toolbar.Controls.Add(new Label { Text = "고른 품목 :", AutoSize = true, Font = AppStyle.Font(9.5f), ForeColor = AppStyle.TextSecondary, Margin = new Padding(0, 9, 6, 0) });
        void Tool(string text, Action act, bool danger = false)
        {
            var b = AppStyle.SecondaryButton(text);
            b.Height = 36; AppStyle.FitWidth(b, 40, 64); b.Margin = new Padding(0, 0, 6, 0);
            if (danger) b.ForeColor = AppStyle.CheckRedText;
            b.Click += (_, _) => Ui.RunSafe(this, _host.Log, $"품목 {text.Trim()}", act);
            toolbar.Controls.Add(b);
        }
        Tool("▲ 위로", () => MoveItem(-1));
        Tool("▼ 아래로", () => MoveItem(+1));
        Tool("품목 지우기", RemoveItem, danger: true);

        var card = new Card { Dock = DockStyle.Fill, Padding = new Padding(16, 10, 8, 8), Margin = new Padding(0, 0, 16, 0) };
        _grid.Dock = DockStyle.Fill;
        card.Controls.Add(_grid);
        card.Controls.Add(new Panel { Dock = DockStyle.Top, Height = 6 });
        card.Controls.Add(toolbar);
        card.Controls.Add(hint);
        card.Controls.Add(titleRow);
        t.Controls.Add(card, 0, 0);

        // 오른쪽
        var side = new Card { Dock = DockStyle.Top, Padding = new Padding(22, 18, 22, 14), Margin = new Padding(0) };
        var flow = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, Margin = new Padding(0) };
        int inner = 320 - 44;
        var add = AppStyle.PineButton("＋  품목 추가");
        add.Width = inner; add.Height = 46; add.Margin = new Padding(0, 0, 0, 10);
        add.Click += (_, _) => Ui.RunSafe(this, _host.Log, "품목 추가", AddItem);
        var suggest = AppStyle.SecondaryButton("판매박사 상품으로 만들기");
        suggest.Width = inner; suggest.Height = 42; suggest.Margin = new Padding(0, 0, 0, 12);
        suggest.Click += async (_, _) => await SuggestAsync(suggest);
        flow.Controls.Add(add);
        flow.Controls.Add(suggest);
        flow.Controls.Add(new Label
        {
            Text = "판매박사 상품 중 최근 8주에 팔렸거나 품목코드(바코드)가 있는 상품으로 만들어요. 많이 팔린 순서이고, 안 팔린 상품은 '발주서에 넣기'가 꺼져 있어요.\n예 : 야채/과일_10(방울토마토) → 방울토마토\n\n" +
                   "품목이 16개보다 적으면 남는 줄은 빈 칸으로 찍혀 손으로 적을 수 있어요.",
            AutoSize = true, MaximumSize = new Size(inner, 0), Font = AppStyle.Font(9.5f), ForeColor = AppStyle.TextSecondary, Margin = new Padding(0),
        });
        side.Controls.Add(flow);
        // 카드 높이는 안의 내용에 맞춘다(설명 글이 잘리지 않게, UI 점검 2026-12-15). 글꼴이 픽셀 고정이라 한 번 재면 됨
        side.Height = side.Padding.Vertical + 8 + flow.Controls.Cast<Control>().Sum(c => (c is Label ? c.PreferredSize.Height : c.Height) + c.Margin.Vertical);
        var sideHost = new Panel { Dock = DockStyle.Fill, Margin = new Padding(0) };
        sideHost.Controls.Add(side);
        t.Controls.Add(sideHost, 1, 0);

        Controls.Add(t);
    }

    /// <summary>'쓰기' 칸을 켜기/끄기 스위치 모양으로 그린다(누르면 체크 상자처럼 바뀜).</summary>
    private void PaintSwitch(object? sender, DataGridViewCellPaintingEventArgs e)
    {
        if (e.ColumnIndex != ColUse || e.RowIndex < 0 || e.Graphics is null) return;
        e.PaintBackground(e.CellBounds, true);
        bool on = e.Value is true;
        var g = e.Graphics;
        var old = g.SmoothingMode;
        g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        int w = 44, h = 24;
        var r = new Rectangle(e.CellBounds.X + (e.CellBounds.Width - w) / 2, e.CellBounds.Y + (e.CellBounds.Height - h) / 2, w, h);
        using (var path = AppStyle.RoundedPath(r, h / 2))
        using (var b = new SolidBrush(on ? AppStyle.Pine : Color.FromArgb(0xC9, 0xCE, 0xD6)))
            g.FillPath(b, path);
        var knob = new Rectangle(on ? r.Right - h + 3 : r.X + 3, r.Y + 3, h - 6, h - 6);
        g.FillEllipse(Brushes.White, knob);
        g.SmoothingMode = old;
        e.Handled = true;
    }

    private void Fill(int select)
    {
        _filling = true;
        try
        {
            var panNames = _catalog.Source.Items.ToDictionary(i => i.Id, i => i.Name);
            foreach (var (id, name) in _productNames) panNames[id] = name;   // 상품 목록 이름 우선
            _grid.Rows.Clear();
            for (int i = 0; i < _items.Count; i++)
            {
                var it = _items[i];
                var pan = it.PanItemId is { } id ? panNames.GetValueOrDefault(id, $"(최근 판매 없음 {id})") : "";
                int r = _grid.Rows.Add(i + 1, it.Name, it.InUse, pan);
                if (!it.InUse) _grid.Rows[r].DefaultCellStyle.ForeColor = AppStyle.GrayText;
            }
            int used = _items.Count(i => i.InUse);
            _count.Text = _items.Count == 0 ? "발주서 품목이 아직 없어요 — 오른쪽 [판매박사 상품으로 만들기]를 눌러 보세요" : $"발주서 품목 {used}개 (전체 {_items.Count}개)";
            if (_grid.Rows.Count > 0)
            {
                int idx = Math.Clamp(select, 0, _grid.Rows.Count - 1);
                _grid.ClearSelection();
                _grid.Rows[idx].Selected = true;
                _grid.CurrentCell = _grid.Rows[idx].Cells[0];
            }
        }
        finally { _filling = false; }
    }

    private void Save(string what, int select)
    {
        _repo.SaveItems(_items);
        _items = _repo.GetItems().ToList();   // 빈 이름은 저장되지 않으므로 다시 읽는다
        _host.Log.Info($"발주서 품목 저장 ({what}): {string.Join(", ", _items.Select(i => i.InUse ? i.Name : $"({i.Name})"))}");
        Fill(select);
        _saved.Text = $"✓ {what} 저장됨 ({DateTime.Now:HH:mm:ss})";
    }

    private int Selected => _grid.CurrentRow?.Index ?? -1;

    private void OnCellChanged(object? sender, DataGridViewCellEventArgs e)
    {
        if (_filling || e.RowIndex < 0 || e.RowIndex >= _items.Count) return;
        var row = _grid.Rows[e.RowIndex];
        var it = _items[e.RowIndex];
        if (e.ColumnIndex == ColName)
        {
            var name = (row.Cells[ColName].Value as string)?.Trim() ?? "";
            if (name.Length == 0)
            {
                Ui.Warn(this, "품목 이름을 비울 수 없어요. 필요 없는 품목은 '발주서에 넣기'를 끄거나 [품목 지우기]를 눌러 주세요.");
                BeginInvoke(() => Fill(e.RowIndex));
                return;
            }
            _items[e.RowIndex] = it with { Name = name };
            BeginInvoke(() => Ui.RunSafe(this, _host.Log, "품목 이름 고치기", () => Save("품목 이름", e.RowIndex)));
        }
        else if (e.ColumnIndex == ColUse)
        {
            _items[e.RowIndex] = it with { InUse = row.Cells[ColUse].Value is true };
            BeginInvoke(() => Ui.RunSafe(this, _host.Log, "품목 발주서에 넣기 바꾸기", () => Save("발주서에 넣기", e.RowIndex)));
        }
    }

    private void AddItem()
    {
        int at = Selected < 0 ? _items.Count : Selected + 1;
        _items.Insert(at, new OrderItem("새 품목", true, null));
        Save("품목 추가", at);
        _grid.CurrentCell = _grid.Rows[at].Cells[ColName];
        _grid.BeginEdit(true);
    }

    private void MoveItem(int delta)
    {
        int i = Selected, j = i + delta;
        if (i < 0 || j < 0 || j >= _items.Count) return;
        (_items[i], _items[j]) = (_items[j], _items[i]);
        Save("순서", j);
    }

    private void RemoveItem()
    {
        int i = Selected;
        if (i < 0) return;
        if (!Ui.Confirm(this, $"‘{_items[i].Name}’ 품목을 지울까요?\n(잠깐 빼려면 지우지 말고 '발주서에 넣기'만 끄면 돼요)")) return;
        _items.RemoveAt(i);
        Save("품목 지우기", i);
    }

    private async Task SuggestAsync(Control button)
    {
        button.Enabled = false;
        UseWaitCursor = true;
        try
        {
            var options = await PanmaeGate.AcquireAsync(_host, this, "발주서 품목을 판매박사 상품으로 만들기");
            if (options is null) return;
            var (products, _) = await ReadProductsAsync(options);
            _productNames = products.ToDictionary(p => p.Id, p => p.Name);
            UseWaitCursor = false;
            Ui.RunSafe(this, _host.Log, "품목 판매박사 상품으로 만들기", () => Suggest(products));
        }
        catch (Exception ex)
        {
            _host.Log.Error("발주서 품목 : 판매박사 상품 읽기", ex);
            Ui.Error(this, "판매박사 상품을 읽지 못했어요.\n잠시 뒤 다시 해 보세요. 계속되면 개발자에게 알려 주세요 (문제 기록에 남겨 두었어요).");
        }
        finally
        {
            UseWaitCursor = false;
            button.Enabled = true;
        }
    }

    private void Suggest(IReadOnlyList<PanProduct> products)
    {
        var suggested = CourseSuggester.SuggestItemsFromProducts(products);
        if (suggested.Count == 0)
        {
            Ui.Warn(this, "판매박사 상품 중 최근 8주에 팔렸거나 품목코드(바코드)가 있는 상품을 찾지 못했어요.");
            return;
        }
        int on = suggested.Count(i => i.InUse);
        var list = string.Join(", ", suggested.Select(i => i.InUse ? i.Name : $"{i.Name}(안 씀)"));
        var msg = $"판매박사 상품으로 품목 {suggested.Count}개를 만들었어요 (발주서에 넣기 켬 {on}개, 최근 많이 팔린 순서).\n\n{list}\n\n";
        msg += _items.Count > 0 ? "지금 품목 목록은 지워지고 이것으로 바뀌어요. 바꿀까요?" : "이대로 저장할까요? 저장한 뒤 이름·순서·발주서에 넣기를 고칠 수 있어요.";
        if (!Ui.Confirm(this, msg)) return;
        _items = suggested.ToList();
        Save("품목", 0);
    }
}
