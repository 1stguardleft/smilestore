namespace SmileStore.App.Controls;

/// <summary>
/// 표 한 줄 (AntTable). 값은 열 순서대로, 화면에서 쓸 원래 자료는 <see cref="Tag"/>.
/// 줄 전체 색·굵기는 Fore/Back/Bold, 칸 하나만 다르게 하려면 <see cref="Cell"/>.
/// </summary>
internal sealed class GridRow
{
    internal GridRow(object?[] values) => Values = values;

    public object?[] Values { get; }
    public object? Tag { get; set; }
    public Color? Fore { get; set; }
    public Color? Back { get; set; }
    public bool Bold { get; set; }

    /// <summary>마우스를 줄에 올리면 보일 풍선 글(없으면 null).</summary>
    public string? Tip { get; set; }

    private Dictionary<int, GridCellStyle>? _cells;

    /// <summary>칸 하나의 글자색·바탕·굵기.</summary>
    public GridCellStyle Cell(int column)
    {
        _cells ??= new();
        if (!_cells.TryGetValue(column, out var s)) _cells[column] = s = new GridCellStyle();
        return s;
    }

    internal GridCellStyle? CellOrNull(int column) => _cells is not null && _cells.TryGetValue(column, out var s) ? s : null;

    public object? this[int column]
    {
        get => Values[column];
        set => Values[column] = value;
    }

    public string Text(int column) => Values[column]?.ToString() ?? "";
}

internal sealed class GridCellStyle
{
    public Color? Fore { get; set; }
    public Color? Back { get; set; }
    public bool? Bold { get; set; }
    public Font? Font { get; set; }
}

/// <summary>
/// 앱 공통 AntdUI 표 (2026-12-17 사용자 요청 : 모든 표를 AntdUI 표로, 웹 화면·발주서 수량 입력 칸은 제외).
/// 예전 DataGridView처럼 열을 더하고(<see cref="AddColumn"/>) 줄을 더한 뒤(<see cref="AddRow"/>) <see cref="Bind"/>로 그린다.
/// 열 너비는 비율(weight)로 주면 보이는 열끼리 % 로 나눈다. 글꼴·색은 다른 화면(AppStyle)과 같게.
/// </summary>
internal class AntTable : AntdUI.Table
{
    private const string RowKey = "__row";
    private readonly List<GridRow> _rows = new();
    private readonly List<(AntdUI.Column Col, float Weight)> _cols = new();
    // 자료는 DataTable로 넘긴다 (AntdUI 2.4.22에서 AntList<AntItem[]>는 줄이 보이지 않음, 2026-12-17 확인)
    private readonly Dictionary<GridRow, System.Data.DataRow> _items = new();
    private System.Data.DataTable? _table;

    public AntTable()
    {
        AntdKit.EnsureTheme();
        Dock = DockStyle.Fill;
        Font = AppStyle.Body();
        ForeColor = AppStyle.TextPrimary;
        BackColor = AppStyle.CardBg;
        ColumnFont = AppStyle.Font(9.5f, true);
        ColumnBack = AppStyle.Subtle;
        ColumnFore = AppStyle.TextSecondary;
        RowHoverBg = Color.FromArgb(0xF6, 0xF8, 0xF7);
        RowSelectedBg = AppStyle.PineSoft;
        RowSelectedFore = AppStyle.TextPrimary;
        BorderColor = AppStyle.Divider;
        FixedHeader = true;
        Radius = 8;
        Gap = 8;
        RowHeight = 34;
        RowHeightHeader = 34;
        AutoSizeColumnsMode = AntdUI.ColumnsMode.Fill;
        EmptyText = "자료가 없어요";
        ShowTip = true;
        LostFocusClearSelection = false;
        SetRowStyle += OnSetRowStyle;
        CheckedChanged += OnChecked;
        CellEndValueEdit += OnEndValueEdit;
        CellButtonClick += (_, e) => { if (RowOf(e.Record) is { } r) ButtonClick?.Invoke(r, ColumnIndexOf(e.Column)); };
        CellClick += (_, e) => { if (e.RowType == AntdUI.RowType.None && RowOf(e.Record) is { } r) RowClick?.Invoke(r, ColumnIndexOf(e.Column)); };
        CellHover += (_, e) =>
        {
            var tip = e.RowType == AntdUI.RowType.None ? RowOf(e.Record)?.Tip : null;
            if (tip == _tipShown) return;
            _tipShown = tip;
            if (string.IsNullOrEmpty(tip)) _tip.Hide(this);
            else _tip.Show(tip, this, PointToClient(Cursor.Position + new Size(0, 12)), 8000);
        };
        MouseLeave += (_, _) => { _tipShown = null; _tip.Hide(this); };
        CellDoubleClick += (_, e) => { if (e.RowType == AntdUI.RowType.None && RowOf(e.Record) is { } r) RowDoubleClick?.Invoke(r, ColumnIndexOf(e.Column)); };
    }

