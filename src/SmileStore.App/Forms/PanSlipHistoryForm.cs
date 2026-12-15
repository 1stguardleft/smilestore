using SmileStore.App.Controls;
using SmileStore.Core.Logging;
using SmileStore.Core.Storage;

namespace SmileStore.App.Forms;

/// <summary>
/// 판매박사 전송 이력 (2026-12-13 사용자 요청). 이 프로그램으로 판매박사에 넣은 전표(pan_slip_insert)와
/// [판매박사에 넣기]를 누른 시도(pan_slip_attempt : 성공·실패·취소·자료 바뀜)를 기간으로 보여 준다. 읽기만 함.
/// "판매박사에 있음/지워짐"은 마지막으로 그 날짜·코스 미리 보기를 열었을 때 확인한 상태.
/// </summary>
internal sealed class PanSlipHistoryForm : Form
{
    private readonly PanSlipInsertRepository _repo;
    private readonly AppLog _log;
    private readonly DateBox _from = new(10.5f);
    private readonly DateBox _to = new(10.5f);
    private readonly DataGridView _slips = NewGrid();
    private readonly DataGridView _attempts = NewGrid();
    // 요약이 길면 두 줄로 (UI 점검 2026-12-15)
    private readonly Label _summary = new() { AutoSize = true, MaximumSize = new Size(640, 0), Font = AppStyle.Font(10.5f, true), ForeColor = AppStyle.TextPrimary, Margin = new Padding(16, 4, 0, 0) };

    public PanSlipHistoryForm(PanSlipInsertRepository repo, AppLog log)
    {
        _repo = repo;
        _log = log;
        Text = Ui.Title + " - 판매박사 전송 이력";
        if (AppStyle.AppIcon is { } icon) Icon = icon;
        StartPosition = FormStartPosition.CenterParent;
        ShowInTaskbar = false;
        BackColor = Color.White;
        Font = AppStyle.Body();
        ClientSize = new Size(1180, 680);
        MinimizeBox = false;
        Padding = new Padding(20, 14, 20, 14);

        var top = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 56, WrapContents = false };
        top.Controls.Add(new Label { Text = "넣은 날", AutoSize = true, Font = AppStyle.Font(10.5f, true), Margin = new Padding(0, 12, 8, 0) });
        _from.Value = DateTime.Today.AddDays(-30);
        _to.Value = DateTime.Today;
        top.Controls.Add(_from);
        top.Controls.Add(new Label { Text = "~", AutoSize = true, Margin = new Padding(6, 12, 6, 0) });
        top.Controls.Add(_to);
        var find = AppStyle.PineButton("조회"); find.Height = 38; find.Width = 90; find.Margin = new Padding(10, 0, 0, 0);
        find.Click += (_, _) => Fill();
        top.Controls.Add(find);
        top.Controls.Add(_summary);

        Columns(_slips, ("넣은 시각", 13), ("전표 날짜", 9), ("코스", 12), ("매장", 18), ("구분", 6), ("전표 번호", 9),
                ("품목 줄", 7), ("수량", 6), ("금액", 10), ("지금 상태", 16), ("넣은 곳", 20));
        foreach (int c in new[] { 5, 6, 7, 8 }) _slips.Columns[c].DefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleRight;
        Columns(_attempts, ("시각", 13), ("전표 날짜", 9), ("코스", 12), ("결과", 8), ("전표 수", 7), ("금액", 10),
                ("넣은 전표 번호", 16), ("내용", 34), ("넣을 곳", 20));
        foreach (int c in new[] { 4, 5 }) _attempts.Columns[c].DefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleRight;

        var tabs = new TabControl { Dock = DockStyle.Fill, Font = AppStyle.Font(10.5f) };
        tabs.TabPages.Add(Page("넣은 전표", _slips));
        tabs.TabPages.Add(Page("넣기 시도 (성공·실패·취소)", _attempts));

