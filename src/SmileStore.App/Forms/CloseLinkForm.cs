using SmileStore.App.Controls;
using SmileStore.Core.Reconcile;

namespace SmileStore.App.Forms;

/// <summary>
/// 다른 날 건과 연결 (2026-12-16 사용자 요청) : 예) 판매박사 14일 반품을 세븐에는 15일 반품으로 넣었을 때,
/// 짝이 안 된 두 건을 골라 "직접 연결(확인 완료)" 한 건으로 묶는다. 후보는 같은 점포·같은 구분의 반대쪽 짝 없는 건(앞뒤 10일, 2026-12-17),
/// 금액이 가까운 것부터. 같은 매장 입고 ↔ 반품의 차이가 서로 지워지는 건도 후보(2026-12-17). 고른 후보는 <see cref="Picked"/>.
/// </summary>
internal sealed class CloseLinkForm : Form
{
    private readonly AntTable _grid = new();   // AntdUI 표 (2026-12-17)
    private readonly List<ReconcileRow> _cands;

    /// <summary>고른 반대쪽 건.</summary>
    public ReconcileRow? Picked { get; private set; }

    public CloseLinkForm(ReconcileRow row, List<ReconcileRow> candidates)
    {
        _cands = candidates;
        Text = Ui.Title + " - 다른 날 건과 연결";
        if (AppStyle.AppIcon is { } icon) Icon = icon;
        StartPosition = FormStartPosition.CenterParent;
        BackColor = Color.White;
        Font = AppStyle.Body();
        ClientSize = new Size(760, 480);
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MinimizeBox = false;
        MaximizeBox = false;
        Padding = new Padding(22, 16, 22, 16);

        var name = string.IsNullOrEmpty(row.StoreName) ? row.StoreCode : $"{row.StoreName} ({row.StoreCode})";
        var title = new Label { Text = name, Dock = DockStyle.Top, Height = 34, Font = AppStyle.Font(13f, true), ForeColor = AppStyle.TextPrimary, AutoEllipsis = true };
        var me = new Label
        {
            Text = ReconcileLinks.IsPanOnly(row)
                ? $"이 건 : 판매박사 {row.PanDate:M월 d일} {row.Kind} {row.PanAmount:N0}원  (세븐에 같은 날 건이 없음)"
                : ReconcileLinks.IsSevOnly(row)
                    ? $"이 건 : 세븐 {row.SevDate:M월 d일} {row.Kind} {row.SevAmount:N0}원  (판매박사에 같은 날 전표가 없음)"
                    : $"이 건 : {row.PanDate:M월 d일} {row.Kind} 판매박사 {row.PanAmount:N0}원 · 세븐 {row.SevAmount:N0}원  (차이 {row.Diff:+#,0;-#,0;0}원)",
            Dock = DockStyle.Top, Height = 30, Font = AppStyle.Font(11f), ForeColor = AppStyle.TextPrimary,
        };
        var hint = new Label
        {
            Text = (ReconcileLinks.CanLink(row) ? $"같은 건으로 볼 반대쪽 {row.Kind} 건이나, " : "") +
                   $"차이를 서로 지우는 {(row.Kind == TradeKind.입고 ? "반품" : "입고")} 건을 골라 주세요. 같은 매장, 앞뒤 {ReconcileLinks.CandidateDays}일 안이에요.\n" +
                   "'연결 뒤 차이'가 0에 가까운 순이에요. 연결하면 두 건이 '직접 연결'로 처리함이 되고, 다음 정산에도 그대로 이어져요.",
            Dock = DockStyle.Top, Height = 56, Font = AppStyle.Font(10f), ForeColor = AppStyle.TextSecondary,
        };

        string[] headers = ["어느 쪽", "날짜", "구분", "금액 (불일치는 차이)", "연결 뒤 차이", "날짜 차이"];
        float[] weights = [100, 100, 55, 120, 100, 75];
        for (int i = 0; i < headers.Length; i++) _grid.AddColumn(headers[i], weights[i], i is 3 or 4 ? AntdUI.ColumnAlign.Right : AntdUI.ColumnAlign.Left);
        var myDay = (row.PanDate ?? row.SevDate)!.Value;
        foreach (var c in candidates)
        {
            bool both = c.PanDate is not null && c.SevDate is not null;
            bool cPan = c.SevDate is null;
            var d = (c.PanDate ?? c.SevDate)!.Value;
            var amountText = both ? "차이 " + c.Diff.ToString("+#,0;-#,0;0") : ((cPan ? c.PanAmount : c.SevAmount) ?? 0m).ToString("N0");
            decimal remain = ReconcileLinks.RemainDiff(row, c);
            int days = d.DayNumber - myDay.DayNumber;
            var gr = _grid.AddRow(both ? "금액 불일치" : cPan ? "판매박사 출고" : "세븐 입고일", $"{d:M월 d일} ({"일월화수목금토"[(int)d.DayOfWeek]})", c.Kind.ToString(), amountText,
                remain == 0 ? "0 (맞음)" : remain.ToString("+#,0;-#,0"),
                days == 0 ? "같은 날" : days > 0 ? $"{days}일 뒤" : $"{-days}일 앞");
            gr.Tag = c;
            if (remain == 0) gr.Cell(4).Fore = AppStyle.OkGreenText;
            if (c.Kind != row.Kind) gr.Cell(2).Fore = AppStyle.Info;   // 서로 지우기 후보(반품 ↔ 입고)
        }
        _grid.Bind();

        var buttons = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 52, FlowDirection = FlowDirection.RightToLeft, WrapContents = false, Padding = new Padding(0, 8, 0, 0) };
        var link = AntdKit.Primary("연결하기"); link.Width = 130; link.Height = 40;
        var cancel = AppStyle.SecondaryButton("취소"); cancel.Width = 100; cancel.Height = 40; cancel.DialogResult = DialogResult.Cancel;
        link.Click += (_, _) => Pick();
        _grid.RowDoubleClick += (_, _) => Pick();
        buttons.Controls.Add(link);
        buttons.Controls.Add(cancel);
        CancelButton = cancel;

        Controls.Add(_grid);
        Controls.Add(new Panel { Dock = DockStyle.Top, Height = 6 });
        Controls.Add(hint);
        Controls.Add(me);
        Controls.Add(title);
        Controls.Add(buttons);
        Shown += (_, _) => { _grid.SelectFirst(); _grid.Focus(); };
    }

    private void Pick()
    {
        if (_grid.SelectedRow?.Tag is not ReconcileRow picked)
        {
            Ui.Info(this, "연결할 건을 표에서 먼저 골라 주세요.");
            return;
        }
        Picked = picked;
        DialogResult = DialogResult.OK;
    }
}
