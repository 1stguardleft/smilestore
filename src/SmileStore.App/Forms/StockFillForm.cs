namespace SmileStore.App.Forms;

/// <summary>재고 채우기 결과 (창에 카드로 보여 줄 숫자·목록).</summary>
internal sealed record StockFillSummary(
    int Stores,
    int Filled,
    int Zero,
    int Kept,
    IReadOnlyList<(string Store, string Item, decimal Value)> Odd,
    IReadOnlyList<string> FailedStores,
    int NoCodeStores,
    IReadOnlyList<(string Item, string Reason)> Skipped,
    IReadOnlyList<(string Store, string Item, decimal Basic)> BasicZeroed);

/// <summary>진행 단계 : 글, 끝난 매장 수, 전체 매장 수(0이면 막대가 움직이기만 함).</summary>
internal readonly record struct StockFillStep(string Text, int Done, int Total);

/// <summary>
/// 발주서 [재고 채우기] 창 (2026-12-11) : 화면 가운데에 뜨고, 진행 중에는 단계·막대를, 끝나면 결과를 카드로 보여 준다.
/// 일(work)은 창이 뜬 뒤 시작하고, 끝날 때까지 창을 닫을 수 없다.
/// </summary>
internal sealed class StockFillForm : Form
{
    private readonly Func<IProgress<StockFillStep>, Task<StockFillSummary>> _work;
    private readonly Panel _body = new() { Dock = DockStyle.Fill, BackColor = Color.White };
    private readonly Label _title = new() { Dock = DockStyle.Top, Height = 44, Font = AppStyle.Font(15f, true), ForeColor = AppStyle.TextPrimary };
    private readonly Label _step = new() { Dock = DockStyle.Top, Height = 34, Font = AppStyle.Font(11.5f), ForeColor = AppStyle.TextSecondary };
    private readonly ProgressBar _bar = new() { Dock = DockStyle.Top, Height = 14, Style = ProgressBarStyle.Marquee, MarqueeAnimationSpeed = 30 };
    private readonly AntdUI.Button _close = AppStyle.PineButton("닫기");
    private bool _running;

    public StockFillForm(Func<IProgress<StockFillStep>, Task<StockFillSummary>> work)
    {
        _work = work;
        Text = Ui.Title + " - 재고 채우기";
        if (AppStyle.AppIcon is { } icon) Icon = icon;
        StartPosition = FormStartPosition.CenterParent;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false; MinimizeBox = false;
        ShowInTaskbar = false;
        BackColor = Color.White;
        Font = AppStyle.Body();
        ClientSize = new Size(640, 250);
        Padding = new Padding(28, 22, 28, 18);

        _title.Text = "파트너포탈에서 재고를 가져오는 중이에요";
        _step.Text = "준비 중...";
        _body.Controls.Add(new Label { Dock = DockStyle.Top, Height = 16 });
        _body.Controls.Add(_bar);
        _body.Controls.Add(new Label { Dock = DockStyle.Top, Height = 8 });
        _body.Controls.Add(_step);
        _body.Controls.Add(_title);
        _body.Controls.Add(new Label
        {
            Dock = DockStyle.Bottom, Height = 30, Font = AppStyle.Font(9.5f), ForeColor = AppStyle.Faint,
            Text = "포탈은 조회만 해요. 30초쯤 걸릴 수 있어요.",
        });

        var bar = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 62, FlowDirection = FlowDirection.RightToLeft, Padding = new Padding(0, 8, 0, 0) };
        _close.Width = 120; _close.Height = 44; _close.DialogResult = DialogResult.OK; _close.Visible = false;
        bar.Controls.Add(_close);
        AcceptButton = _close;