        var hint = new Label
        {
            Dock = DockStyle.Bottom, Height = 50, Font = AppStyle.Font(10f), ForeColor = AppStyle.TextSecondary, TextAlign = ContentAlignment.MiddleLeft,   // 좁으면 두 줄로
            Text = "'지금 상태'는 그 날짜·코스의 판매박사 전표 미리 보기를 마지막으로 열었을 때 확인한 것이에요. 판매박사에서 지운 전표는 미리 보기를 다시 열면 '지워짐'으로 바뀌어요.",
        };
        var bar = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 54, FlowDirection = FlowDirection.RightToLeft, Padding = new Padding(0, 8, 0, 0) };
        var close = AppStyle.SecondaryButton("닫기"); close.Width = 110; close.Height = 42; close.DialogResult = DialogResult.OK;
        bar.Controls.Add(close);
        CancelButton = close;

        Controls.Add(tabs);
        Controls.Add(top);
        Controls.Add(hint);
        Controls.Add(bar);
        Shown += (_, _) => Fill();
    }

    private void Fill()
    {
        var from = DateOnly.FromDateTime(_from.Value);
        var to = DateOnly.FromDateTime(_to.Value);
        if (to < from) (from, to) = (to, from);
        try
        {
            var slips = _repo.InsertedBetween(from, to);
            var attempts = _repo.Attempts(from, to);
            _slips.Rows.Clear();
            foreach (var s in slips)
            {
                int r = _slips.Rows.Add(s.At.ToString("yyyy-MM-dd HH:mm"), s.ShipDate.ToString("yyyy-MM-dd"), s.CourseName, s.StoreName, s.Kind,
                    s.SlipId, s.LineCount, s.TotalQty.ToString("N0"), s.Total.ToString("N0"),
                    s.GoneAt is { } g ? $"판매박사에서 지워짐 ({g:M/d HH:mm} 확인)" : "판매박사에 있음", s.Target);
                _slips.Rows[r].Cells[9].Style.ForeColor = s.GoneAt is null ? AppStyle.OkGreenText : AppStyle.GrayText;
                if (s.Kind == "반품") _slips.Rows[r].Cells[4].Style.ForeColor = AppStyle.CheckRedText;
            }
            _attempts.Rows.Clear();
            foreach (var a in attempts)
            {
                int r = _attempts.Rows.Add(a.At.ToString("yyyy-MM-dd HH:mm:ss"), a.ShipDate.ToString("yyyy-MM-dd"), a.CourseName,
                    a.Result + (a.DevMode ? " (개발)" : ""), a.SlipCount, a.Total.ToString("N0"), a.SlipIds, a.Message, a.Target);
                _attempts.Rows[r].Cells[3].Style.ForeColor = a.Result switch
                {
                    PanSlipInsertRepository.Success => AppStyle.OkGreenText,
                    PanSlipInsertRepository.Cancelled => AppStyle.GrayText,
                    _ => AppStyle.CheckRedText,
                };
                _attempts.Rows[r].Cells[3].Style.Font = AppStyle.Font(10f, true);
            }
            int live = slips.Count(s => s.GoneAt is null);
            _summary.Text = $"넣은 전표 {slips.Count}장 (판매박사에 있음 {live}장 · {slips.Where(s => s.GoneAt is null).Sum(s => s.Total):N0}원) · " +
                            $"시도 {attempts.Count}번 (성공 {attempts.Count(a => a.Result == PanSlipInsertRepository.Success)} · " +
                            $"실패 {attempts.Count(a => a.Result is PanSlipInsertRepository.Failed or PanSlipInsertRepository.Changed)} · " +
                            $"취소 {attempts.Count(a => a.Result == PanSlipInsertRepository.Cancelled)})";
            _log.Info($"판매박사 전송 이력 보기: {from:yyyy-MM-dd} ~ {to:yyyy-MM-dd} 전표 {slips.Count}장, 시도 {attempts.Count}번");
        }
        catch (Exception ex)
        {
            _log.Error("판매박사 전송 이력 읽기", ex);
            Ui.Error(this, "전송 이력을 읽지 못했어요.\n잠시 뒤 [조회]를 다시 눌러 보세요. 계속되면 개발자에게 알려 주세요 (문제 기록에 남겨 두었어요).");
        }
    }

    private static TabPage Page(string title, Control content)
    {
        var p = new TabPage(title) { BackColor = Color.White, Padding = new Padding(6) };
        content.Dock = DockStyle.Fill;
        p.Controls.Add(content);
        return p;
    }

    private static DataGridView NewGrid()
    {
        var g = new DataGridView();
        AppStyle.StyleGrid(g);
        g.ReadOnly = true;
        g.AllowUserToAddRows = false;
        g.AllowUserToResizeRows = false;
        g.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
        g.MultiSelect = false;
        g.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill;
        // 긴 글(내용·넣은 곳)은 잘리지 않고 줄을 바꿔 보이게 (UI 점검 2026-12-15)
        g.DefaultCellStyle.WrapMode = DataGridViewTriState.True;
        g.AutoSizeRowsMode = DataGridViewAutoSizeRowsMode.AllCells;
        return g;
    }

    private static void Columns(DataGridView g, params (string Title, float Weight)[] cols)
    {
        foreach (var (t, w) in cols)
            g.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = t, FillWeight = w, SortMode = DataGridViewColumnSortMode.NotSortable });
    }
}
