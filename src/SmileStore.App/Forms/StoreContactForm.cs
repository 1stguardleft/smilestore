using SmileStore.App.Controls;

namespace SmileStore.App.Forms;

/// <summary>
/// 발주서 연락처 고치기 (2026-12-16 사용자 요청). 처음 값은 판매박사 거래처 휴대폰이고,
/// 여기서 고친 값은 프로그램 DB(store_extra.contact)에만 저장한다. 판매박사는 바꾸지 않는다.
/// </summary>
internal sealed class StoreContactForm : Form
{
    private readonly AntdUI.Input _box = new() { Font = AppStyle.Font(12f), PlaceholderText = "예: 010-1234-5678", Radius = 6, Height = 44, Dock = DockStyle.Top };

    /// <summary>저장할 연락처. null이면 판매박사 값으로 되돌림.</summary>
    public string? Contact { get; private set; }

    public StoreContactForm(string storeName, string current, string panContact, bool custom)
    {
        Text = Ui.Title + " - 연락처 고치기";
        if (AppStyle.AppIcon is { } icon) Icon = icon;
        StartPosition = FormStartPosition.CenterParent;
        BackColor = Color.White;
        Font = AppStyle.Body();
        ClientSize = new Size(560, 300);
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MinimizeBox = false;
        MaximizeBox = false;
        Padding = new Padding(22, 16, 22, 16);

        var title = new Label { Text = storeName, Dock = DockStyle.Top, Height = 34, Font = AppStyle.Font(13f, true), ForeColor = AppStyle.TextPrimary, AutoEllipsis = true };
        var pan = new Label
        {
            Text = $"판매박사 휴대폰 : {(panContact.Length > 0 ? panContact : "없음")}" + (custom ? "   (지금은 프로그램에서 고친 연락처를 써요)" : ""),
            Dock = DockStyle.Top, Height = 30, Font = AppStyle.Font(10f), ForeColor = AppStyle.TextSecondary,
        };
        var hint = new Label
        {
            Text = "발주서 화면·인쇄·엑셀에 이 연락처가 나와요. 이 매장의 모든 날짜 발주서에 똑같이 쓰여요.\n판매박사 거래처 정보는 바뀌지 않아요.",
            Dock = DockStyle.Top, Height = 48, Font = AppStyle.Font(10f), ForeColor = AppStyle.Faint,
        };
        _box.Text = current;
        _box.MaxLength = 60;

        var buttons = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 48, FlowDirection = FlowDirection.RightToLeft, WrapContents = false };
        var save = AntdKit.Primary("저장"); save.Width = 110; save.Height = 40;
        var cancel = AppStyle.SecondaryButton("취소"); cancel.Width = 100; cancel.Height = 40; cancel.DialogResult = DialogResult.Cancel;
        var revert = AppStyle.SecondaryButton("판매박사 값으로"); revert.Width = 170; revert.Height = 40; revert.Enabled = custom;
        save.Click += (_, _) => { Contact = _box.Text.Trim(); DialogResult = DialogResult.OK; };
        revert.Click += (_, _) => { Contact = null; DialogResult = DialogResult.OK; };
        buttons.Controls.Add(save);
        buttons.Controls.Add(cancel);
        buttons.Controls.Add(revert);
        CancelButton = cancel;
        _box.KeyDown += (_, e) => { if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; save.PerformClick(); } };

        Controls.Add(_box);
        Controls.Add(new Panel { Dock = DockStyle.Top, Height = 6 });
        Controls.Add(hint);
        Controls.Add(pan);
        Controls.Add(title);
        Controls.Add(buttons);
        Shown += (_, _) => { _box.Focus(); _box.SelectAll(); };
    }
}