        Controls.Add(_body);
        Controls.Add(bar);
        FormClosing += (_, e) => { if (_running) e.Cancel = true; };   // 끝날 때까지 닫지 않음
        Shown += async (_, _) => await RunAsync();
    }

    private async Task RunAsync()
    {
        _running = true;
        ControlBox = false;
        var progress = new Progress<StockFillStep>(s =>
        {
            _step.Text = s.Text;
            if (s.Total > 0)
            {
                _bar.Style = ProgressBarStyle.Continuous;
                _bar.Maximum = s.Total;
                _bar.Value = Math.Clamp(s.Done, 0, s.Total);
            }
        });
        try
        {
            var result = await _work(progress);
            _running = false;
            ShowResult(result);
        }
        catch (Exception ex)
        {
            _running = false;
            ShowError(ex.Message);
        }
        finally
        {
            _running = false;
            ControlBox = true;
            _close.Visible = true;
            _close.Focus();
        }
    }

    private void ShowError(string message)
    {
        _body.Controls.Clear();
        _body.Controls.Add(new Label { Dock = DockStyle.Fill, Text = message, Font = AppStyle.Font(11f), ForeColor = AppStyle.TextPrimary });
        _body.Controls.Add(new Label { Dock = DockStyle.Top, Height = 46, Text = "재고를 가져오지 못했어요", Font = AppStyle.Font(15f, true), ForeColor = AppStyle.CheckRedText });
        ClientSize = new Size(640, 300);
    }

    private void ShowResult(StockFillSummary s)
    {
        _body.Controls.Clear();
        bool ok = s.Stores > 0;
        int check = s.Odd.Count;

        var flow = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoScroll = true, Margin = new Padding(0) };
        flow.Controls.Add(new Label
        {
            AutoSize = true, Margin = new Padding(0, 0, 0, 4), Font = AppStyle.Font(15f, true),
            Text = !ok ? "재고를 가져오지 못했어요" : check > 0 ? "재고를 채웠어요 · 확인할 칸이 있어요" : "✓ 재고를 채웠어요",
            ForeColor = !ok ? AppStyle.CheckRedText : AppStyle.TextPrimary,
        });
        flow.Controls.Add(new Label
        {
            AutoSize = true, Margin = new Padding(0, 0, 0, 12), Font = AppStyle.Font(10.5f), ForeColor = AppStyle.TextSecondary,
            Text = $"매장 {s.Stores}곳 · 오늘 기준 포탈 기말재고",
        });

        // 숫자 카드 4개
        var cards = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0, 0, 0, 6) };
        cards.Controls.Add(Card("채운 칸", s.Filled, AppStyle.AccentSoft, AppStyle.Accent));
        cards.Controls.Add(Card("0으로 넣음", s.Zero, Subtle, AppStyle.TextPrimary, "이번 달 기록 없음"));
        cards.Controls.Add(Card("그대로 둠", s.Kept, Subtle, AppStyle.TextPrimary, "직접 적은 칸"));
        cards.Controls.Add(Card("확인 필요", check, check > 0 ? AppStyle.CheckRedBg : Subtle, check > 0 ? AppStyle.CheckRedText : AppStyle.TextPrimary, "포탈 재고가 음수"));
        flow.Controls.Add(cards);

        // 있을 때만 짧은 칩 목록
        if (check > 0)
            flow.Controls.Add(Chips("확인 필요 칸 (비워 두었어요)", s.Odd.Select(o => $"{o.Store} · {o.Item} {o.Value:0.##}"), AppStyle.CheckRedBg, AppStyle.CheckRedText));
        if (s.BasicZeroed.Count > 0)
            flow.Controls.Add(Chips("지난달 − 재고를 0으로 보고 계산했어요 (점주 재고조정 필요)",
                s.BasicZeroed.Select(o => $"{o.Store} · {o.Item} 기초 {o.Basic:0.##}"), AppStyle.AttnBadgeBg, AppStyle.Attn));
        if (s.FailedStores.Count > 0)
            flow.Controls.Add(Chips("재고를 못 받은 매장 (잠시 뒤 다시 눌러 주세요)", s.FailedStores, AppStyle.AttnBadgeBg, AppStyle.Attn));
        if (s.NoCodeStores > 0)
            flow.Controls.Add(Chips("세븐 점포코드가 없는 매장", [$"{s.NoCodeStores}곳"], AppStyle.AttnBadgeBg, AppStyle.Attn));
        foreach (var g in s.Skipped.GroupBy(x => ShortReason(x.Reason)))
            flow.Controls.Add(Chips($"못 채운 품목 · {g.Key}", g.Select(x => x.Item), Subtle, AppStyle.TextSecondary));

        _body.Controls.Add(flow);
        int extra = (check > 0 ? 1 : 0) + (s.BasicZeroed.Count > 0 ? 1 : 0) + (s.FailedStores.Count > 0 ? 1 : 0) + (s.NoCodeStores > 0 ? 1 : 0) + s.Skipped.Select(x => ShortReason(x.Reason)).Distinct().Count();
        ClientSize = new Size(640, Math.Min(640, 300 + extra * 74));
    }

    private static readonly Color Subtle = Color.FromArgb(0xF6, 0xF7, 0xF9);

    private static string ShortReason(string reason) =>
        reason.StartsWith("다른 품목과 같은 포탈 상품") ? "같은 포탈 상품을 다른 품목이 씀"
        : reason.Contains("바코드") ? "바코드 없음"
        : reason.Contains("연결") ? "판매박사 상품 연결 없음"
        : reason.Contains("포탈 상품 목록") ? "포탈 상품 목록에 없음"
        : reason;

    private static Control Card(string title, int value, Color fill, Color fore, string? sub = null)
    {
        var p = new Panel { Width = 136, Height = 104, BackColor = fill, Margin = new Padding(0, 0, 10, 0), Padding = new Padding(14, 10, 10, 8) };
        // Fill을 먼저 넣어야 위·아래 칸을 뺀 나머지를 차지한다
        p.Controls.Add(new Label { Dock = DockStyle.Fill, Text = value.ToString("#,0"), Font = AppStyle.Font(22f, true), ForeColor = fore, BackColor = fill, TextAlign = ContentAlignment.MiddleLeft });
        if (sub is not null)
            p.Controls.Add(new Label { Dock = DockStyle.Bottom, Height = 18, Text = sub, Font = AppStyle.Font(8.5f), ForeColor = AppStyle.TextSecondary, BackColor = fill });
        p.Controls.Add(new Label { Dock = DockStyle.Top, Height = 20, Text = title, Font = AppStyle.Font(10f, true), ForeColor = AppStyle.TextSecondary, BackColor = fill });
        return p;
    }

    private static Control Chips(string title, IEnumerable<string> items, Color fill, Color fore)
    {
        var box = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false, Margin = new Padding(0, 10, 0, 0) };
        box.Controls.Add(new Label { AutoSize = true, Text = title, Font = AppStyle.Font(10f, true), ForeColor = AppStyle.TextPrimary, Margin = new Padding(0, 0, 0, 4) });
        var row = new FlowLayoutPanel { AutoSize = true, MaximumSize = new Size(580, 0), WrapContents = true, Margin = new Padding(0) };
        foreach (var t in items.Take(12))
            row.Controls.Add(new Label { AutoSize = true, Text = t, Font = AppStyle.Font(9.5f), ForeColor = fore, BackColor = fill, Padding = new Padding(8, 3, 8, 3), Margin = new Padding(0, 0, 6, 6) });
        int more = items.Count() - 12;
        if (more > 0) row.Controls.Add(new Label { AutoSize = true, Text = $"외 {more}개", Font = AppStyle.Font(9.5f), ForeColor = AppStyle.TextSecondary, Padding = new Padding(4, 3, 4, 3) });
        box.Controls.Add(row);
        return box;
    }
}
