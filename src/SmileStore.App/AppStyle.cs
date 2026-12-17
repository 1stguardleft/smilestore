using System.Drawing.Drawing2D;

namespace SmileStore.App;

/// <summary>
/// 화면 전체의 색상·글꼴·공통 컨트롤을 한곳에서 정의한다.
/// 밝은 사이드바 + 옅은 회색 콘텐츠 + 둥근 카드/버튼 (UI 정리안 2026-12-11, 디자인 아티팩트 기준).
/// 강조색은 파인 그린 하나, 상태색은 초록(완료)·빨강(확인 필요)·노랑(할 일) 셋만 쓴다.
/// 둥근 모양은 모두 직접 그려(안티앨리어싱) 모서리가 계단처럼 깨지지 않게 한다.
/// </summary>
internal static class AppStyle
{
    public const string FontName = "맑은 고딕";
    public const string IconFontName = "Segoe MDL2 Assets"; // Windows 10/11 기본 아이콘 글꼴

    // 사이드바(밝게)
    public static readonly Color Sidebar = Color.White;
    public static readonly Color SidebarBorder = Rgb(0xE4, 0xE7, 0xEB);
    public static readonly Color SidebarText = Rgb(0x3F, 0x46, 0x52);
    public static readonly Color SidebarSelectedText = Rgb(0x14, 0x55, 0x3A);
    public static readonly Color SidebarSection = Rgb(0x6B, 0x72, 0x80);
    public static readonly Color SidebarHover = Rgb(0xF1, 0xF3, 0xF2);
    public static readonly Color SidebarSelected = Rgb(0xE8, 0xF3, 0xED);

    // 콘텐츠
    public static readonly Color PageBg = Rgb(0xF4, 0xF5, 0xF3);
    public static readonly Color CardBg = Color.White;
    public static readonly Color CardBorder = Rgb(0xE4, 0xE7, 0xEB);
    public static readonly Color InputBorder = Rgb(0xD6, 0xDA, 0xE0);
    public static readonly Color Divider = Rgb(0xEE, 0xF0, 0xF2);
    public static readonly Color TextPrimary = Rgb(0x1F, 0x24, 0x30);
    public static readonly Color TextSecondary = Rgb(0x5F, 0x67, 0x75);
    public static readonly Color Faint = Rgb(0x6B, 0x72, 0x80);    // 작은 글씨도 흰 바탕에서 읽히는 회색
    public static readonly Color Subtle = Rgb(0xF3, 0xF4, 0xF6);   // 표 머리글·읽기 전용 칸
    public static readonly Color Info = Rgb(0x2B, 0x6C, 0xB0);     // 일정(세무)·토요일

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
    public static readonly Color Attn = Rgb(0x8A, 0x53, 0x00);
    public static readonly Color AttnBg = Rgb(0xFF, 0xFB, 0xF0);
    public static readonly Color AttnBorder = Rgb(0xF3, 0xDF, 0xAE);
    public static readonly Color AttnBadgeBg = Rgb(0xFE, 0xF3, 0xD7);
    public static readonly Color Problem = Rgb(0xC0, 0x36, 0x2C);
    public static readonly Color CheckRedBg = Rgb(0xFE, 0xF0, 0xF0);
    public static readonly Color CheckRedBorder = Rgb(0xF5, 0xC9, 0xC9);
    public static readonly Color CheckRedText = Rgb(0xB4, 0x23, 0x18);
    public static readonly Color OkGreenBg = Rgb(0xE9, 0xF5, 0xEC);
    public static readonly Color OkGreenBorder = Rgb(0xC3, 0xE2, 0xCB);
    public static readonly Color OkGreenText = Rgb(0x1E, 0x7A, 0x46);
    public static readonly Color GrayText = Rgb(0x96, 0x96, 0x96);
    public static readonly Color MemoYellow = Rgb(0xFF, 0xFB, 0xEB);
    public static readonly Color Navy = Rgb(0x1F, 0x24, 0x30);       // 선택된 탭(진한 먹색)

    // 배너
    public static readonly Color DevBannerBg = Rgb(0xFE, 0xF3, 0xC7);
    public static readonly Color DevBannerText = Rgb(0x85, 0x4D, 0x0E);
    public static readonly Color ProdBannerBg = Rgb(0xE2, 0xEF, 0xDA);
    public static readonly Color ProdBannerText = Rgb(0x1E, 0x7A, 0x34);

