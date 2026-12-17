using System.Drawing.Printing;
using SmileStore.App.Controls;
using SmileStore.App.Printing;
using SmileStore.Core.Course;
using SmileStore.Core.Logging;
using SmileStore.Core.Storage;

namespace SmileStore.App.Forms;

/// <summary>
/// 발주서 인쇄 창 (2026-12-14 : 일반 윈도우 프로그램의 인쇄 화면처럼).
/// 왼쪽 = 프린터 · 매수 · 인쇄할 쪽 · 여백(기본 하나) · Windows 인쇄 창 · [인쇄] [취소], 오른쪽 = 미리 보기(쪽 넘기기 · 확대).
/// 고른 프린터는 인쇄할 때 기억해 다음에도 먼저 고른다.
/// 기사별 보고서(2026-12-17)도 같은 창을 쓴다 : kind = "기사별 보고서", 왼쪽에 기사 고르기(extra)를 넣고 고르면 SetPages로 쪽 수를 바꾼다.
/// </summary>
internal sealed class OrderPrintForm : Form
{
    private readonly PrintDocument _doc;
    private int _pageCount;
    private readonly string _kind;
    private readonly Label _desc = new() { AutoSize = true, MaximumSize = new Size(300, 0), Font = AppStyle.Body(), ForeColor = AppStyle.TextSecondary, Margin = new Padding(0, 0, 0, 22) };
    private readonly SettingsRepository _settings;
    private readonly AppLog _log;
    private readonly List<string> _printers;
    private readonly string _defaultName;
    private bool _syncing; // Windows 인쇄 창 결과를 왼쪽 칸에 옮기는 중(프린터 변경 처리를 다시 하지 않음)

    private readonly AntdUI.Select _printer = ListOnly(AntdKit.Select(292, 10.5f));
    private readonly Label _printerNote = new() { AutoSize = true, MaximumSize = new Size(300, 0), Font = AppStyle.Small(), ForeColor = AppStyle.Faint, Margin = new Padding(0, 4, 0, 0) };
    // 매수·쪽 칸·라디오는 AntdUI (2026-12-17 사용자 요청)
    private readonly AntdUI.InputNumber _copies = new() { Minimum = 1, Maximum = 99, Value = 1, Size = new Size(110, 42), Font = AppStyle.Font(12f), Radius = 8, WaveSize = 0, TextAlign = HorizontalAlignment.Center };
    private readonly AntdUI.Radio _allPages = new() { AutoSize = true, Checked = true, Font = AppStyle.Body() };
    private readonly AntdUI.Radio _somePages = new() { Text = "쪽 지정 :", AutoSize = true, Font = AppStyle.Body() };
    private readonly AntdUI.InputNumber _from = new() { Minimum = 1, Size = new Size(84, 38), Font = AppStyle.Body(), Radius = 8, WaveSize = 0, TextAlign = HorizontalAlignment.Center };
    private readonly AntdUI.InputNumber _to = new() { Minimum = 1, Size = new Size(84, 38), Font = AppStyle.Body(), Radius = 8, WaveSize = 0, TextAlign = HorizontalAlignment.Center };

    // 여백 (2026-12-15 사용자 결정) : '기본 (발주서 양식)' 하나만 있는 고르기 칸. 문서 여백은 늘 발주서 양식(OrderSheetPrinter)
    private readonly AntdUI.Select _marginPick = ListOnly(AntdKit.Select(292, 10.5f));

    /// <summary>글자를 칠 수 없고 목록에서 고르기만 하는 콤보박스 (2026-12-15 사용자 요청).</summary>
    private static AntdUI.Select ListOnly(AntdUI.Select s) { s.List = true; return s; }

    private readonly PrintPreviewControl _preview = new() { Dock = DockStyle.Fill, AutoZoom = true, Rows = 1, Columns = 1, UseAntiAlias = true, BackColor = AppStyle.PageBg };
    private readonly Label _pageLabel = new() { AutoSize = false, Width = 120, Height = 36, TextAlign = ContentAlignment.MiddleCenter, Font = AppStyle.Font(10.5f, true), ForeColor = AppStyle.TextPrimary };
    private readonly AntdUI.Button _prev = AppStyle.SecondaryButton("‹ 이전 쪽");
    private readonly AntdUI.Button _next = AppStyle.SecondaryButton("다음 쪽 ›");
    private readonly AntdUI.Button _zoom = AppStyle.SecondaryButton("크게 보기");