    private readonly AntTip _tip = new();   // AntdUI 풍선 (2026-12-17)

    protected override void Dispose(bool disposing)
    {
        if (disposing) _tip.Dispose();
        base.Dispose(disposing);
    }
    private string? _tipShown;

    /// <summary>줄을 눌렀을 때 (줄, 열 번호). 머리글은 빼고.</summary>
    public event Action<GridRow, int>? RowClick;

    /// <summary>칸 안 버튼(<see cref="AntdUI.CellButton"/>)을 눌렀을 때 (줄, 열 번호).</summary>
    public event Action<GridRow, int>? ButtonClick;

    /// <summary>체크 칸을 바꿔도 되는 줄인지 (줄, 열). false면 바꾼 값을 되돌린다.</summary>
    public Func<GridRow, int, bool>? CanCheck { get; set; }

    /// <summary>줄을 두 번 눌렀을 때 (줄, 열 번호).</summary>
    public event Action<GridRow, int>? RowDoubleClick;

    /// <summary>모든 줄.</summary>
    public IReadOnlyList<GridRow> Rows => _rows;

    /// <summary>모든 열(더한 순서).</summary>
    public IReadOnlyList<AntdUI.Column> Cols => _cols.Select(c => c.Col).ToList();

    /// <summary>보통 글 열을 더한다. weight는 다른 열과의 너비 비율.</summary>
    public AntdUI.Column AddColumn(string title, float weight = 100, AntdUI.ColumnAlign align = AntdUI.ColumnAlign.Left, bool wrap = false)
    {
        var c = new AntdUI.Column("c" + _cols.Count, title, align) { ColAlign = align, LineBreak = wrap, Ellipsis = !wrap };
        _cols.Add((c, weight));
        Columns.Add(c);
        return c;
    }

    /// <summary>체크 칸 열. 값은 bool. 누르면 값이 바뀌고 <see cref="RowChecked"/>가 불린다.</summary>
    public AntdUI.ColumnCheck AddCheckColumn(string title, float weight = 40)
    {
        var c = new AntdUI.ColumnCheck("c" + _cols.Count, title) { Align = AntdUI.ColumnAlign.Center, ColAlign = AntdUI.ColumnAlign.Center };
        _cols.Add((c, weight));
        Columns.Add(c);
        return c;
    }

    /// <summary>열 하나 보이기/숨기기(너비 다시 나눔).</summary>
    public void SetColumnVisible(int column, bool visible)
    {
        if (_cols[column].Col.Visible == visible) return;
        _cols[column].Col.Visible = visible;
        ApplyWidths();
        Invalidate();
    }

    public void SetColumnTitle(int column, string title) { _cols[column].Col.Title = title; Invalidate(); }

    private void ApplyWidths()
    {
        float sum = _cols.Where(c => c.Col.Visible).Sum(c => c.Weight);
        if (sum <= 0) return;
        foreach (var (col, w) in _cols)
            col.Width = (w / sum * 99f).ToString("0.###", System.Globalization.CultureInfo.InvariantCulture) + "%";
    }

    /// <summary>줄을 더한다(아직 그리지 않음, 다 더한 뒤 <see cref="Bind"/>).</summary>
    public GridRow AddRow(params object?[] values)
    {
        var v = new object?[_cols.Count];
        Array.Copy(values, v, Math.Min(values.Length, v.Length));
        var r = new GridRow(v);
        _rows.Add(r);
        return r;
    }

    public void ClearRows() => _rows.Clear();

    /// <summary>더한 줄들로 표를 다시 그린다. 고른 줄은 풀린다.</summary>
    public void Bind()
    {
        ApplyWidths();
        _items.Clear();
        var dt = new System.Data.DataTable();
        for (int i = 0; i < _cols.Count; i++) dt.Columns.Add("c" + i, typeof(object));
        dt.Columns.Add(RowKey, typeof(object));
        foreach (var r in _rows)
        {
            var values = new object?[_cols.Count + 1];
            for (int i = 0; i < _cols.Count; i++) values[i] = CellValue(r, i) ?? "";
            values[^1] = r;
            _items[r] = dt.Rows.Add(values);
        }
        _table = dt;
        DataSource = dt;
    }

