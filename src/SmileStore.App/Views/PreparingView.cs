namespace SmileStore.App.Views;

/// <summary>
/// 아직 만들지 않은 메뉴의 "준비 중" 화면 (2026-12-17 사용자 요청, 사무 › 급여 관리).
/// 제목 + 설명 아래 흰 카드에 준비 중 안내만 보여 준다.
/// </summary>
public sealed class PreparingView : UserControl
{
    public PreparingView(string title, string description)
    {
        BackColor = AppStyle.PageBg;

        var root = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2, BackColor = AppStyle.PageBg };
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        var head = AppStyle.PageHead(title, description);
        head.Anchor = AnchorStyles.Left | AnchorStyles.Top;
        root.Controls.Add(head, 0, 0);

        var card = new Card { Dock = DockStyle.Fill, Padding = new Padding(22), Margin = new Padding(0, 14, 0, 0) };
        var box = new FlowLayoutPanel
        {
            AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false,
            Anchor = AnchorStyles.None, BackColor = AppStyle.CardBg, Margin = new Padding(0),
        };
        box.Controls.Add(new Label
        {
            Text = ((char)0xE823).ToString(),   // 시계 아이콘
            Font = AppStyle.IconFont(36f), ForeColor = AppStyle.Faint, AutoSize = true,
            Anchor = AnchorStyles.None, Margin = new Padding(0, 0, 0, 12),
        });
        box.Controls.Add(new Label
        {
            Text = "준비 중이에요", Font = AppStyle.Font(18f, true), ForeColor = AppStyle.TextPrimary,
            AutoSize = true, Anchor = AnchorStyles.None, Margin = new Padding(0, 0, 0, 6),
        });
        box.Controls.Add(new Label
        {
            Text = "이 화면은 곧 만들어질 예정이에요.", Font = AppStyle.Font(11f), ForeColor = AppStyle.TextSecondary,
            AutoSize = true, Anchor = AnchorStyles.None, Margin = new Padding(0),
        });

        var center = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 1, BackColor = AppStyle.CardBg, Margin = new Padding(0) };
        center.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        center.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        center.Controls.Add(box, 0, 0);
        card.Controls.Add(center);
        root.Controls.Add(card, 0, 1);

        Controls.Add(root);
    }
}