    // 글꼴 (같은 크기·굵기는 한 번만 만들어 재사용)
    // 크기는 "100% 화면 기준 pt"로 받아 픽셀 단위 글꼴로 만든다(pt × 4/3 = px).
    // 화면 배율(125%·150%)에서도 글자가 커지지 않아, 픽셀로 정한 칸·버튼 크기와 맞고 잘리지 않는다(2026-12-11).
    private const float PtToPx = 96f / 72f;
    private static readonly Dictionary<(float, bool), Font> FontCache = new();
    public static Font Font(float size, bool bold = false)
    {
        lock (FontCache)
        {
            if (!FontCache.TryGetValue((size, bold), out var f))
                FontCache[(size, bold)] = f = new Font(FontName, size * PtToPx, bold ? FontStyle.Bold : FontStyle.Regular, GraphicsUnit.Pixel);
            return f;
        }
    }
    public static Font IconFont(float size) => new(IconFontName, size * PtToPx, FontStyle.Regular, GraphicsUnit.Pixel);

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

    // 글씨 단계: 페이지 제목 19.5 / 섹션 12.5 / 본문 10.5 / 보조 9.5 / 작은 글씨 9
    public static Font PageTitle() => Font(19.5f, true);
    public static Font Section() => Font(12.5f, true);
    public static Font Body() => Font(10.5f);
    public static Font Summary() => Font(13f, true);
    public static Font Small() => Font(9f);

    private static Color Rgb(int r, int g, int b) => Color.FromArgb(r, g, b);

    // ---- 공통 컨트롤 ----

    // 버튼은 AntdUI.Button (2026-12-11 AntdUI 전환). 색은 AntdKit.EnsureTheme에서 앱 색(Pine)으로 맞춤.

    /// <summary>보조 강조 버튼(파랑). 화면에서는 주로 Pine을 쓰고, 이것은 예비용.</summary>
    public static AntdUI.Button PrimaryButton(string text) => new()
    {
        Text = text, Font = Font(11f, true), Height = 42, Radius = 8, WaveSize = 0,
        BackColor = Accent, BackHover = AccentHover, BackActive = AccentHover, ForeColor = Color.White,
    };

    /// <summary>주요 실행 버튼(딥 파인 그린).</summary>
    public static AntdUI.Button PineButton(string text)
    {
        SmileStore.App.Controls.AntdKit.EnsureTheme();
        return new() { Text = text, Type = AntdUI.TTypeMini.Primary, Font = Font(11.5f, true), Height = BtnBig, Radius = 10, WaveSize = 0 };
    }

    /// <summary>지우기처럼 되돌리기 어려운 일 버튼(빨간 바탕 + 흰 글씨).</summary>
    public static AntdUI.Button DangerButton(string text)
    {
        SmileStore.App.Controls.AntdKit.EnsureTheme();
        return new() { Text = text, Type = AntdUI.TTypeMini.Error, Font = Font(10.5f, true), Height = BtnNormal, Radius = 8, WaveSize = 0, ForeColor = Color.White };
    }

    /// <summary>흰 바탕 + 옅은 테두리 버튼.</summary>
    public static AntdUI.Button SecondaryButton(string text)
    {
        SmileStore.App.Controls.AntdKit.EnsureTheme();
        return new() { Text = text, Font = Font(10.5f), Height = BtnNormal, Radius = 8, WaveSize = 0, BorderWidth = 1, ForeColor = TextPrimary };
    }

    /// <summary>탭·종류 선택 버튼의 켜짐/꺼짐 모양.</summary>
    public static void SetToggle(AntdUI.Button b, bool on)
    {
        b.DefaultBack = on ? Navy : Color.White;
        b.DefaultBorderColor = on ? Navy : InputBorder;
        b.BackHover = on ? Navy : null;
        b.BackActive = on ? Navy : null;
        b.ForeColor = on ? Color.White : TextSecondary;
        b.ForeHover = on ? Color.White : null;
        b.Font = Font(10f, on);
    }

