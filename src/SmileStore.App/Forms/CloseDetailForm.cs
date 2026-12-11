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
/// </summary>
internal sealed class CloseDetailForm : Form
{
    private readonly AppHost _host;
    private readonly ReconcileRow _row;
    private CloseDetailView? _view;
    private bool _showSame;

    private readonly Label _when = new() { AutoSize = true, Font = AppStyle.Font(11f), ForeColor = AppStyle.TextSecondary, Margin = new Padding(0, 2, 0, 0) };
    private readonly Label _panAmt = BigNumber();
    private readonly Label _sevAmt = BigNumber();
    private readonly Label _diffAmt = BigNumber();
    private readonly Label _verdict = new() { AutoSize = true, Font = AppStyle.Font(13f, true), Margin = new Padding(0, 6, 0, 0) };
    private readonly LinkLabel _sameToggle = new() { AutoSize = true, Font = AppStyle.Font(10.5f), Anchor = AnchorStyles.Right, Margin = new Padding(0, 10, 0, 0) };
    private readonly DataGridView _grid = new();
    private readonly Label _notes = new() { Dock = DockStyle.Fill, Font = AppStyle.Font(10.5f), ForeColor = AppStyle.TextPrimary, BackColor = AppStyle.MemoYellow, Padding = new Padding(10, 6, 10, 6) };
    private readonly TextBox _memo = new() { Dock = DockStyle.Fill, BorderStyle = BorderStyle.FixedSingle, Font = AppStyle.Font(12f), PlaceholderText = "확인메모 (원인/조치) — 적고 닫으면 저장돼요" };
    private readonly Label _fetched = new() { AutoSize = true, Font = AppStyle.Font(9f), ForeColor = AppStyle.Faint, Anchor = AnchorStyles.Left, Margin = new Padding(0, 14, 0, 0) };
    private readonly AntdUI.Button _refresh = AppStyle.SecondaryButton("다시 받기");
    private TableLayoutPanel _root = null!;

    /// <summary>창을 닫을 때의 확인메모.</summary>
    public string Memo => _memo.Text.Trim();