    /// <summary>줄 하나의 값·색을 바꾼 뒤 그 줄만 다시 그린다(Bind 없이).</summary>
    public void Refresh(GridRow row)
    {
        if (!_items.TryGetValue(row, out var dr)) return;
        for (int i = 0; i < _cols.Count; i++) dr[i] = CellValue(row, i) ?? "";
        Invalidate();
    }

    private object? CellValue(GridRow r, int i)
    {
        var v = r.Values[i];
        if (_cols[i].Col is AntdUI.ColumnCheck) return v is true;
        if (v is AntdUI.ICell) return v;
        var s = r.CellOrNull(i);
        if (s is null) return v?.ToString() ?? "";
        var t = new AntdUI.CellText(v?.ToString() ?? "");
        if (s.Fore is { } f) t.Fore = f;
        if (s.Back is { } b) t.Back = b;
        if (s.Font is { } font) t.Font = font;
        else if (s.Bold is { } bold) t.Font = bold ? AppStyle.Font(Font.Size * 72f / 96f, true) : Font;
        return t;
    }

    private AntdUI.Table.CellStyleInfo? OnSetRowStyle(object sender, AntdUI.TableSetRowStyleEventArgs e)
    {
        if (RowOf(e.Record) is not { } r || (r.Fore is null && r.Back is null && !r.Bold)) return null;
        return new AntdUI.Table.CellStyleInfo { ForeColor = r.Fore, BackColor = r.Back, FontBold = r.Bold ? true : null };
    }

    /// <summary>체크 칸을 눌렀을 때 (줄, 열, 새 값).</summary>
    public event Action<GridRow, int, bool>? RowChecked;

    private void OnChecked(object sender, AntdUI.TableCheckEventArgs e)
    {
        if (RowOf(e.Record) is not { } r) return;
        int i = ColumnIndexOf(e.Column);
        if (i < 0) return;
        if (CanCheck is { } can && !can(r, i))
        {
            if (_items.TryGetValue(r, out var dr)) dr[i] = r.Values[i] is true;
            Invalidate();
            return;
        }
        r.Values[i] = e.Value;
        RowChecked?.Invoke(r, i, e.Value);
    }

    /// <summary>칸을 고쳤을 때 (줄, 열, 새 글). false를 돌려주면 고친 값을 받지 않는다.</summary>
    public Func<GridRow, int, string, bool>? CellEdited { get; set; }

    private bool OnEndValueEdit(object sender, AntdUI.TableEndValueEditEventArgs e)
    {
        if (RowOf(e.Record) is not { } r) return true;
        int i = ColumnIndexOf(e.Column);
        if (i < 0) return true;
        var text = e.Value?.ToString() ?? "";
        if (CellEdited is { } f && !f(r, i, text)) return false;
        r.Values[i] = text;
        return true;
    }

    public int ColumnIndexOf(AntdUI.Column? column) => column is null ? -1 : _cols.FindIndex(c => ReferenceEquals(c.Col, column));

    /// <summary>표 이벤트의 Record → 줄.</summary>
    public static GridRow? RowOf(object? record) => record switch
    {
        System.Data.DataRow dr when dr.Table.Columns.Contains(RowKey) => dr[RowKey] as GridRow,
        System.Data.DataRowView v when v.Row.Table.Columns.Contains(RowKey) => v.Row[RowKey] as GridRow,
        _ => null,
    };

    /// <summary>고른 줄(없으면 null).</summary>
    public GridRow? SelectedRow
    {
        get
        {
            int i = SelectedIndex;   // 1부터
            return i >= 1 && _table is { } t && i - 1 < t.Rows.Count ? RowOf(t.Rows[i - 1]) : null;
        }
        set
        {
            if (value is null) { SelectedIndex = -1; return; }
            if (_items.TryGetValue(value, out var items)) SetSelected(items, false);
        }
    }

    public void ClearSelection() => SelectedIndex = -1;

    /// <summary>고른 줄들(여러 줄 고르기 MultipleRows일 때), 위에서부터.</summary>
    public IReadOnlyList<GridRow> SelectedRows =>
        _table is { } t ? SelectedIndexs.Where(i => i >= 1 && i - 1 < t.Rows.Count).OrderBy(i => i).Select(i => RowOf(t.Rows[i - 1])).OfType<GridRow>().ToList() : [];

    /// <summary>첫 줄을 고른다(줄이 있으면).</summary>
    public void SelectFirst() { if (_rows.Count > 0) SelectedIndex = 1; }

    /// <summary>그 줄이 보이게 굴린다.</summary>
    public void ScrollTo(GridRow row)
    {
        if (_items.TryGetValue(row, out var items)) ScrollLine(items, false);
    }
}
