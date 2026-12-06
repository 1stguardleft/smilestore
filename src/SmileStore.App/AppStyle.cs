using System.Drawing.Drawing2D;

namespace SmileStore.App;

/// <summary>
/// 화면 전체의 색상·글꼴·공통 컨트롤을 한곳에서 정의한다.
/// 다크 사이드바 + 오프화이트 콘텐츠 + 둥근 카드/버튼의 모던한 Windows 앱 룩.
/// 둥근 모양은 모두 직접 그려(안티앨리어싱) 모서리가 계단처럼 깨지지 않게 한다.
/// 상태 색상은 기존 매크로 결과 엑셀과 맞춘다.
/// </summary>
internal static class AppStyle
{
    public const string FontName = "맑은 고딕";
    public const string IconFontName = "Segoe MDL2 Assets"; // Windows 10/11 기본 아이콘 글꼴

    // 사이드바(다크)
    public static readonly Color Sidebar = Rgb(0x1B, 0x22, 0x30);
    public static readonly Color SidebarBrand = Rgb(0x1B, 0x22, 0x30);
    public static readonly Color SidebarText = Rgb(0xF1, 0xF4, 0xF8);
    public static readonly Color SidebarDim = Rgb(0x9A, 0xA5, 0xB6);
    public static readonly Color SidebarSection = Rgb(0x6B, 0x77, 0x8A);
    public static readonly Color SidebarHover = Rgb(0x25, 0x2E, 0x3F);
    public static readonly Color SidebarSelected = Rgb(0x2A, 0x35, 0x49);
    public static readonly Color PillBg = Rgb(0x2C, 0x36, 0x48);

    // 콘텐츠
    public static readonly Color PageBg = Rgb(0xF5, 0xF6, 0xF8);
    public static readonly Color CardBg = Color.White;
    public static readonly Color CardBorder = Rgb(0xE5, 0xE7, 0xEB);
    public static readonly Color InputBorder = Rgb(0xD6, 0xDA, 0xE0);
    public static readonly Color TextPrimary = Rgb(0x1F, 0x24, 0x30);
    public static readonly Color TextSecondary = Rgb(0x5F, 0x67, 0x75);
    public static readonly Color Faint = Rgb(0x8B, 0x93, 0xA1);
    public static readonly Color Subtle = Rgb(0xF3, 0xF4, 0xF6);   // 표 머리글·읽기 전용 칸

    // 강조·상태
    public static readonly Color Accent = Rgb(0x25, 0x63, 0xEB);
    public static readonly Color AccentHover = Rgb(0x1D, 0x4E, 0xD8);
    public static readonly Color AccentSoft = Rgb(0xEA, 0xF1, 0xFE);
    // 주요 실행 색(딥 파인 그린): 청과·"맞으면 초록"과 연결
    public static readonly Color Pine = Rgb(0x1C, 0x6B, 0x4A);
    public static readonly Color PineHover = Rgb(0x16, 0x5A, 0x3E);
    public static readonly Color PineSoft = Rgb(0xE8, 0xF3, 0xED);
    public static readonly Color Ready = Rgb(0x1E, 0x7A, 0x46);
    public static readonly Color ReadyBg = Rgb(0xE6, 0xF4, 0xEA);
    public static readonly Color Attn = Rgb(0xA1, 0x62, 0x07);
    public static readonly Color AttnBg = Rgb(0xFE, 0xF7, 0xE6);
    public static readonly Color AttnBorder = Rgb(0xF6, 0xE0, 0xB0);
    public static readonly Color Problem = Rgb(0xC0, 0x36, 0x2C);
    public static readonly Color CheckRedBg = Rgb(0xFE, 0xF0, 0xF0);
    public static readonly Color CheckRedBorder = Rgb(0xF5, 0xC9, 0xC9);
    public static readonly Color CheckRedText = Rgb(0xB4, 0x23, 0x18);
    public static readonly Color OkGreenBg = Rgb(0xE9, 0xF5, 0xEC);
    public static readonly Color OkGreenBorder = Rgb(0xC3, 0xE2, 0xCB);
    public static readonly Color OkGreenText = Rgb(0x1E, 0x7A, 0x46);
    public static readonly Color GrayText = Rgb(0x96, 0x96, 0x96);
    public static readonly Color MemoYellow = Rgb(0xFF, 0xFB, 0xEB);
    public static readonly Color Navy = Rgb(0x2F, 0x3A, 0x4D);       // 선택된 탭