    public OrderPrintForm(PrintDocument doc, int pageCount, int courseCount, SettingsRepository settings, AppLog log,
                          string kind = "발주서", string? description = null, Control? extra = null)
    {
        _kind = kind;
        _doc = doc;
        _pageCount = Math.Max(1, pageCount);
        _settings = settings;
        _log = log;
        _printers = PrinterSettings.InstalledPrinters.Cast<string>().ToList();

        Text = Ui.Title + $" - {kind} 인쇄";
        if (AppStyle.AppIcon is { } icon) Icon = icon;
        StartPosition = FormStartPosition.CenterParent;
        WindowState = FormWindowState.Maximized;
        MinimumSize = new Size(980, 680);
        BackColor = Color.White;
        Font = AppStyle.Body();
        KeyPreview = true;

        Controls.Add(BuildPreviewArea());
        Controls.Add(new Panel { Dock = DockStyle.Left, Width = 1, BackColor = AppStyle.CardBorder });
        Controls.Add(BuildSettingsPanel(description ?? $"발주서 {_pageCount}쪽 (코스 {courseCount}개) · A4 세로", extra));

        // 프린터 목록 : 지금 문서의 프린터(지난번에 고른 것 또는 Windows 기본 프린터)를 먼저 고름
        _defaultName = new PrinterSettings().PrinterName;
        foreach (var p in _printers) _printer.Items.Add(p);
        int cur = _printers.IndexOf(_doc.PrinterSettings.PrinterName);
        _printer.SelectedIndex = cur >= 0 ? cur : 0;
        _printer.SelectedIndexChanged += (_, _) => ChangePrinter();
        ShowPrinterNote();

        _preview.Document = _doc;
        _preview.StartPageChanged += (_, _) => ShowPage();
        ShowPage();

        KeyDown += OnKey;
    }

    /// <summary>인쇄할 쪽 수가 바뀌었을 때(기사별 보고서에서 기사를 고르면) 쪽 칸·미리 보기를 다시 맞춘다.</summary>
    public void SetPages(int pageCount, string description)
    {
        _pageCount = Math.Max(1, pageCount);
        _desc.Text = description;
        _allPages.Text = $"모든 쪽 (1 ~ {_pageCount}쪽)";
        _from.Maximum = _pageCount; _to.Maximum = _pageCount;
        _from.Value = 1; _to.Value = _pageCount;
        _allPages.Checked = true;
        _preview.InvalidatePreview();
        GoPage(0);
    }

    // ---- 왼쪽 : 인쇄 설정 ----

    private Control BuildSettingsPanel(string description, Control? extra)
    {
        var panel = new Panel { Dock = DockStyle.Left, Width = extra is null ? 360 : 416, BackColor = Color.White, Padding = new Padding(28, 24, 28, 20) };

        var flow = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoScroll = true };
        flow.Controls.Add(new Label { Text = "인쇄", AutoSize = true, Font = AppStyle.PageTitle(), ForeColor = AppStyle.TextPrimary, Margin = new Padding(0, 0, 0, 4) });
        _desc.Text = description;
        flow.Controls.Add(_desc);
        if (extra is not null) flow.Controls.Add(extra);

        // 프린터
        flow.Controls.Add(Caption("프린터"));
        flow.Controls.Add(_printer);
        flow.Controls.Add(_printerNote);