    /// <summary>글자 폭에 맞춰 버튼 너비를 정한다(좌우 여백 포함, 최소 너비).</summary>
    public static void FitWidth(Control b, int padding = 36, int min = 72)
    {
        // b.Font는 이미 픽셀 단위 글꼴이라 그대로 잰다(예전에는 크기를 pt로 다시 넘겨 1.33배 넓게 쟀음, UI 점검 2026-12-15)
        var f = b.Font;
        using var bold = f.Bold ? null : new Font(f, FontStyle.Bold);   // 굵게 바뀌어도 잘리지 않게 굵은 글꼴로 잰다
        var size = TextRenderer.MeasureText(b.Text, bold ?? f);
        b.Width = Math.Max(min, size.Width + padding);
    }

    public static GraphicsPath RoundedPath(Rectangle r, int radius) => RoundedPath((RectangleF)r, radius);

    public static GraphicsPath RoundedPath(RectangleF r, float radius)
    {
        var path = new GraphicsPath();
        if (r.Width <= 1 || r.Height <= 1) return path;   // 아직 크기가 정해지지 않은 컨트롤(0 크기)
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

    // 버튼 높이는 둘만 쓴다(UI 점검 2026-12-15) : 그 화면의 할 일(초록) 큰 버튼 48 / 나머지 40
    public const int BtnBig = 48, BtnNormal = 40;

    /// <summary>
    /// 모든 화면 공통 머리(UI 점검 2026-12-15) : 큰 제목 → 그 아래 한 줄 설명. 위에서 아래로 쌓는 FlowLayoutPanel을 돌려준다.
    /// 오른쪽 버튼 등은 화면에서 따로 붙인다.
    /// </summary>
    public static FlowLayoutPanel PageHead(string title, string? subtitle)
    {
        var flow = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false, Margin = new Padding(0, 0, 0, 12), BackColor = Color.Transparent };
        flow.Controls.Add(new Label { Text = title, AutoSize = true, Font = PageTitle(), ForeColor = TextPrimary, Margin = new Padding(0, 0, 0, 4) });
        if (!string.IsNullOrEmpty(subtitle))
            flow.Controls.Add(new Label { Text = subtitle, AutoSize = true, Font = Font(10.5f), ForeColor = TextSecondary, Margin = new Padding(1, 0, 0, 0) });
        return flow;
    }

    /// <summary>
    /// 눈에 띄는 색 띠(경고·비상·주의 안내). 글이 길면 줄을 바꾼다(MaximumSize 폭은 부모 크기에 맞춰 화면에서 정함).
    /// kind : "warn"(노랑) / "danger"(빨강) / "ok"(초록) / "info"(파랑 계열 옅은 바탕).
    /// 2026-12-17 : AntdUI 안내 띠(<see cref="NoticeBar"/>)로.
    /// </summary>
    public static NoticeBar NoticeBand(string text, string kind = "warn")
    {
        var (fore, type) = kind switch
        {
            "danger" => (CheckRedText, AntdUI.TType.Error),
            "ok" => (OkGreenText, AntdUI.TType.Success),
            "info" => (Info, AntdUI.TType.Info),
            _ => (Attn, AntdUI.TType.Warn),
        };
        var bar = new NoticeBar { Icon = type, TextColor = fore, Font = Font(11f, true), Margin = new Padding(0, 0, 0, 10), MaximumSize = new Size(1100, 0) };
        bar.Text = text;
        return bar;
    }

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

/// <summary>
/// 흰 바탕에 옅은 테두리와 둥근 모서리를 가진 카드 패널. AntdUI.Panel로 그린다(2026-12-17 사용자 요청 : 모든 요소를 AntdUI로).
/// </summary>
internal class Card : AntdUI.Panel
{
    private Color _fill = AppStyle.CardBg;

    /// <summary>카드 채움색(기본 흰색). 바꾸면 자식 컨트롤 바탕도 같이 바뀐다.</summary>
    public Color FillColor
    {
        get => _fill;
        set { _fill = value; Back = value; BackColor = value; Invalidate(true); }
    }

    /// <summary>테두리색(기본 연회색).</summary>
    public Color EdgeColor
    {
        get => BorderColor ?? AppStyle.CardBorder;
        set { BorderColor = value; Invalidate(); }
    }

