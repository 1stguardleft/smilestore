using SmileStore.Core.Address;
using SmileStore.Core.Course;
using SmileStore.Core.Stats;

namespace SmileStore.App.Forms;

/// <summary>
/// 매장 주소 직접 고치기 (requirement 8.2, 2026-12-16 사용자 요청 : 자동으로 안 되는 매장은 손으로).
/// 홈페이지 지점을 이름·주소로 찾아 고르거나, 주소를 직접 적는다. [이 주소로]를 눌러도 판매박사는 아직 안 바뀌고,
/// 매장 주소 화면의 [판매박사에 넣기]에서 한꺼번에 넣는다.
/// </summary>
internal sealed class StoreAddressEditForm : Form
{
    private readonly PanStore _store;
    private readonly IReadOnlyList<SevenBranch> _branches;
    private readonly IReadOnlyList<SevenBranch> _candidates;
    private readonly AntdUI.Input _search = new() { Font = AppStyle.Font(11f), PlaceholderText = "지점 이름이나 주소로 찾기 (예 : 종각, 종로구 관철동)", Radius = 6 };
    private readonly AntdUI.Input _address = new() { Font = AppStyle.Font(12f), PlaceholderText = "넣을 주소 (예 : 서울특별시 종로구 종로 51)", Radius = 6 };
    private readonly Label _check = new() { Dock = DockStyle.Top, Height = 52, Font = AppStyle.Font(10.5f), ForeColor = AppStyle.TextSecondary };
    private readonly DataGridView _grid = new();
    private string? _pickedName;   // 고른 지점 이름 (주소를 그 뒤에 고치면 "직접 입력")
    private string? _pickedAddress;

    /// <summary>[이 주소로] : 넣을 주소. [넣지 않기] : null (Cleared = true).</summary>
    public string? Address { get; private set; }

    /// <summary>주소를 어디서 가져왔는지 (홈페이지 지점 이름 또는 "직접 입력").</summary>
    public string Source { get; private set; } = "";

    /// <summary>[넣지 않기]를 눌렀는지.</summary>
    public bool Cleared { get; private set; }

