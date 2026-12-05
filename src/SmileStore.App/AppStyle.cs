using System.Drawing.Drawing2D;

namespace SmileStore.App;

/// <summary>
/// 화면 전체의 색상·글꼴·공통 컨트롤을 한곳에서 정의한다.
/// 다크 사이드바 + 오프화이트 콘텐츠 + 둥근 카드/버튼의 모던한 Windows 앱 룩.
/// 상태 색상은 기존 매크로 결과 엑셀과 맞춘다.
/// </summary>
internal static class AppStyle
{
    public const string FontName = "맑은 고딕";
    public const string IconFontName = "Segoe MDL2 Assets"; // Windows 10/11 기본 아이콘 글꼴

    // 사이드바(다크)
    public static readonly Color Sidebar = Rgb(0x1E, 0x26, 0x35);
    public static readonly Color SidebarBrand = Rgb(0x16, 0x1C, 0x29);
    public static readonly Color SidebarText = Rgb(0xE7, 0xEB, 0xF2);
    public static readonly Color SidebarDim = Rgb(0x97, 0xA2, 0xB4);
    public static readonly Color SidebarHover = Rgb(0x28, 0x33, 0x49);
    public static readonly Color SidebarSelected = Rgb(0x2C, 0x3B, 0x57);
    public static readonly Color PillBg = Rgb(0x3A, 0x47, 0x60);

    // 콘텐츠
    public static readonly Color PageBg = Rgb(0xF4, 0xF5, 0xF7);
    public static readonly Color CardBg = Color.White;
    public static readonly Color CardBorder = Rgb(0xE6, 0xE8, 0xEC);
    public static readonly Color TextPrimary = Rgb(0x1F, 0x24, 0x30);
    public static readonly Color TextSecondary = Rgb(0x6B, 0x72, 0x80);

    // 강조·상태
    public static readonly Color Accent = Rgb(0x3B, 0x82, 0xF6);
    public static readonly Color AccentHover = Rgb(0x2E, 0x6F, 0xE0);
    // 주요 실행 색(딥 파인 그린): 청과·"맞으면 초록"과 연결, 기본 SaaS 블루 대신 사용
    public static readonly Color Pine = Rgb(0x1C, 0x6B, 0x4A);
    public static readonly Color PineHover = Rgb(0x17, 0x60, 0x3F);
    public static readonly Color Ready = Rgb(0x2E, 0x7D, 0x32);
    public static readonly Color ReadyBg = Rgb(0xE7, 0xF2, 0xE8);
    public static readonly Color Attn = Rgb(0xB7, 0x79, 0x1F);
    public static readonly Color Problem = Rgb(0xC0, 0x36, 0x2C);
    public static readonly Color Faint = Rgb(0x8A, 0x93, 0xA1);
    public static readonly Color AccentSoft = Rgb(0xE8, 0xF0, 0xFE);
    public static readonly Color CheckRedBg = Rgb(0xFF, 0xE2, 0xE2);
    public static readonly Color CheckRedText = Rgb(0xC0, 0x00, 0x00);
    public static readonly Color OkGreenBg = Rgb(0xE2, 0xEF, 0xDA);
    public static readonly Color OkGreenText = Rgb(0x1E, 0x7A, 0x34);
    public static readonly Color GrayText = Rgb(0x96, 0x96, 0x96);
    public static readonly Color MemoYellow = Rgb(0xFF, 0xF8, 0xCC);
    public static readonly Color Navy = Rgb(0x44, 0x54, 0x6A);

    // 배너
    public static readonly Color DevBannerBg = Rgb(0xFF, 0xEB, 0xAA);
    public static readonly Color DevBannerText = Rgb(0x78, 0x50, 0x00);
    public static readonly Color ProdBannerBg = Rgb(0xE2, 0xEF, 0xDA);
    public static readonly Color ProdBannerText = Rgb(0x1E, 0x7A, 0x34);

    // 글꼴
    public static Font Font(float size, bool bold = false)
        => new(FontName, size, bold ? FontStyle.Bold : FontStyle.Regular);
    public static Font IconFont(float size) => new(IconFontName, size);

    public static Font PageTitle() => Font(19f, true);
    public static Font Section() => Font(13.5f, true);
    public static Font Body() => Font(10.5f);
    public static Font Summary() => Font(13f, true);
    public static Font Small() => Font(9f);

    private static Color Rgb(int r, int g, int b) => Color.FromArgb(r, g, b);

    // ---- 공통 컨트롤 ----

    public static Button PrimaryButton(string text)
    {
        var b = new Button
        {
            Text = text,
            Font = Font(11.5f, true),
            Height = 44,
            FlatStyle = FlatStyle.Flat,
            BackColor = Accent,
            ForeColor = Color.White,
            Cursor = Cursors.Hand,
            Padding = new Padding(14, 0, 14, 0),
        };
        b.FlatAppearance.BorderSize = 0;
        b.FlatAppearance.MouseOverBackColor = AccentHover;
        Rounded(b, 8);
        return b;
    }

