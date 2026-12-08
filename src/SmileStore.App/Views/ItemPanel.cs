using SmileStore.Core.Course;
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
    }

    private void Build()
    {
        var t = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 2, Margin = new Padding(0), Padding = new Padding(0, 8, 0, 0) };
        t.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        t.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        t.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 760));
        t.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 260));

        var hint = new Label
        {
            Text = "모든 코스의 발주서에 같은 품목이 이 순서대로 찍혀요. '쓰기'를 끄면 발주서에서 빠져요.\n" +
                   "품목이 16개보다 적으면 남는 줄은 빈 칸으로 찍혀 손으로 적을 수 있어요. 이름 칸을 두 번 누르면 고칠 수 있어요.",
            AutoSize = true, Font = AppStyle.Font(10f), ForeColor = AppStyle.TextSecondary, Margin = new Padding(0, 0, 0, 10),
        };
        t.Controls.Add(hint, 0, 0);
        t.SetColumnSpan(hint, 2);

        AppStyle.StyleGrid(_grid);
        _grid.AllowUserToAddRows = false;
        _grid.AllowUserToDeleteRows = false;
        _grid.AllowUserToResizeRows = false;
        _grid.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
        _grid.MultiSelect = false;
        _grid.EditMode = DataGridViewEditMode.EditOnF2;
        _grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "순서", Width = 70, ReadOnly = true, SortMode = DataGridViewColumnSortMode.NotSortable, DefaultCellStyle = { Alignment = DataGridViewContentAlignment.MiddleCenter } });
        _grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "발주서 품목 이름", Width = 240, SortMode = DataGridViewColumnSortMode.NotSortable, MaxInputLength = 20, DefaultCellStyle = { BackColor = AppStyle.MemoYellow } });
        _grid.Columns.Add(new DataGridViewCheckBoxColumn { HeaderText = "쓰기", Width = 70, SortMode = DataGridViewColumnSortMode.NotSortable });
        _grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "판매박사 품목", ReadOnly = true, AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill, SortMode = DataGridViewColumnSortMode.NotSortable });
        _grid.CellDoubleClick += (_, e) => { if (e.RowIndex >= 0 && e.ColumnIndex == ColName) _grid.BeginEdit(true); };
        _grid.CurrentCellDirtyStateChanged += (_, _) =>
        {
            if (_grid.IsCurrentCellDirty && _grid.CurrentCell is DataGridViewCheckBoxCell) _grid.CommitEdit(DataGridViewDataErrorContexts.Commit);
        };
        _grid.CellValueChanged += OnCellChanged;
        var card = new Card { Dock = DockStyle.Fill, Padding = new Padding(16, 10, 8, 8), Margin = new Padding(0) };
        _grid.Dock = DockStyle.Fill;
        card.Controls.Add(_grid);
        card.Controls.Add(_count);
        t.Controls.Add(card, 0, 1);

        var buttons = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, Padding = new Padding(16, 44, 0, 0), Margin = new Padding(0) };
        void Btn(string text, Action act, bool pine = false)
        {
            var b = pine ? AppStyle.PineButton(text) : AppStyle.SecondaryButton(text);
            b.Width = 230; b.Height = 40; b.Margin = new Padding(0, 0, 0, 8);
            b.Click += (_, _) => Ui.RunSafe(this, _host.Log, $"품목 {text.Trim()}", act);
            buttons.Controls.Add(b);
        }
        Btn("＋  품목 추가", AddItem, pine: true);
        Btn("▲  위로", () => MoveItem(-1));
        Btn("▼  아래로", () => MoveItem(+1));
        Btn("품목 지우기", RemoveItem);
        buttons.Controls.Add(new Label { Height = 16, Width = 10 });
        Btn("최근 판매 품목으로 만들기", Suggest);
        buttons.Controls.Add(_saved);
        t.Controls.Add(buttons, 1, 1);

        Controls.Add(t);
    }

    private void Fill(int select)
    {
        _filling = true;
        try
        {
            var panNames = _catalog.Source.Items.ToDictionary(i => i.Id, i => i.Name);
            _grid.Rows.Clear();
            for (int i = 0; i < _items.Count; i++)
            {
                var it = _items[i];
                var pan = it.PanItemId is { } id ? panNames.GetValueOrDefault(id, $"(최근 판매 없음 {id})") : "";
                int r = _grid.Rows.Add(i + 1, it.Name, it.InUse, pan);
                if (!it.InUse) _grid.Rows[r].DefaultCellStyle.ForeColor = AppStyle.GrayText;
            }
            int used = _items.Count(i => i.InUse);
            _count.Text = _items.Count == 0 ? "발주서 품목이 아직 없어요 — 오른쪽 [최근 판매 품목으로 만들기]를 눌러 보세요" : $"발주서 품목 {used}개 (전체 {_items.Count}개)";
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
                Ui.Warn(this, "품목 이름을 비울 수 없어요. 필요 없는 품목은 '쓰기'를 끄거나 [품목 지우기]를 눌러 주세요.");
                BeginInvoke(() => Fill(e.RowIndex));
                return;
            }
            _items[e.RowIndex] = it with { Name = name };
            BeginInvoke(() => Ui.RunSafe(this, _host.Log, "품목 이름 고치기", () => Save("품목 이름", e.RowIndex)));
        }
        else if (e.ColumnIndex == ColUse)
        {
            _items[e.RowIndex] = it with { InUse = row.Cells[ColUse].Value is true };
            BeginInvoke(() => Ui.RunSafe(this, _host.Log, "품목 쓰기 바꾸기", () => Save("쓰기", e.RowIndex)));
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
        if (!Ui.Confirm(this, $"‘{_items[i].Name}’ 품목을 지울까요?\n(잠깐 빼려면 지우지 말고 '쓰기'만 끄면 돼요)")) return;
        _items.RemoveAt(i);
        Save("품목 지우기", i);
    }

    private void Suggest()
    {
        var suggested = CourseSuggester.SuggestItems(_catalog.Source.Items);
        if (suggested.Count == 0)
        {
            Ui.Warn(this, "최근 8주 판매박사 전표에서 판매 품목을 찾지 못했어요.");
            return;
        }
        var list = string.Join(", ", suggested.Select(i => i.InUse ? i.Name : $"{i.Name}(안 씀)"));
        var msg = $"최근 8주 많이 팔린 순서로 품목 {suggested.Count}개를 만들었어요.\n\n{list}\n\n";
        msg += _items.Count > 0 ? "지금 품목 목록은 지워지고 이것으로 바뀌어요. 바꿀까요?" : "이대로 저장할까요? 저장한 뒤 이름과 순서를 고칠 수 있어요.";
        if (!Ui.Confirm(this, msg)) return;
        _items = suggested.ToList();
        Save("품목", 0);
    }
}
