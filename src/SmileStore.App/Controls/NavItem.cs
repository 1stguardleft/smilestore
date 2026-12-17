using System.Drawing.Drawing2D;
using System.Drawing.Text;

namespace SmileStore.App.Controls;

/// <summary>
/// 사이드바 메뉴 한 줄. 아이콘 + 글자 + 선택 강조(옅은 초록 둥근 배경).
/// AntdUI.Button으로 그린다(2026-12-17 사용자 요청 : 직접 그리던 메뉴 줄을 AntdUI로). 아이콘은 Segoe MDL2 글꼴 글자를 그림으로 만들어 쓴다.
/// </summary>
internal sealed class NavItem : AntdUI.Button
{
    private string _glyph = "", _caption = "";
    private bool _selected, _compact;
    private Image? _iconNormal, _iconSelected;

    public string Glyph
    {
        get => _glyph;
        set { if (_glyph == value) return; _glyph = value; MakeIcons(); Apply(); }
    }

    public string Caption
    {
        get => _caption;
        set { _caption = value; Apply(); }
    }

    /// <summary>메뉴를 접었을 때 : 아이콘만 가운데에(이름은 마우스를 올리면 풍선 도움말).</summary>
    public bool Compact
    {
        get => _compact;
        set { _compact = value; Apply(); }
    }

    public bool Selected
    {
        get => _selected;
        set { _selected = value; Apply(); }
    }

    public event EventHandler? Activated;

    // 펼친 메뉴 : 아이콘 + 글자를 왼쪽에 맞춰 그리는 AntdUI.Label (AntdUI.Button은 아이콘이 있으면 글자를 늘 가운데에 둠).
    // 마우스는 그대로 아래 버튼으로 가게(누름·마우스 올림 바탕은 버튼이 그림)
    private readonly PassLabel _label = new()
    {
        Dock = DockStyle.Fill, BackColor = Color.Transparent, IconRatio = 1.0f, IconGap = 12,
        Padding = new Padding(26, 11, 4, 11), AutoEllipsis = true,
    };

    public NavItem()
    {
        AntdKit.EnsureTheme();
        Height = 44;
        WaveSize = 0;
        Radius = 10;
        BorderWidth = 0;
        IconRatio = 1.1f;
        TabStop = true;   // 키보드(Tab)로도 메뉴를 고를 수 있게 (UI 점검 2026-12-15)
        Controls.Add(_label);
        Click += (_, _) => Activated?.Invoke(this, EventArgs.Empty);
        Disposed += (_, _) => { _iconNormal?.Dispose(); _iconSelected?.Dispose(); };
        Apply();
    }

    private void Apply()
    {
        Text = "";
        Padding = _compact ? new Padding(10, 2, 10, 2) : new Padding(12, 2, 12, 2);
        DefaultBack = _selected ? AppStyle.SidebarSelected : AppStyle.Sidebar;
        BackHover = _selected ? AppStyle.SidebarSelected : AppStyle.SidebarHover;
        BackActive = AppStyle.SidebarSelected;
        BackColor = AppStyle.Sidebar;
        var icon = _selected ? _iconSelected : _iconNormal;
        // 접었을 때는 버튼이 아이콘만 가운데에, 펼쳤을 때는 라벨이 아이콘 + 글자를 왼쪽에
        Icon = _compact ? icon : null;
        _label.Visible = !_compact;
        _label.Text = _caption;
        _label.PrefixIcon = icon;
        _label.Font = AppStyle.Font(11f, _selected);
        _label.ForeColor = _selected ? AppStyle.SidebarSelectedText : AppStyle.SidebarText;
        Invalidate(true);
    }

    /// <summary>마우스를 통과시키는 라벨(아래 버튼이 누름·마우스 올림을 받음).</summary>
    private sealed class PassLabel : AntdUI.Label
    {
        protected override void WndProc(ref Message m)
        {
            const int WM_NCHITTEST = 0x84, HTTRANSPARENT = -1;
            if (m.Msg == WM_NCHITTEST) { m.Result = HTTRANSPARENT; return; }
            base.WndProc(ref m);
        }
    }

    private void MakeIcons()
    {
        _iconNormal?.Dispose(); _iconSelected?.Dispose();
        _iconNormal = _iconSelected = null;
        if (string.IsNullOrEmpty(_glyph)) return;
        _iconNormal = GlyphImage(_glyph, AppStyle.SidebarText);
        _iconSelected = GlyphImage(_glyph, AppStyle.SidebarSelectedText);
    }

    /// <summary>아이콘 글꼴 글자 한 개를 투명 바탕 그림으로(AntdUI가 글자 크기에 맞춰 줄여 그림).</summary>
    private static Bitmap GlyphImage(string glyph, Color color)
    {
        const int size = 64;
        var bmp = new Bitmap(size, size);
        using var g = Graphics.FromImage(bmp);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
        using var font = new Font(AppStyle.IconFontName, 44, FontStyle.Regular, GraphicsUnit.Pixel);
        using var brush = new SolidBrush(color);
        using var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
        g.DrawString(glyph, font, brush, new RectangleF(0, 0, size, size), sf);
        return bmp;
    }
}