    /// <summary>주요 실행 버튼(딥 파인 그린).</summary>
    public static Button PineButton(string text)
    {
        var b = new Button
        {
            Text = text,
            Font = Font(12.5f, true),
            Height = 48,
            FlatStyle = FlatStyle.Flat,
            BackColor = Pine,
            ForeColor = Color.White,
            Cursor = Cursors.Hand,
            Padding = new Padding(18, 0, 18, 0),
        };
        b.FlatAppearance.BorderSize = 0;
        b.FlatAppearance.MouseOverBackColor = PineHover;
        Rounded(b, 10);
        return b;
    }

    public static Button SecondaryButton(string text)
    {
        var b = new Button
        {
            Text = text,
            Font = Font(10.5f),
            Height = 40,
            FlatStyle = FlatStyle.Flat,
            BackColor = Color.White,
            ForeColor = TextPrimary,
            Cursor = Cursors.Hand,
            Padding = new Padding(12, 0, 12, 0),
        };
        b.FlatAppearance.BorderColor = Rgb(0xD5, 0xD9, 0xDF);
        b.FlatAppearance.BorderSize = 1;
        b.FlatAppearance.MouseOverBackColor = Rgb(0xF2, 0xF4, 0xF7);
        Rounded(b, 8);
        return b;
    }

    /// <summary>컨트롤에 둥근 모서리 Region을 적용한다(크기 변경 시 갱신).</summary>
    public static void Rounded(Control c, int radius)
    {
        void Apply()
        {
            if (c.Width <= 0 || c.Height <= 0) return;
            using var path = RoundedPath(new Rectangle(0, 0, c.Width, c.Height), radius);
            c.Region = new Region(path);
        }
        c.HandleCreated += (_, _) => Apply();
        c.SizeChanged += (_, _) => Apply();
        Apply();
    }

    public static GraphicsPath RoundedPath(Rectangle r, int radius)
    {
        int d = radius * 2;
        var path = new GraphicsPath();
        if (radius <= 0) { path.AddRectangle(r); return path; }
        path.AddArc(r.X, r.Y, d, d, 180, 90);
        path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }

    public static Label PageHeader(string title)
        => new() { Text = title, Font = PageTitle(), ForeColor = TextPrimary, Dock = DockStyle.Top, Height = 56, TextAlign = ContentAlignment.MiddleLeft };

    public static void StyleGrid(DataGridView grid)
    {
        grid.BackgroundColor = CardBg;
        grid.BorderStyle = BorderStyle.None;
        grid.EnableHeadersVisualStyles = false;
        grid.ColumnHeadersDefaultCellStyle.BackColor = Navy;
        grid.ColumnHeadersDefaultCellStyle.ForeColor = Color.White;
        grid.ColumnHeadersDefaultCellStyle.Font = Font(10f, true);
        grid.ColumnHeadersDefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleCenter;
        grid.ColumnHeadersHeight = 36;
        grid.ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.DisableResizing;
        grid.RowTemplate.Height = 30;
        grid.GridColor = Rgb(0xEC, 0xEE, 0xF1);
        grid.DefaultCellStyle.Font = Body();
        grid.DefaultCellStyle.SelectionBackColor = AccentSoft;
        grid.DefaultCellStyle.SelectionForeColor = TextPrimary;
        grid.RowHeadersVisible = false;
        grid.CellBorderStyle = DataGridViewCellBorderStyle.SingleHorizontal;
    }
}

/// <summary>흰 바탕에 옅은 테두리와 둥근 모서리를 가진 카드 패널.</summary>
internal sealed class Card : Panel
{
    public int Radius { get; set; } = 12;

    /// <summary>카드 채움색(기본 흰색). 요약 강조 카드 등에서 연한 색으로 바꿀 수 있다.</summary>
    public Color FillColor { get; set; } = AppStyle.CardBg;

    /// <summary>테두리색(기본 연회색).</summary>
    public Color EdgeColor { get; set; } = AppStyle.CardBorder;

    public Card()
    {
        // 자식 컨트롤(라벨 등)이 카드 흰색을 상속하도록 흰색으로 둔다.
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
        g.Clear(Parent?.BackColor ?? AppStyle.PageBg);
        var rect = new Rectangle(0, 0, Width - 1, Height - 1);
        using var path = AppStyle.RoundedPath(rect, Radius);
        using var fill = new SolidBrush(FillColor);
        using var pen = new Pen(EdgeColor);
        g.FillPath(fill, path);
        g.DrawPath(pen, path);
    }
}