    // 배너
    public static readonly Color DevBannerBg = Rgb(0xFE, 0xF3, 0xC7);
    public static readonly Color DevBannerText = Rgb(0x85, 0x4D, 0x0E);
    public static readonly Color ProdBannerBg = Rgb(0xE2, 0xEF, 0xDA);
    public static readonly Color ProdBannerText = Rgb(0x1E, 0x7A, 0x34);

    // 글꼴 (같은 크기·굵기는 한 번만 만들어 재사용)
    private static readonly Dictionary<(float, bool), Font> FontCache = new();
    public static Font Font(float size, bool bold = false)
    {
        lock (FontCache)
        {
            if (!FontCache.TryGetValue((size, bold), out var f))
                FontCache[(size, bold)] = f = new Font(FontName, size, bold ? FontStyle.Bold : FontStyle.Regular);
            return f;
        }
    }
    public static Font IconFont(float size) => new(IconFontName, size);

    private static Icon? _appIcon;
    /// <summary>프로그램 아이콘(웃는 얼굴). 창 제목줄·작업 표시줄에 쓴다. 못 읽으면 null(기본 아이콘).</summary>
    public static Icon? AppIcon
    {
        get
        {
            if (_appIcon is not null) return _appIcon;
            try
            {
                using var s = typeof(AppStyle).Assembly.GetManifestResourceStream("SmileStore.App.app.ico");
                if (s is not null) _appIcon = new Icon(s);
            }
            catch { /* 아이콘이 없어도 프로그램은 동작 */ }
            return _appIcon;
        }
    }

    // 글씨 단계: 페이지 제목 18 / 섹션 12.5 / 본문 10.5 / 보조 9.5 / 작은 글씨 9
    public static Font PageTitle() => Font(18f, true);
    public static Font Section() => Font(12.5f, true);
    public static Font Body() => Font(10.5f);
    public static Font Summary() => Font(13f, true);
    public static Font Small() => Font(9f);

    private static Color Rgb(int r, int g, int b) => Color.FromArgb(r, g, b);

    // ---- 공통 컨트롤 ----

    /// <summary>보조 강조 버튼(파랑). 화면에서는 주로 Pine을 쓰고, 이것은 예비용.</summary>
    public static Button PrimaryButton(string text) => new RoundButton
    {
        Text = text, Font = Font(11f, true), Height = 42,
        BackColor = Accent, ForeColor = Color.White, HoverColor = AccentHover, Radius = 8,
    };

    /// <summary>주요 실행 버튼(딥 파인 그린).</summary>
    public static Button PineButton(string text) => new RoundButton
    {
        Text = text, Font = Font(11.5f, true), Height = 46,
        BackColor = Pine, ForeColor = Color.White, HoverColor = PineHover, Radius = 10,
    };

    /// <summary>흰 바탕 + 옅은 테두리 버튼.</summary>
    public static Button SecondaryButton(string text) => new RoundButton
    {
        Text = text, Font = Font(10f), Height = 36,
        BackColor = Color.White, ForeColor = TextPrimary, HoverColor = Rgb(0xF3, 0xF4, 0xF6),
        BorderColor = InputBorder, Radius = 8,
    };

    /// <summary>탭·종류 선택 버튼의 켜짐/꺼짐 모양.</summary>
    public static void SetToggle(Button b, bool on)
    {
        b.BackColor = on ? Navy : Color.White;
        b.ForeColor = on ? Color.White : TextSecondary;
        b.Font = Font(10f, on);
        if (b is RoundButton rb)
        {
            rb.BorderColor = on ? Navy : InputBorder;
            rb.HoverColor = on ? Navy : Rgb(0xF3, 0xF4, 0xF6);
        }
    }

    /// <summary>글자 폭에 맞춰 버튼 너비를 정한다(좌우 여백 포함, 최소 너비).</summary>
    public static void FitWidth(Button b, int padding = 36, int min = 72)
    {
        var size = TextRenderer.MeasureText(b.Text, Font(b.Font.Size, true));
        b.Width = Math.Max(min, size.Width + padding);
    }

    public static GraphicsPath RoundedPath(Rectangle r, int radius) => RoundedPath((RectangleF)r, radius);

    public static GraphicsPath RoundedPath(RectangleF r, float radius)
    {
        var path = new GraphicsPath();
        if (radius <= 0) { path.AddRectangle(r); return path; }
        float d = Math.Min(radius * 2, Math.Min(r.Width, r.Height));
        path.AddArc(r.X, r.Y, d, d, 180, 90);
        path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }

    /// <summary>부모 쪽으로 올라가며 실제 바탕색을 찾는다(둥근 모서리 바깥을 칠할 때).</summary>
    public static Color BackOf(Control? c)
    {
        for (var p = c; p is not null; p = p.Parent)
        {
            if (p is Card card) return card.FillColor;
            if (p.BackColor.A == 255) return p.BackColor;
        }
        return PageBg;
    }

    public static Label PageHeader(string title)
        => new() { Text = title, Font = PageTitle(), ForeColor = TextPrimary, Dock = DockStyle.Top, Height = 52, TextAlign = ContentAlignment.MiddleLeft };

    /// <summary>표 공통 모양: 밝은 머리글, 넉넉한 줄 높이, 옅은 가로선.</summary>
    public static void StyleGrid(DataGridView grid)
    {
        grid.BackgroundColor = CardBg;
        grid.BorderStyle = BorderStyle.None;
        grid.EnableHeadersVisualStyles = false;
        grid.ColumnHeadersBorderStyle = DataGridViewHeaderBorderStyle.None;
        var h = grid.ColumnHeadersDefaultCellStyle;
        h.BackColor = Subtle;
        h.ForeColor = TextSecondary;
        h.SelectionBackColor = Subtle;
        h.SelectionForeColor = TextSecondary;
        h.Font = Font(9.5f, true);
        h.Alignment = DataGridViewContentAlignment.MiddleCenter;
        h.Padding = new Padding(8, 0, 8, 0);
        grid.ColumnHeadersHeight = 40;
        grid.ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.DisableResizing;
        grid.RowTemplate.Height = 38;
        grid.GridColor = Rgb(0xEE, 0xF0, 0xF3);
        grid.DefaultCellStyle.Font = Body();
        grid.DefaultCellStyle.ForeColor = TextPrimary;
        grid.DefaultCellStyle.Padding = new Padding(8, 0, 8, 0);
        grid.DefaultCellStyle.SelectionBackColor = AccentSoft;
        grid.DefaultCellStyle.SelectionForeColor = TextPrimary;
        grid.RowHeadersVisible = false;
        grid.CellBorderStyle = DataGridViewCellBorderStyle.SingleHorizontal;
    }

    /// <summary>표를 둥근 흰 카드 안에 넣는다.</summary>
    public static Card InCard(Control content, Padding? padding = null)
    {
        var card = new Card { Dock = DockStyle.Fill, Padding = padding ?? new Padding(8, 8, 8, 8), Margin = new Padding(0) };
        content.Dock = DockStyle.Fill;
        card.Controls.Add(content);
        return card;
    }
}

/// <summary>흰 바탕에 옅은 테두리와 둥근 모서리를 가진 카드 패널.</summary>
internal class Card : Panel
{
    public int Radius { get; set; } = 12;

    private Color _fill = AppStyle.CardBg;

    /// <summary>카드 채움색(기본 흰색). 바꾸면 자식 컨트롤 바탕도 같이 바뀐다.</summary>
    public Color FillColor
    {
        get => _fill;
        set { _fill = value; BackColor = value; Invalidate(); }
    }

    /// <summary>테두리색(기본 연회색).</summary>
    public Color EdgeColor { get; set; } = AppStyle.CardBorder;

    public Card()
    {
        // 자식 컨트롤(라벨 등)이 카드 색을 상속하도록 같은 색으로 둔다.
        // 모서리 바깥(둥근 부분)은 OnPaint에서 부모(페이지) 색으로 지운다.
        BackColor = AppStyle.CardBg;
        Padding = new Padding(20);
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer
            | ControlStyles.ResizeRedraw | ControlStyles.UserPaint, true);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.Clear(AppStyle.BackOf(Parent));
        var rect = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
        using var path = AppStyle.RoundedPath(rect, Radius);
        using var fill = new SolidBrush(FillColor);
        using var pen = new Pen(EdgeColor);
        g.FillPath(fill, path);
        g.DrawPath(pen, path);
    }
}

/// <summary>
/// 둥근 버튼(직접 그림). BackColor·ForeColor·BorderColor·HoverColor로 모양을 정한다.
/// 기존 Button 대신 쓰므로 Click·Enabled·Text 등은 그대로 동작한다.
/// </summary>
internal sealed class RoundButton : Button
{
    private bool _hover, _down;