    /// <param name="current">이 매장에 지금 넣으려고 정해 둔 주소 (없으면 null)</param>
    public StoreAddressEditForm(PanStore store, IReadOnlyList<SevenBranch> branches, IReadOnlyList<SevenBranch> candidates, string? current)
    {
        _store = store;
        _branches = branches;
        _candidates = candidates;

        Text = Ui.Title + " - 매장 주소 고치기";
        if (AppStyle.AppIcon is { } icon) Icon = icon;
        StartPosition = FormStartPosition.CenterParent;
        BackColor = Color.White;
        Font = AppStyle.Body();
        ClientSize = new Size(920, 700);
        MinimizeBox = false;
        Padding = new Padding(20, 14, 20, 14);

        var head = new Label
        {
            Text = store.FullName, Dock = DockStyle.Top, Height = 38, Font = AppStyle.Font(14f, true), ForeColor = AppStyle.TextPrimary,
        };
        var now = new Label
        {
            Text = "판매박사 지금 주소 : " + (store.Address.Length > 0 ? store.Address : "(비어 있음)"),
            Dock = DockStyle.Top, Height = 34, Font = AppStyle.Font(11f), ForeColor = AppStyle.TextSecondary,
        };

        // 1) 홈페이지 지점에서 고르기
        var findTitle = new Label
        {
            Text = branches.Count > 0 ? "① 세븐일레븐 홈페이지 지점에서 고르기 (누르면 아래 주소 칸에 들어가요)"
                                      : "① 세븐일레븐 홈페이지 지점 목록을 받지 못해 고를 수 없어요. 아래에 주소를 직접 적어 주세요.",
            Dock = DockStyle.Top, Height = 34, Font = AppStyle.Font(11f, true), ForeColor = AppStyle.TextPrimary, TextAlign = ContentAlignment.BottomLeft,
        };
        var searchHost = new Panel { Dock = DockStyle.Top, Height = 52, Padding = new Padding(0, 6, 0, 4) };
        _search.Dock = DockStyle.Fill;
        _search.Enabled = branches.Count > 0;
        _search.TextChanged += (_, _) => FillBranches();
        searchHost.Controls.Add(_search);

        AppStyle.StyleGrid(_grid);
        _grid.ReadOnly = true;
        _grid.AllowUserToAddRows = false;
        _grid.AllowUserToResizeRows = false;
        _grid.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
        _grid.MultiSelect = false;
        _grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "홈페이지 지점", Width = 230 });
        _grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "주소", AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill });
        _grid.CellClick += (_, e) => { if (e.RowIndex >= 0) Pick(e.RowIndex); };
        var gridCard = AppStyle.InCard(_grid, new Padding(1, 1, 1, 8));
        gridCard.Dock = DockStyle.Fill;

        // 2) 넣을 주소
        var addrTitle = new Label
        {
            Text = "② 넣을 주소 (고친 뒤 [이 주소로]를 누르세요. 판매박사에는 화면의 [판매박사에 넣기]를 눌러야 들어가요)",
            Dock = DockStyle.Top, Height = 34, Font = AppStyle.Font(11f, true), ForeColor = AppStyle.TextPrimary, TextAlign = ContentAlignment.BottomLeft,
        };
        var addrHost = new Panel { Dock = DockStyle.Top, Height = 54, Padding = new Padding(0, 6, 0, 4) };
        _address.Dock = DockStyle.Fill;
        _address.TextChanged += (_, _) => ShowCheck();
        addrHost.Controls.Add(_address);

        var bar = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 58, FlowDirection = FlowDirection.RightToLeft, Padding = new Padding(0, 10, 0, 0) };
        var cancel = AppStyle.SecondaryButton("취소"); cancel.Width = 100; cancel.Height = 42; cancel.DialogResult = DialogResult.Cancel;
        var ok = AppStyle.PineButton("이 주소로"); ok.Height = 42; AppStyle.FitWidth(ok, 48);
        ok.Click += (_, _) => Done();
        var clear = AppStyle.SecondaryButton("넣지 않기"); clear.Height = 42; AppStyle.FitWidth(clear, 40);
        clear.Click += (_, _) => { Cleared = true; Address = null; DialogResult = DialogResult.OK; Close(); };
        bar.Controls.Add(cancel);
        bar.Controls.Add(ok);
        bar.Controls.Add(clear);
        CancelButton = cancel;

        var bottom = new Panel { Dock = DockStyle.Bottom, Height = 34 + 54 + 52 };
        bottom.Controls.Add(_check);
        bottom.Controls.Add(addrHost);
        bottom.Controls.Add(addrTitle);

        Controls.Add(gridCard);
        Controls.Add(searchHost);
        Controls.Add(findTitle);
        Controls.Add(now);
        Controls.Add(head);
        Controls.Add(bottom);
        Controls.Add(bar);

        // 처음 : 후보가 있으면 후보, 없으면 매장 이름으로 찾아 둠
        _search.Text = candidates.Count > 0 ? "" : store.Name;
        FillBranches();
        _address.Text = current ?? (candidates.Count == 1 ? candidates[0].Address : store.Address);
        if (current is null && candidates.Count == 1) { _pickedName = candidates[0].Name; _pickedAddress = candidates[0].Address; }
        ShowCheck();
        Shown += (_, _) => (branches.Count > 0 ? _search : _address).Focus();
    }

    private void FillBranches()
    {
        var q = _search.Text.Trim();
        var list = q.Length == 0 ? _candidates : StoreAddressMatcher.Search(_branches, q);
        _grid.Rows.Clear();
        foreach (var b in list)
        {
            int r = _grid.Rows.Add(b.Name, b.Address);
            _grid.Rows[r].Tag = b;
        }
        _grid.ClearSelection();
    }

    private void Pick(int row)
    {
        if (_grid.Rows[row].Tag is not SevenBranch b) return;
        _pickedName = b.Name;
        _pickedAddress = b.Address;
        _address.Text = b.Address;
        ShowCheck();
    }

    /// <summary>주소 칸 아래 안내 : 지도 지역, 두 칸 나눔, 너무 긴지.</summary>
    private void ShowCheck()
    {
        var a = _address.Text.Trim();
        if (a.Length == 0) { _check.Text = "주소를 적거나 위에서 지점을 골라 주세요."; _check.ForeColor = AppStyle.TextSecondary; return; }
        if (!StoreAddressMatcher.Fits(a))
        {
            _check.Text = "주소가 너무 길어요. 판매박사 주소 두 칸(한글 약 100자)에 다 들어가지 않아요. 건물 이름 등을 줄여 주세요.";
            _check.ForeColor = AppStyle.Problem;
            return;
        }
        var (a1, a2) = StoreAddressMatcher.Split(a);
        var region = RegionKey.FromAddress(a);
        _check.Text = (region is null
                          ? "⚠ 통계 지도에서 지역을 알 수 없는 주소예요. \"서울특별시 종로구 …\"처럼 시·도와 구·시부터 적어 주세요."
                          : $"통계 지도 지역 : {region}") +
                      (a2.Length > 0 ? $"\n길어서 두 칸으로 나눠 넣어요 : 주소1 \"{a1}\" / 주소2 \"{a2}\"" : "");
        _check.ForeColor = region is null ? AppStyle.Attn : AppStyle.OkGreenText;
    }

    private void Done()
    {
        var a = string.Join(' ', _address.Text.Split(' ', StringSplitOptions.RemoveEmptyEntries));
        if (a.Length == 0) { Ui.Info(this, "넣을 주소를 적거나 지점을 골라 주세요.\n주소를 넣지 않으려면 [넣지 않기]를 누르세요."); return; }
        if (!StoreAddressMatcher.Fits(a)) { Ui.Warn(this, "주소가 너무 길어 판매박사에 다 들어가지 않아요. 줄여 주세요."); return; }
        if (RegionKey.FromAddress(a) is null &&
            !Ui.Confirm(this, "이 주소는 시·도와 구·시로 시작하지 않아 통계 지도에서 \"지역 모름\"이 돼요.\n그래도 이 주소로 할까요?"))
            return;
        Address = a;
        Source = _pickedAddress is not null && Norm(_pickedAddress) == a ? _pickedName ?? "직접 입력" : "직접 입력";
        DialogResult = DialogResult.OK;
        Close();
    }

    private static string Norm(string s) => string.Join(' ', s.Split(' ', StringSplitOptions.RemoveEmptyEntries));
}