        // 매수
        flow.Controls.Add(Caption("매수", 22));
        var copiesRow = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0) };
        copiesRow.Controls.Add(_copies);
        copiesRow.Controls.Add(new Label { Text = "부", AutoSize = true, Font = AppStyle.Body(), Margin = new Padding(6, 11, 0, 0) });
        flow.Controls.Add(copiesRow);

        // 인쇄할 쪽
        flow.Controls.Add(Caption("인쇄할 쪽", 22));
        _allPages.Text = $"모든 쪽 (1 ~ {_pageCount}쪽)";
        _allPages.Margin = new Padding(0, 0, 0, 6);
        flow.Controls.Add(_allPages);
        _from.Maximum = _pageCount; _to.Maximum = _pageCount; _to.Value = _pageCount;
        _from.Enabled = _to.Enabled = false;
        var someRow = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0) };
        _somePages.Margin = new Padding(0, 6, 4, 0);
        someRow.Controls.Add(_somePages);
        someRow.Controls.Add(_from);
        someRow.Controls.Add(new Label { Text = "~", AutoSize = true, Margin = new Padding(4, 9, 4, 0) });
        someRow.Controls.Add(_to);
        someRow.Controls.Add(new Label { Text = "쪽", AutoSize = true, Margin = new Padding(4, 9, 0, 0) });
        flow.Controls.Add(someRow);
        // 두 단추가 다른 칸에 있어 저절로 하나만 골라지지 않으므로 직접 맞춤
        _somePages.CheckedChanged += (_, _) =>
        {
            _from.Enabled = _to.Enabled = _somePages.Checked;
            if (_somePages.Checked) _allPages.Checked = false;
        };
        _allPages.CheckedChanged += (_, _) => { if (_allPages.Checked) _somePages.Checked = false; };

        // 여백 : 기본 (발주서 양식) 하나만
        flow.Controls.Add(Caption("여백", 22));
        _marginPick.Items.Add(_kind == "발주서" ? "기본 (발주서 양식)" : "기본");
        _marginPick.SelectedIndex = 0;
        flow.Controls.Add(_marginPick);

        // 프린터 자세한 설정(용지·양면·품질 등)은 Windows 인쇄 창에서 (크롬·엣지의 '시스템 대화 상자를 사용하여 인쇄'와 같음).
        // 드라이버 속성 창을 직접 부르면 드라이버에 따라 [확인]이 먹지 않아(2026-12-14 PDF 프린터) Windows에 맡김
        flow.Controls.Add(Caption("프린터 자세한 설정", 26));
        var sys = AppStyle.SecondaryButton("Windows 인쇄 창으로 인쇄…");
        sys.Width = 240; sys.Margin = new Padding(0, 0, 0, 4);
        sys.Click += (_, _) => PrintWithWindowsDialog();
        flow.Controls.Add(sys);
        flow.Controls.Add(new Label
        {
            Text = "용지·양면·인쇄 품질 같은 프린터 설정이 필요할 때 써요. 그 창의 [인쇄]를 누르면 바로 인쇄돼요.",
            AutoSize = true, MaximumSize = new Size(300, 0), Font = AppStyle.Small(), ForeColor = AppStyle.Faint,
        });
        // 쪽 번호를 건드리면 자동으로 '쪽 지정'으로
        _from.Enter += (_, _) => _somePages.Checked = true;
        _to.Enter += (_, _) => _somePages.Checked = true;

        // 아래 : [인쇄] [취소]
        var bar = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 56, FlowDirection = FlowDirection.LeftToRight, WrapContents = false };
        var print = AppStyle.PineButton("인쇄");
        print.Width = 160; print.Margin = new Padding(0, 4, 10, 0);
        print.Click += (_, _) => DoPrint();
        var cancel = AppStyle.SecondaryButton("취소");
        cancel.Width = 120; cancel.Height = 46; cancel.Margin = new Padding(0, 4, 0, 0);
        cancel.Click += (_, _) => Close();
        bar.Controls.Add(print);
        bar.Controls.Add(cancel);

        panel.Controls.Add(flow);
        panel.Controls.Add(bar);
        return panel;
    }

    private static Label Caption(string text, int top = 0) => new()
    {
        Text = text, AutoSize = true, Font = AppStyle.Font(10.5f, true), ForeColor = AppStyle.TextPrimary,
        Margin = new Padding(0, top, 0, 6),
    };

    // ---- 오른쪽 : 미리 보기 ----

    private Control BuildPreviewArea()
    {
        var area = new Panel { Dock = DockStyle.Fill, BackColor = AppStyle.PageBg };
        var nav = new FlowLayoutPanel
        {
            Dock = DockStyle.Bottom, Height = 54, BackColor = Color.White, WrapContents = false,
            Padding = new Padding(16, 8, 16, 8),
        };
        _prev.Width = 110; _next.Width = 110; _zoom.Width = 110;
        _prev.Click += (_, _) => GoPage(_preview.StartPage - 1);
        _next.Click += (_, _) => GoPage(_preview.StartPage + 1);
        _zoom.Click += (_, _) => ToggleZoom();
        nav.Controls.Add(_prev);
        nav.Controls.Add(_pageLabel);
        nav.Controls.Add(_next);
        nav.Controls.Add(new Label { Width = 24 });
        nav.Controls.Add(_zoom);
        area.Controls.Add(_preview);
        area.Controls.Add(new Panel { Dock = DockStyle.Bottom, Height = 1, BackColor = AppStyle.CardBorder });
        area.Controls.Add(nav);
        return area;
    }

    private void GoPage(int index)
    {
        _preview.StartPage = Math.Clamp(index, 0, _pageCount - 1);
        ShowPage();
    }

    private void ShowPage()
    {
        int p = Math.Clamp(_preview.StartPage, 0, _pageCount - 1);
        _pageLabel.Text = $"{p + 1} / {_pageCount}쪽";
        _prev.Enabled = p > 0;
        _next.Enabled = p < _pageCount - 1;
    }

    private void ToggleZoom()
    {
        if (_preview.AutoZoom)
        {
            _preview.AutoZoom = false;
            _preview.Zoom = 1.0;
            _zoom.Text = "쪽 맞춤";
        }
        else
        {
            _preview.AutoZoom = true;
            _zoom.Text = "크게 보기";
        }
    }

    private void OnKey(object? sender, KeyEventArgs e)
    {
        // 숫자 칸에서 Enter는 값 확정용이라 인쇄하지 않음(실수로 인쇄 방지)
        if (e.KeyCode == Keys.Escape) { Close(); e.Handled = true; }
        else if (e.KeyCode == Keys.P && e.Control) { DoPrint(); e.Handled = true; }
        else if (e.KeyCode == Keys.PageDown) { GoPage(_preview.StartPage + 1); e.Handled = true; }
        else if (e.KeyCode == Keys.PageUp) { GoPage(_preview.StartPage - 1); e.Handled = true; }
    }

    // ---- 프린터 ----

    private void ChangePrinter()
    {
        int i = _printer.SelectedIndex;
        if (_syncing || i < 0 || i >= _printers.Count) return;
        _doc.PrinterSettings.PrinterName = _printers[i];
        OrderSheetPrinter.UseA4(_doc);
        ShowPrinterNote();
        _preview.InvalidatePreview();
        _log.Info($"{_kind} 인쇄 창 : 프린터 바꿈 → {_printers[i]}");
    }

    private void ShowPrinterNote()
    {
        _printerNote.Text = !_doc.PrinterSettings.IsValid
            ? "이 프린터는 지금 쓸 수 없어요. 다른 프린터를 골라 주세요."
            : _doc.PrinterSettings.PrinterName == _defaultName
                ? "Windows 기본 프린터예요. 켜져 있는지 확인해 주세요."
                : "프린터가 켜져 있는지 확인해 주세요.";
        _printerNote.ForeColor = _doc.PrinterSettings.IsValid ? AppStyle.Faint : AppStyle.CheckRedText;
    }

    // ---- 인쇄 ----

    /// <summary>왼쪽 설정(프린터 · 매수 · 쪽)으로 인쇄.</summary>
    private void DoPrint()
    {
        if (!_doc.PrinterSettings.IsValid) { Ui.Warn(this, "이 프린터는 지금 쓸 수 없어요. 다른 프린터를 골라 주세요."); return; }
        int from = 1, to = _pageCount;
        if (_somePages.Checked)
        {
            from = (int)_from.Value; to = (int)_to.Value;
            if (from > to) { Ui.Warn(this, "인쇄할 쪽의 앞 번호가 뒤 번호보다 커요.\n예) 1 ~ 3쪽"); return; }
        }
        PrintNow((int)_copies.Value, _somePages.Checked, from, to);
    }

    /// <summary>
    /// Windows 기본 인쇄 창을 지금 설정(프린터 · 매수 · 쪽)으로 열고, 그 창의 [인쇄]를 누르면 그 설정으로 바로 인쇄.
    /// </summary>
    private void PrintWithWindowsDialog()
    {
        var ps = _doc.PrinterSettings;
        ps.MinimumPage = 1; ps.MaximumPage = _pageCount;
        ps.Copies = (short)_copies.Value;
        ps.PrintRange = _somePages.Checked ? PrintRange.SomePages : PrintRange.AllPages;
        ps.FromPage = (int)_from.Value; ps.ToPage = (int)_to.Value;
        using var dlg = new PrintDialog { Document = _doc, UseEXDialog = true, AllowSomePages = true, AllowSelection = false, AllowCurrentPage = false };
        if (dlg.ShowDialog(this) != DialogResult.OK)
        {
            _log.Info($"{_kind} 인쇄 : Windows 인쇄 창에서 취소");
            SyncFromSettings();
            ps.PrintRange = PrintRange.AllPages;
            return;
        }
        _doc.DefaultPageSettings.Landscape = false; // 발주서·기사별 보고서는 A4 세로 양식
        SyncFromSettings();
        bool some = ps.PrintRange == PrintRange.SomePages;
        PrintNow(ps.Copies, some, some ? Math.Clamp(ps.FromPage, 1, _pageCount) : 1, some ? Math.Clamp(ps.ToPage, 1, _pageCount) : _pageCount);
    }

    /// <summary>Windows 인쇄 창에서 바꾼 프린터 · 매수 · 쪽을 왼쪽 칸에도 보여 줌.</summary>
    private void SyncFromSettings()
    {
        var ps = _doc.PrinterSettings;
        int i = _printers.IndexOf(ps.PrinterName);
        if (i >= 0 && i != _printer.SelectedIndex)
        {
            _syncing = true;
            try { _printer.SelectedIndex = i; } finally { _syncing = false; }
        }
        ShowPrinterNote();
        _copies.Value = Math.Clamp((int)ps.Copies, 1, 99);
        if (ps.PrintRange == PrintRange.SomePages)
        {
            _somePages.Checked = true;
            _from.Value = Math.Clamp(ps.FromPage, 1, _pageCount);
            _to.Value = Math.Clamp(ps.ToPage, 1, _pageCount);
        }
        else _allPages.Checked = true;
        _preview.InvalidatePreview();
    }

    private void PrintNow(int copies, bool somePages, int from, int to)
    {
        var ps = _doc.PrinterSettings;
        ps.PrintRange = somePages ? PrintRange.SomePages : PrintRange.AllPages;
        ps.FromPage = from; ps.ToPage = to;
        // 프린터가 매수를 지원하면 프린터에 맡기고, 아니면 그 수만큼 보냄
        bool driverCopies = copies <= ps.MaximumCopies;
        ps.Copies = (short)(driverCopies ? copies : 1);
        ps.Collate = true;

        try { _settings.Set(SettingsRepository.KeyOrderPrinter, ps.PrinterName); }
        catch (Exception ex) { _log.Error($"{_kind} 인쇄 프린터 기억", ex); }
        _log.Info($"{_kind} 인쇄 : {ps.PrinterName} {copies}부, {from}~{to}쪽");
        try
        {
            Cursor = Cursors.WaitCursor;
            for (int i = 0; i < (driverCopies ? 1 : copies); i++) _doc.Print();
        }
        catch (Exception ex)
        {
            _log.Error($"{_kind} 인쇄", ex);
            Ui.Warn(this, $"인쇄하지 못했어요.\n프린터({ps.PrinterName})가 켜져 있고 연결됐는지 확인해 주세요.");
            return;
        }
        finally
        {
            Cursor = Cursors.Default;
            ps.PrintRange = PrintRange.AllPages; // 미리 보기는 늘 모든 쪽
        }
        DialogResult = DialogResult.OK;
        Close();
    }
}