    public int Radius { get; set; } = 8;
    public Color BorderColor { get; set; } = Color.Empty;
    public Color HoverColor { get; set; } = Color.Empty;

    public RoundButton()
    {
        FlatStyle = FlatStyle.Flat;
        FlatAppearance.BorderSize = 0;
        Cursor = Cursors.Hand;
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint
            | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
    }

    protected override void OnMouseEnter(EventArgs e) { _hover = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { _hover = false; _down = false; Invalidate(); base.OnMouseLeave(e); }
    protected override void OnMouseDown(MouseEventArgs e) { _down = true; Invalidate(); base.OnMouseDown(e); }
    protected override void OnMouseUp(MouseEventArgs e) { _down = false; Invalidate(); base.OnMouseUp(e); }
    protected override void OnEnabledChanged(EventArgs e) { Invalidate(); base.OnEnabledChanged(e); }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.Clear(AppStyle.BackOf(Parent));

        var fill = BackColor;
        if (!Enabled) fill = Blend(BackColor, Color.White, 0.45f);
        else if (_down) fill = Blend(HoverColor.IsEmpty ? BackColor : HoverColor, Color.Black, 0.06f);
        else if (_hover && !HoverColor.IsEmpty) fill = HoverColor;

        var rect = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
        using (var path = AppStyle.RoundedPath(rect, Radius))
        {
            using (var b = new SolidBrush(fill)) g.FillPath(b, path);
            if (!BorderColor.IsEmpty)
                using (var p = new Pen(Enabled ? BorderColor : Blend(BorderColor, Color.White, 0.4f))) g.DrawPath(p, path);
        }

        var fore = Enabled ? ForeColor : Blend(ForeColor, fill, 0.5f);
        TextRenderer.DrawText(g, Text, Font, new Rectangle(Padding.Left, 0, Width - Padding.Horizontal, Height), fore,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis);
    }

    private static Color Blend(Color a, Color b, float t) => Color.FromArgb(
        (int)(a.R + (b.R - a.R) * t), (int)(a.G + (b.G - a.G) * t), (int)(a.B + (b.B - a.B) * t));
}

/// <summary>둥근 상태 배지(예: 준비됨 / 설정 필요). 글자 길이에 맞춰 크기가 정해진다.</summary>
internal sealed class Pill : Control
{
    public Color FillColor { get; set; } = AppStyle.Subtle;

    public Pill()
    {
        Font = AppStyle.Font(9.5f, true);
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint
            | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
    }

    public void Set(string text, Color fore, Color fill)
    {
        Text = text; ForeColor = fore; FillColor = fill;
        var s = TextRenderer.MeasureText(text, Font);
        Size = new Size(s.Width + 22, s.Height + 10);
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.Clear(AppStyle.BackOf(Parent));
        using var path = AppStyle.RoundedPath(new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f), Height / 2f);
        using (var b = new SolidBrush(FillColor)) g.FillPath(b, path);
        TextRenderer.DrawText(g, Text, Font, ClientRectangle, ForeColor,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine);
    }
}

/// <summary>
/// 둥근 테두리 입력칸. 안쪽 TextBox(<see cref="Box"/>)는 테두리 없이 넣고, 포커스가 오면 테두리를 파랗게 한다.
/// </summary>
internal sealed class InputBox : Card
{
    public TextBox Box { get; }

    public InputBox(TextBox box)
    {
        Box = box;
        Radius = 8;
        EdgeColor = AppStyle.InputBorder;
        Height = 38;
        Padding = new Padding(10, 9, 10, 4);
        box.BorderStyle = BorderStyle.None;
        box.Dock = DockStyle.Fill;
        box.Margin = new Padding(0);
        Controls.Add(box);
        box.GotFocus += (_, _) => { EdgeColor = AppStyle.Accent; Invalidate(); };
        box.LostFocus += (_, _) => { EdgeColor = AppStyle.InputBorder; Invalidate(); };
        box.ReadOnlyChanged += (_, _) => SyncFill();
        box.EnabledChanged += (_, _) => SyncFill();
        Click += (_, _) => box.Focus();
        SyncFill();
    }

    private void SyncFill()
    {
        var fill = Box.ReadOnly || !Box.Enabled ? AppStyle.Subtle : AppStyle.CardBg;
        FillColor = fill;
        Box.BackColor = fill;
    }
}