    public Card()
    {
        SmileStore.App.Controls.AntdKit.EnsureTheme();
        Radius = 12;
        Shadow = 0;
        BorderWidth = 1;
        BorderColor = AppStyle.CardBorder;
        Back = _fill;
        // 자식 컨트롤(라벨 등)이 카드 색을 상속하도록 같은 색으로 둔다
        BackColor = _fill;
        Padding = new Padding(20);
    }
}

/// <summary>둥근 상태 배지(예: 준비됨 / 설정 필요). AntdUI.Tag로 그리고 글자 길이에 맞춰 크기가 정해진다.</summary>
internal sealed class Pill : AntdUI.Tag
{
    public Pill()
    {
        Font = AppStyle.Font(9.5f, true);
        AutoSize = true;
        Radius = 12;
        BorderWidth = 0;
        Padding = new Padding(8, 3, 8, 3);
    }

    public void Set(string text, Color fore, Color fill)
    {
        Text = text; ForeColor = fore; BackColor = fill;
        Invalidate();
    }
}

/// <summary>
/// AntdUI 안내 띠(AntdUI.Alert) + 줄 바꿈. AntdUI.Alert는 긴 글을 "…"로 자르므로 폭에 맞춰 줄을 나눠 넣고 높이를 맞춘다.
/// AutoSize이면 글 길이만큼(최대 MaximumSize 폭) 넓어진다(예전 색 띠 Label과 같게). 글은 <see cref="Text"/>로 바꾼다.
/// </summary>
internal sealed class NoticeBar : AntdUI.Alert
{
    private string _raw = "";
    private Size _pref = new(100, 42);
    private bool _busy;

    public NoticeBar()
    {
        SmileStore.App.Controls.AntdKit.EnsureTheme();
        AutoSize = true;
        Radius = 8;
        BorderWidth = 1;
    }

    /// <summary>띠 글(줄 바꿈은 저절로, \n은 그대로 줄 바꿈).</summary>
    public new string Text
    {
        get => _raw;
        set { _raw = value ?? ""; Rewrap(); }
    }

    public override Size MaximumSize
    {
        get => base.MaximumSize;
        set { base.MaximumSize = value; Rewrap(); }
    }

    protected override void OnFontChanged(EventArgs e) { base.OnFontChanged(e); Rewrap(); }

    protected override void OnSizeChanged(EventArgs e)
    {
        base.OnSizeChanged(e);
        if (!AutoSize) Rewrap();
    }

    public override Size GetPreferredSize(Size proposedSize) => _pref;

    // 아이콘·여백 : 글 시작은 왼쪽에서 글자 높이의 약 2.5배, 오른쪽 여백 16
    private int TextLeft => (int)(Font.Height * 2.5f);
    private const int RightPad = 18;

    private void Rewrap()
    {
        if (_busy) return;
        _busy = true;
        try
        {
            int box = AutoSize ? (MaximumSize.Width > 0 ? MaximumSize.Width : 1100) : Width;
            int avail = Math.Max(60, box - TextLeft - RightPad);
            var lines = new List<string>();
            int widest = 0;
            foreach (var para in _raw.Replace("\r", "").Split('\n'))
            {
                var cur = "";
                foreach (var word in para.Split(' '))
                {
                    var next = cur.Length == 0 ? word : cur + " " + word;
                    if (cur.Length > 0 && Measure(next) > avail) { lines.Add(cur); widest = Math.Max(widest, Measure(cur)); cur = word; }
                    else cur = next;
                }
                lines.Add(cur);
                widest = Math.Max(widest, Measure(cur));
            }
            base.Text = string.Join("\n", lines);
            int h = lines.Count * Font.Height + 22;
            int w = AutoSize ? Math.Min(box, widest + TextLeft + RightPad) : Width;
            _pref = new Size(w, h);
            if (AutoSize) Size = _pref;
            else if (Height != h) Height = h;
            Invalidate();
        }
        finally { _busy = false; }
    }

    // AntdUI는 GDI+로 그려 TextRenderer보다 조금 넓으므로 6% 여유
    private int Measure(string s) => (int)(TextRenderer.MeasureText(s, Font, Size.Empty, TextFormatFlags.NoPadding).Width * 1.06f);
}

