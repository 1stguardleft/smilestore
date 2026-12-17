namespace SmileStore.App.Controls;

/// <summary>
/// 풍선 글. WinForms ToolTip 대신 AntdUI 풍선(AntdUI.Tooltip)을 띄운다(2026-12-17 사용자 요청 : 다른 요소도 AntdUI로).
/// 쓰는 법은 ToolTip과 비슷하게 맞춤 : SetToolTip(마우스 올리면), Show(그 자리에 바로), Hide.
/// 풍선이 남지 않게(2026-12-16) 마우스가 떠나거나 누르거나 휠을 굴리면 닫고, AutoPopDelay 뒤에는 저절로 닫는다.
/// 풍선 창은 포커스를 가져가지 않는다(입력 중인 칸 그대로, 2026-12-17 확인).
/// </summary>
internal sealed class AntTip : IDisposable
{
    private readonly Dictionary<Control, string> _texts = new();
    private readonly System.Windows.Forms.Timer _delay = new();
    private readonly System.Windows.Forms.Timer _pop = new();
    private Form? _open;
    private Control? _hover;
    private bool _disposed;

    /// <summary>마우스를 올린 뒤 뜨기까지(ms).</summary>
    public int InitialDelay { get; set; } = 500;

    /// <summary>뜬 뒤 저절로 닫히기까지(ms). 0이면 저절로 닫지 않음.</summary>
    public int AutoPopDelay { get; set; } = 8000;

    /// <summary>풍선이 칸의 어느 쪽에 뜨는지(화살표 방향).</summary>
    public AntdUI.TAlign Align { get; set; } = AntdUI.TAlign.Bottom;

    public Font Font { get; set; } = AppStyle.Font(10f);

    public AntTip()
    {
        _delay.Tick += (_, _) =>
        {
            _delay.Stop();
            if (_hover is { IsDisposed: false } c && _texts.TryGetValue(c, out var t) && c.Visible
                && c.ClientRectangle.Contains(c.PointToClient(Cursor.Position)))
                Open(c, t, null);
        };
        _pop.Tick += (_, _) => Hide();
    }

    /// <summary>마우스를 올리면 뜨는 글. null·빈 글이면 뺀다.</summary>
    public void SetToolTip(Control c, string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            _texts.Remove(c);
            if (_hover == c) Hide();
            return;
        }
        bool first = !_texts.ContainsKey(c);
        _texts[c] = text;
        if (!first) return;
        c.MouseEnter += (_, _) => { _hover = c; Hide(); _delay.Interval = Math.Max(1, InitialDelay); _delay.Start(); };
        c.MouseLeave += (_, _) => { if (_hover == c) { _hover = null; _delay.Stop(); Hide(); } };
        c.MouseDown += (_, _) => { _delay.Stop(); Hide(); };
        c.MouseWheel += (_, _) => { _delay.Stop(); Hide(); };
        c.Disposed += (_, _) => { _texts.Remove(c); if (_hover == c) { _hover = null; Hide(); } };
    }

    public string GetToolTip(Control c) => _texts.TryGetValue(c, out var t) ? t : "";

    /// <summary>c 위의 (x, y) 자리에 바로 띄운다. duration ms 뒤 닫힘(0이면 AutoPopDelay).</summary>
    public void Show(string text, Control c, int x, int y, int duration = 0) =>
        Open(c, text, new Rectangle(x, y, 1, 1), duration);

    public void Show(string text, Control c, Point at, int duration = 0) => Show(text, c, at.X, at.Y, duration);

    /// <summary>c 안의 rect 칸에 붙여 띄운다.</summary>
    public void Show(string text, Control c, Rectangle rect, int duration = 0) => Open(c, text, rect, duration);

    /// <summary>떠 있는 풍선을 닫는다(어느 칸이든).</summary>
    public void Hide()
    {
        _pop.Stop();
        var f = _open;
        _open = null;
        if (f is { IsDisposed: false })
        {
            try { f.Close(); } catch { /* 이미 닫히는 중 */ }
        }
    }

    public void Hide(Control _) => Hide();

    public void RemoveAll()
    {
        _texts.Clear();
        _hover = null;
        Hide();
    }

    private void Open(Control c, string text, Rectangle? rect, int duration = 0)
    {
        if (_disposed || c.IsDisposed || !c.IsHandleCreated) return;
        Hide();
        try
        {
            var cfg = new AntdUI.Tooltip.Config(c, text) { ArrowAlign = Align, Font = Font };
            if (rect is { } r) cfg.Offset = r;
            _open = AntdUI.Tooltip.open(cfg);
        }
        catch
        {
            _open = null;   // 풍선이 안 떠도 작업은 계속
            return;
        }
        int ms = duration > 0 ? duration : AutoPopDelay;
        if (ms > 0) { _pop.Interval = ms; _pop.Start(); }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        RemoveAll();
        _delay.Dispose();
        _pop.Dispose();
    }
}
