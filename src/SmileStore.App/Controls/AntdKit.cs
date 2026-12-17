namespace SmileStore.App.Controls;

/// <summary>
/// AntdUI 공통 설정·부품(2026-12-11 시험 도입: 설정·일정산 화면).
/// AntdUI 기본 파랑 대신 앱 주 색(딥 파인 그린)을 쓰고, 카드 모양을 한 곳에서 맞춘다.
/// </summary>
internal static class AntdKit
{
    private static bool _themed;

    /// <summary>AntdUI 색을 앱 색에 맞춘다(AntdUI 컨트롤에만 영향, 여러 번 불러도 한 번만 적용).</summary>
    public static void EnsureTheme()
    {
        if (_themed) return;
        _themed = true;
        // 글자를 ClearType으로 (2026-12-17 사용자 요청 : AntdUI로 바꾼 뒤 글자가 흐림). AntdUI 기본은 흑백 안티앨리어싱이라
        // 일반 WinForms 글자(ClearType)보다 얇고 흐리게 보였음
        AntdUI.Config.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
        AntdUI.Style.Set(AntdUI.Colour.Primary, AppStyle.Pine);
        AntdUI.Style.Set(AntdUI.Colour.PrimaryHover, AppStyle.PineHover);
        AntdUI.Style.Set(AntdUI.Colour.PrimaryActive, AppStyle.PineHover);
        AntdUI.Style.Set(AntdUI.Colour.PrimaryBg, AppStyle.PineSoft);
        AntdUI.Style.Set(AntdUI.Colour.BorderColor, AppStyle.InputBorder);
        AntdUI.Style.Set(AntdUI.Colour.Text, AppStyle.TextPrimary);
        // AntdUI 기본 글자(달력 요일·연월 등)는 중국어라 한국어로 바꾼다
        AntdUI.Localization.DefaultLanguage = "ko-KR";
        AntdUI.Localization.Provider = new Korean();
    }

    /// <summary>AntdUI가 요청하는 글자 키 → 한국어. 모르는 키는 null(AntdUI 기본값).</summary>
    private sealed class Korean : AntdUI.ILocalization
    {
        private static readonly Dictionary<string, string> Map = new()
        {
            ["Mon"] = "월", ["Tue"] = "화", ["Wed"] = "수", ["Thu"] = "목", ["Fri"] = "금", ["Sat"] = "토", ["Sun"] = "일",
            ["YearFormat"] = "yyyy년", ["MonthFormat"] = "M월",
            ["OK"] = "확인", ["Cancel"] = "취소", ["ToDay"] = "오늘", ["Now"] = "지금",
        };
        public string? GetLocalizedString(string key) => Map.TryGetValue(key, out var v) ? v : null;
    }

    /// <summary>흰 바탕·옅은 테두리·둥근 모서리 카드. 안에 넣는 레이아웃은 <see cref="CardLayout"/>로 바탕을 흰색으로 맞춘다.</summary>
    public static AntdUI.Panel Card(int height, Padding padding) => new()
    {
        Height = height, Margin = new Padding(0, 0, 0, 14), Padding = padding,
        Radius = 12, Back = AppStyle.CardBg, BorderWidth = 1, BorderColor = AppStyle.CardBorder,
    };

    /// <summary>카드 안 레이아웃. 바탕을 카드색(흰색)으로 칠해 직접 그리는 부품(배지 등)이 올바른 바탕색을 쓰게 한다.</summary>
    public static TableLayoutPanel CardLayout(int columns, int rows = 0) => new()
    {
        Dock = DockStyle.Fill, ColumnCount = columns, RowCount = rows, Margin = new Padding(0), BackColor = AppStyle.CardBg,
    };

    /// <summary>흰 바탕 보조 버튼.</summary>
    public static AntdUI.Button Secondary(string text) => new()
    {
        Text = text, Radius = 8, Font = AppStyle.Font(10f), WaveSize = 0, BorderWidth = 1,
    };

    /// <summary>주 실행 버튼(딥 파인 그린).</summary>
    public static AntdUI.Button Primary(string text) => new()
    {
        Text = text, Type = AntdUI.TTypeMini.Primary, Radius = 10, Font = AppStyle.Font(11.5f, true), WaveSize = 0,
    };

    /// <summary>상태 배지(준비됨·설정 필요 등).</summary>
    public static AntdUI.Tag Tag() => new()
    {
        AutoSize = true, Radius = 12, Font = AppStyle.Font(9.5f, true), Padding = new Padding(8, 4, 8, 4),
    };

    /// <summary>입력칸(둥근 테두리). TextBox 대신.</summary>
    public static AntdUI.Input Input(string? placeholder = null, float size = 10.5f) => new()
    {
        Font = AppStyle.Font(size), Radius = 8, Height = 40, PlaceholderText = placeholder ?? "",
    };

    /// <summary>체크 칸. CheckBox 대신.</summary>
    public static AntdUI.Checkbox Check(string text, float size = 10f) => new()
    {
        Text = text, AutoSize = true, Font = AppStyle.Font(size), ForeColor = AppStyle.TextSecondary,
    };

    /// <summary>글자만 있는 링크 버튼. LinkLabel 대신(2026-12-17). 글자 길이에 맞춰 폭이 정해진다.</summary>
    public static AntdUI.Button Link(string text, Color color, float size = 9.5f, bool bold = false)
    {
        EnsureTheme();
        var b = new AntdUI.Button
        {
            Text = text, IsLink = true, Ghost = true, BorderWidth = 0, WaveSize = 0, Font = AppStyle.Font(size, bold),
            ForeColor = color, ForeHover = color, ForeActive = color, Padding = new Padding(0), Cursor = Cursors.Hand,
        };
        FitLink(b);
        return b;
    }

    /// <summary>링크 버튼 글자를 바꾼 뒤 폭을 맞춘다.</summary>
    public static void FitLink(AntdUI.Button b)
    {
        var sz = TextRenderer.MeasureText(b.Text, b.Font);
        b.Size = new Size(sz.Width + 12, sz.Height + 8);
    }

    /// <summary>고르기 칸. ComboBox(DropDownList) 대신.</summary>
    public static AntdUI.Select Select(int width, float size = 10.5f) => new()
    {
        Font = AppStyle.Font(size), Radius = 8, Size = new Size(width, 40), ListAutoWidth = true,
    };
}

/// <summary>
/// 날짜 고르기(AntdUI.DatePicker). DateTimePicker처럼 <see cref="Value"/>가 늘 날짜를 가진다
/// (사용자가 칸을 지우면 직전 날짜로 되돌림). 글자 모양은 yyyy-MM-dd.
/// </summary>
internal sealed class DateBox : AntdUI.DatePicker
{
    private DateTime _last = DateTime.Today;

    public DateBox(float size = 11f)
    {
        AntdKit.EnsureTheme();
        Format = "yyyy-MM-dd";
        Font = AppStyle.Font(size);
        Radius = 8;
        Size = new Size(150, 38);
        base.Value = _last;
        ValueChanged += (_, _) =>
        {
            if (base.Value is { } v) _last = v.Date;
            else base.Value = _last;
        };
    }

    /// <summary>고른 날짜(시간 없음). 비어 있으면 직전 날짜.</summary>
    public new DateTime Value
    {
        get => (base.Value ?? _last).Date;
        set { _last = value.Date; base.Value = value.Date; }
    }
}