    public CloseDetailForm(AppHost host, ReconcileRow row)
    {
        _host = host;
        _row = row;
        Text = Ui.Title + " - 일정산 상세";
        if (AppStyle.AppIcon is { } icon) Icon = icon;
        StartPosition = FormStartPosition.CenterParent;
        MinimizeBox = false;
        BackColor = Color.White;
        Font = AppStyle.Body();
        ClientSize = new Size(860, 660);
        MinimumSize = new Size(720, 520);
        Padding = new Padding(28, 20, 28, 14);

        _root = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 7 };
        _root.RowStyles.Add(new RowStyle(SizeType.AutoSize));          // 점포 · 구분 · 날짜
        _root.RowStyles.Add(new RowStyle(SizeType.Absolute, 104));     // 금액 3칸
        _root.RowStyles.Add(new RowStyle(SizeType.AutoSize));          // "다른 품목 N개"
        _root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));      // 품목 표
        _root.RowStyles.Add(new RowStyle(SizeType.Absolute, 0));       // 안내 (있을 때만)
        _root.RowStyles.Add(new RowStyle(SizeType.Absolute, 30));      // "확인메모"
        _root.RowStyles.Add(new RowStyle(SizeType.Absolute, 40));      // 메모 칸

        var head = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false, Margin = new Padding(0, 0, 0, 12) };
        head.Controls.Add(new Label
        {
            Text = $"{row.StoreName} · {row.Kind}", AutoSize = true, Font = AppStyle.Font(18f, true), ForeColor = AppStyle.TextPrimary, Margin = new Padding(0),
        });
        head.Controls.Add(_when);
        _root.Controls.Add(head, 0, 0);

        var cards = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 3, RowCount = 1, Margin = new Padding(0, 0, 0, 10) };
        for (int i = 0; i < 3; i++) cards.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 33.3f));
        cards.Controls.Add(Card("판매박사", _panAmt), 0, 0);
        cards.Controls.Add(Card("세븐", _sevAmt), 1, 0);
        cards.Controls.Add(Card("차이 (세븐 − 판매박사)", _diffAmt), 2, 0);
        _root.Controls.Add(cards, 0, 1);

        var vbar = new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 2, RowCount = 1, Margin = new Padding(0, 0, 0, 6) };
        vbar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        vbar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        vbar.Controls.Add(_verdict, 0, 0);
        _sameToggle.LinkClicked += (_, _) => { _showSame = !_showSame; if (_view is not null) ShowView(_view); };
        vbar.Controls.Add(_sameToggle, 1, 0);
        _root.Controls.Add(vbar, 0, 2);

        BuildGrid();
        _root.Controls.Add(_grid, 0, 3);
        _root.Controls.Add(_notes, 0, 4);
        _root.Controls.Add(new Label { Text = "확인메모", Dock = DockStyle.Fill, Font = AppStyle.Font(11f, true), ForeColor = AppStyle.TextPrimary, TextAlign = ContentAlignment.BottomLeft }, 0, 5);
        _memo.Text = row.Memo;
        _root.Controls.Add(_memo, 0, 6);

        var bar = new TableLayoutPanel { Dock = DockStyle.Bottom, Height = 58, ColumnCount = 3, RowCount = 1, Padding = new Padding(0, 10, 0, 0) };
        bar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        bar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        bar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        var close = AppStyle.PineButton("닫기"); close.Width = 120; close.Height = 44; close.DialogResult = DialogResult.OK; close.Margin = new Padding(8, 0, 0, 0);
        _refresh.Height = 44; AppStyle.FitWidth(_refresh, 36);
        _refresh.Click += async (_, _) => await RefreshAsync();
        bar.Controls.Add(_fetched, 0, 0);
        bar.Controls.Add(_refresh, 1, 0);
        bar.Controls.Add(close, 2, 0);
        AcceptButton = close;
        CancelButton = close;

        Controls.Add(_root);
        Controls.Add(bar);
        ShowView(LoadDetail());
        Shown += (_, _) => { _grid.ClearSelection(); _memo.Focus(); };
    }

    private static Label BigNumber() => new()
    {
        Dock = DockStyle.Fill, Font = AppStyle.Font(19f, true), ForeColor = AppStyle.TextPrimary, TextAlign = ContentAlignment.MiddleLeft,
    };

    private static Control Card(string title, Label number)
    {
        var p = new Panel { Dock = DockStyle.Fill, BackColor = Color.FromArgb(0xF6, 0xF7, 0xF9), Padding = new Padding(16, 10, 12, 8), Margin = new Padding(0, 0, 10, 0) };
        number.BackColor = p.BackColor;
        p.Controls.Add(number);
        p.Controls.Add(new Label { Text = title, Dock = DockStyle.Top, Height = 24, Font = AppStyle.Font(10f), ForeColor = AppStyle.TextSecondary, BackColor = p.BackColor });
        return p;
    }

    private void BuildGrid()
    {
        AppStyle.StyleGrid(_grid);
        _grid.Dock = DockStyle.Fill;
        _grid.ReadOnly = true;
        _grid.AllowUserToAddRows = false;
        _grid.AllowUserToDeleteRows = false;
        _grid.AllowUserToResizeRows = false;
        _grid.RowHeadersVisible = false;
        _grid.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
        _grid.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill;
        _grid.DefaultCellStyle.Font = AppStyle.Font(12f);
        _grid.DefaultCellStyle.SelectionBackColor = Color.FromArgb(0xEE, 0xF2, 0xF6);
        _grid.DefaultCellStyle.SelectionForeColor = AppStyle.TextPrimary;
        _grid.RowTemplate.Height = 40;
        _grid.ColumnHeadersHeight = 36;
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

    private CloseDetailView LoadDetail()
    {
        var repo = new CloseDetailRepository(_host.Db);
        var pan = _row.PanDate is { } p ? repo.GetPan(_row.StoreCode, _row.Kind, p) : null;
        var sevDate = _row.SevDate ?? _row.PanDate;
        var sev = sevDate is { } s ? repo.GetSev(_row.StoreCode, s) : null;
        var barcodes = new ProductBarcodeRepository(_host.Db).GetAll().ToDictionary(kv => kv.Key, kv => kv.Value.Barcode);
        return CloseDetailBuilder.Build(_row, pan, sev, barcodes);
    }

    private static string Won(decimal? v) => v is { } d ? d.ToString("#,0") + "원" : "-";
    private static string Qty(decimal? v) => v is { } d ? d.ToString("#,0.##") + "개" : "-";
    private static string SignedWon(decimal v) => (v > 0 ? "+" : "") + v.ToString("#,0") + "원";
    private static string ShortName(string n) => n.StartsWith("스마일)") ? n["스마일)".Length..] : n;

    private void ShowView(CloseDetailView v)
    {
        _view = v;
        bool sevOk = v.Sev is { Ok: true };
        string D(DateOnly? d) => d is { } x ? $"{x.Month}월 {x.Day}일" : "없음";
        _when.Text = $"출고 {D(v.PanDate)}  →  세븐 입고 {D(_row.SevDate)}" +
                     (_row.Kind == TradeKind.반품 ? "      (반품 수량·금액은 + 로 보여 줘요)" : "");

        // 금액 3칸 : 결과 표와 같은 값(반품은 + 로)
        decimal? pan = _row.PanAmount is { } pa ? Math.Abs(pa) : null, sev = _row.SevAmount is { } sa ? Math.Abs(sa) : null;
        _panAmt.Text = Won(pan);
        _sevAmt.Text = Won(sev);
        var diff = (sev ?? 0) - (pan ?? 0);
        _diffAmt.Text = diff == 0 ? "0원" : SignedWon(diff);
        _diffAmt.ForeColor = diff == 0 ? AppStyle.OkGreenText : AppStyle.CheckRedText;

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
        var notes = v.Notes.Where(n => !n.StartsWith("세븐 입고 이력이 없는 건이라")).Take(2).ToList();
        _notes.Text = string.Join("\n", notes);
        _root.RowStyles[4].Height = notes.Count == 0 ? 0 : 16 + 22 * notes.Count;
        _notes.Margin = new Padding(0, notes.Count == 0 ? 0 : 8, 0, 0);

        string At(DateTime? t) => t is { } x ? x.ToString("M/d HH:mm") : "없음";
        _fetched.Text = $"받은 자료 : 판매박사 {At(v.Pan?.FetchedAt)} · 세븐 {At(v.Sev?.FetchedAt)}";
    }

    /// <summary>참고 칸 : 판매박사 상품 이름이 다를 때·바코드 미등록·조정·반품·전표 여러 장.</summary>
    private static string NoteOf(CloseDetailLine l)
    {
        var parts = new List<string>();
        if (l.PanNames.Length > 0 && !l.PanNames.Replace(" ", "").StartsWith(ShortName(l.Name).Replace(" ", ""))) parts.Add($"판매박사 : {l.PanNames}");
        if (l.Note.Length > 0) parts.Add(l.Note);
        return string.Join(" · ", parts);
    }

    /// <summary>지금 자료로 다시 받는다 : 판매박사는 이 PC DB, 세븐은 포탈 조회만(로그인 30초쯤).</summary>
    private async Task RefreshAsync()
    {
        var old = _refresh.Text;
        _refresh.Enabled = false;
        try
        {
            var repo = new CloseDetailRepository(_host.Db);
            var row = _row;
            _host.Log.Info($"일정산 상세 다시 받기: {row.StoreName}({row.StoreCode}) {row.Kind} 출고 {row.PanDate:yyyy-MM-dd} 입고 {row.SevDate:yyyy-MM-dd}");
            var progress = new Progress<string>(s => _refresh.Text = s);
            var (pan, wants) = CloseDetailBuilder.Targets([row with { Status = ReconcileStatus.금액다름 }]);
            await Task.Run(async () =>
            {
                ((IProgress<string>)progress).Report("판매박사 읽는 중...");
                repo.SavePan(new PanmaeItemReader(_host.CreatePanmaeOptions(), _host.Log).ReadStoreDays(pan), DateTime.Now);
                if (wants.Count == 0) return;
                await using var client = await PortalWarhClient.OpenAsync(_host.Settings, _host.Log,
                    new Progress<string>(s => ((IProgress<string>)progress).Report(s + "...")));
                var today = DateOnly.FromDateTime(DateTime.Today);
                var got = new List<SevDayItems>();
                foreach (var (code, name, date) in wants)
                {
                    var list = await client.Api.RetrieveAsync(WarhQuery.ForDate(code, name, date, today));
                    got.Add(new SevDayItems(code, date, true, "", DateTime.Now, list.Items));
                }
                repo.SaveSev(got);
            });
            ShowView(LoadDetail());
        }
        catch (Exception ex) when (ex is SevenDataException or PanmaeReadException)
        {
            _host.Log.Warn($"일정산 상세 다시 받기 실패: {ex.Message.Replace('\n', ' ')}");
            Ui.Warn(this, ex.Message);
        }
        catch (Exception ex)
        {
            _host.Log.Error("일정산 상세 다시 받기", ex);
            Ui.Error(this, $"자료를 다시 받지 못했습니다.\n\n{ex.Message}\n\n문제가 계속되면 개발자에게 logs 폴더의 기록을 전달해 주세요.");
        }
        finally
        {
            _refresh.Text = old;
            _refresh.Enabled = true;
        }
    }
}
