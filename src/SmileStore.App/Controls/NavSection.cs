namespace SmileStore.App.Controls;

/// <summary>
/// 마우스를 통과시키는 AntdUI 글자(아래 부품이 누름·마우스 올림을 받음). 부품 위에 글자·아이콘을 겹쳐 놓을 때 쓴다.
/// </summary>
internal class PassLabel : AntdUI.Label
{
    protected override void WndProc(ref Message m)
    {
        const int WM_NCHITTEST = 0x84, HTTRANSPARENT = -1;
        if (m.Msg == WM_NCHITTEST) { m.Result = HTTRANSPARENT; return; }
        base.WndProc(ref m);
    }
}

/// <summary>
/// 왼쪽 메뉴 묶음 이름(업무·사무·통계·관리) + 오른쪽 ⌄(펼쳐 있음) / ›(접혀 있음).
/// 2026-12-17 사용자 요청 : 직접 그리던 화살표를 AntdUI 글자로. 누르면 Click(묶음 접기·펴기는 메인 창이 함).
/// </summary>
internal sealed class NavSection : AntdUI.Label
{
    private readonly PassLabel _arrow = new()
    {
        // 예전처럼 오른쪽 끝에서 34px 자리에 화살표 가운데
        Dock = DockStyle.Right, Width = 68, BackColor = Color.Transparent,
        TextAlign = ContentAlignment.BottomCenter, Padding = new Padding(0, 0, 0, 4),
    };
    private bool _open = true;

    public NavSection(string text)
    {
        AntdKit.EnsureTheme();
        Text = text;
        Font = AppStyle.Font(9f, true);
        ForeColor = AppStyle.SidebarSection;
        BackColor = AppStyle.Sidebar;
        TextAlign = ContentAlignment.BottomLeft;
        Padding = new Padding(29, 0, 0, 4);   // 글 시작을 메뉴 아이콘 줄에 맞춤
        Cursor = Cursors.Hand;
        _arrow.Font = AppStyle.IconFont(8f);
        _arrow.ForeColor = ForeColor;
        Controls.Add(_arrow);
        Apply();
        MouseEnter += (_, _) => SetColor(AppStyle.TextPrimary);
        MouseLeave += (_, _) => SetColor(AppStyle.SidebarSection);
    }

    /// <summary>묶음이 펼쳐 있는지(화살표 모양).</summary>
    public bool Open
    {
        get => _open;
        set { _open = value; Apply(); }
    }

    private void Apply() => _arrow.Text = char.ConvertFromUtf32(_open ? 0xE70D : 0xE76C);

    private void SetColor(Color c)
    {
        ForeColor = c;
        _arrow.ForeColor = c;
    }
}
