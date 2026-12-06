using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace SmileStore.App.Views;

/// <summary>
/// 로그 보기 화면. 사무원이 문제가 생겼을 때 이 화면을 사진 찍어 개발자에게 보내는 용도.
/// logs\yyyy-MM-dd.log 를 날짜별로 골라 보고, 최신 기록이 위, 주의·오류는 색으로 강조한다.
/// 줄을 고르면 아래 칸에 전체 내용(오류 상세 포함)을 보여 준다.
/// </summary>
public sealed partial class LogView : UserControl
{
    private readonly AppHost _host;
    private readonly ComboBox _dates = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 210, Font = AppStyle.Font(11f) };
    private readonly Dictionary<string, Button> _filterButtons = new();
    private readonly DataGridView _grid = new();
    private readonly TextBox _detail = new();
    private readonly Label _count = new() { AutoSize = true, Font = AppStyle.Font(9.5f), ForeColor = AppStyle.Faint, Margin = new Padding(12, 14, 0, 0) };
    private string _filter = "all";
    private List<LogEntry> _entries = [];

    private static readonly Color WarnBg = Color.FromArgb(0xFF, 0xF4, 0xD6);
    private static readonly Color WarnText = Color.FromArgb(0x8A, 0x5A, 0x00);

    private sealed record LogEntry(DateTime Time, string Level, string Message, string Full);

    // AppLog 형식: "yyyy-MM-dd HH:mm:ss  [LEVEL]  메시지" (오류 상세는 다음 줄들에 이어짐)
    [GeneratedRegex(@"^(\d{4}-\d{2}-\d{2} \d{2}:\d{2}:\d{2})  \[(INFO|WARN|ERROR)\]  (.*)$")]
    private static partial Regex LineStart();

    public LogView(AppHost host)
    {
        _host = host;
        BackColor = AppStyle.PageBg;
        Build();
        Load += (_, _) => Reload();
    }

    private void Build()
    {
        var root = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 5, BackColor = AppStyle.PageBg };
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 56));   // 제목
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 56));   // 안내 + 프로그램 정보
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 52));   // 날짜·필터·버튼
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));   // 표
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 170));  // 자세히

        var title = AppStyle.PageHeader("로그");
        title.Dock = DockStyle.Fill;
        root.Controls.Add(title, 0, 0);
        root.Controls.Add(BuildGuide(), 0, 1);
        root.Controls.Add(BuildToolbar(), 0, 2);
        root.Controls.Add(BuildGrid(), 0, 3);
        root.Controls.Add(BuildDetail(), 0, 4);
        Controls.Add(root);
    }

    private Control BuildGuide()
    {
        var flow = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false };
        flow.Controls.Add(new Label
        {
            Text = "문제가 생기면 이 화면을 사진 찍어 개발자에게 보내 주세요. 빨간 줄(오류)을 누르면 아래에 자세한 내용이 나와요.",
            AutoSize = true, Font = AppStyle.Font(10.5f, true), ForeColor = AppStyle.TextPrimary, Margin = new Padding(2, 0, 0, 4),
        });
        flow.Controls.Add(new Label
        {
            Text = ProgramInfo(), AutoSize = true, Font = AppStyle.Font(9.5f), ForeColor = AppStyle.Faint, Margin = new Padding(2, 0, 0, 0),
        });
        return flow;
    }

    /// <summary>사진만 보고도 어느 PC·어느 배포본인지 알 수 있도록 한 줄로 보여 준다.</summary>
    private string ProgramInfo()
    {
        string built = "알 수 없음";
        try
        {
            var exe = Environment.ProcessPath;
            if (!string.IsNullOrEmpty(exe) && File.Exists(exe))
                built = File.GetLastWriteTime(exe).ToString("yyyy-MM-dd HH:mm");
        }
        catch { /* 표시용 */ }
        var mode = _host.IsDevelopment ? "개발 모드" : "운영 모드";
        return $"프로그램 만든 날짜 {built}  ·  컴퓨터 {Environment.MachineName}  ·  {mode}  ·  로그 폴더 {_host.Log.LogDirectory}";
    }

    private Control BuildToolbar()
    {
        var bar = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.LeftToRight, WrapContents = false, Padding = new Padding(0, 6, 0, 0) };

        bar.Controls.Add(new Label { Text = "날짜", AutoSize = true, Font = AppStyle.Font(10.5f, true), Margin = new Padding(2, 10, 8, 0) });
        _dates.Margin = new Padding(0, 5, 18, 0);
        _dates.SelectedIndexChanged += (_, _) => LoadSelectedDate();
        bar.Controls.Add(_dates);

        bar.Controls.Add(FilterButton("all", "전체"));
        bar.Controls.Add(FilterButton("problem", "문제만 보기"));
        bar.Controls.Add(_count);

        bar.Controls.Add(new Panel { Width = 40, Height = 2 }); // 간격

        var refresh = AppStyle.SecondaryButton("새로 고침");
        refresh.AutoSize = false; refresh.Width = 110; refresh.Height = 34; refresh.Margin = new Padding(0, 2, 8, 0);
        refresh.Click += (_, _) => Reload();
        bar.Controls.Add(refresh);

        var folder = AppStyle.SecondaryButton("로그 폴더 열기");
        folder.AutoSize = false; folder.Width = 140; folder.Height = 34; folder.Margin = new Padding(0, 2, 8, 0);
        folder.Click += (_, _) => Ui.OpenFolder(_host.Log.LogDirectory);
        bar.Controls.Add(folder);

        var shots = AppStyle.SecondaryButton("포탈 캡처 보기");
        shots.AutoSize = false; shots.Width = 140; shots.Height = 34; shots.Margin = new Padding(0, 2, 0, 0);
        shots.Click += (_, _) =>
        {
            var dir = Path.Combine(_host.Log.LogDirectory, "portal");
            if (Directory.Exists(dir)) Ui.OpenFolder(dir);
            else Ui.Info(this, "아직 파트너포탈 캡처가 없어요.\n일정산이나 포탈 연결 테스트를 하면 생겨요.");
        };
        bar.Controls.Add(shots);
        return bar;
    }

    private Button FilterButton(string key, string text)
    {
        var b = AppStyle.SecondaryButton(text);
        b.AutoSize = false; b.Width = key == "all" ? 80 : 120; b.Height = 34; b.Margin = new Padding(0, 2, 8, 0);
        b.Click += (_, _) => { _filter = key; FillGrid(); };
        _filterButtons[key] = b;
        return b;
    }

    private Control BuildGrid()
    {
        _grid.Dock = DockStyle.Fill;
        _grid.ReadOnly = true;
        _grid.AllowUserToAddRows = false;
        _grid.AllowUserToDeleteRows = false;
        _grid.AllowUserToResizeRows = false;
        _grid.MultiSelect = false;
        _grid.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
        AppStyle.StyleGrid(_grid);

        _grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "시각", Width = 100, SortMode = DataGridViewColumnSortMode.NotSortable });
        _grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "종류", Width = 70, SortMode = DataGridViewColumnSortMode.NotSortable });
        _grid.Columns.Add(new DataGridViewTextBoxColumn
        {
            HeaderText = "내용", AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill, SortMode = DataGridViewColumnSortMode.NotSortable,
        });
        _grid.Columns[0].DefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleCenter;
        _grid.Columns[1].DefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleCenter;
        _grid.SelectionChanged += (_, _) => ShowDetail();
        return _grid;
    }

    private Control BuildDetail()
    {
        _detail.Dock = DockStyle.Fill;
        _detail.Multiline = true;
        _detail.ReadOnly = true;
        _detail.ScrollBars = ScrollBars.Both;
        _detail.WordWrap = true;
        _detail.BackColor = Color.White;
        _detail.Font = new Font("Consolas", 10f);
        _detail.BorderStyle = BorderStyle.FixedSingle;

        var panel = new Panel { Dock = DockStyle.Fill, Padding = new Padding(0, 8, 0, 0) };
        panel.Controls.Add(_detail);
        panel.Controls.Add(new Label
        {
            Text = "자세히 (위 표에서 줄을 누르세요)", Dock = DockStyle.Top, Height = 24,
            Font = AppStyle.Font(9.5f, true), ForeColor = AppStyle.TextSecondary,
        });
        return panel;
    }

    /// <summary>날짜 목록을 다시 읽는다. 화면을 열 때마다 호출(오늘 기록이 계속 늘어나므로).</summary>
    public void Reload()
    {
        var keep = _dates.SelectedItem as string;
        var dates = new List<string>();
        try
        {
            var dir = _host.Log.LogDirectory;
            if (Directory.Exists(dir))
                dates = Directory.EnumerateFiles(dir, "*.log")
                    .Select(Path.GetFileNameWithoutExtension)
                    .Where(n => n is not null && DateOnly.TryParseExact(n, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _))
                    .Select(n => n!)
                    .OrderByDescending(n => n, StringComparer.Ordinal)
                    .ToList();
        }
        catch (Exception ex)
        {
            _host.Log.Error("로그 목록 읽기", ex);
        }

        _dates.BeginUpdate();
        _dates.Items.Clear();
        foreach (var d in dates) _dates.Items.Add(d);
        _dates.EndUpdate();

        if (dates.Count == 0)
        {
            _entries = [];
            FillGrid();
            return;
        }
        // 같은 날짜를 보고 있었으면 유지, 아니면 가장 최근 날짜
        var idx = keep is not null ? dates.IndexOf(keep) : -1;
        // Items.Clear()로 선택이 -1이 되었으므로 여기서 항상 SelectedIndexChanged → LoadSelectedDate
        _dates.SelectedIndex = idx >= 0 ? idx : 0;
    }

    private void LoadSelectedDate()
    {
        if (_dates.SelectedItem is not string name) return;
        var path = Path.Combine(_host.Log.LogDirectory, name + ".log");
        try
        {
            _entries = Parse(ReadShared(path));
        }
        catch (Exception ex)
        {
            _host.Log.Error($"로그 읽기: {path}", ex);
            _entries = [];
            Ui.Warn(this, $"로그를 읽지 못했습니다.\n\n{ex.Message}");
        }
        FillGrid();
    }

    /// <summary>프로그램이 쓰는 중인 파일도 읽을 수 있게 공유 모드로 연다.</summary>
    private static string ReadShared(string path)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var sr = new StreamReader(fs, new UTF8Encoding(false));
        return sr.ReadToEnd();
    }

    private static List<LogEntry> Parse(string text)
    {
        var list = new List<LogEntry>();
        DateTime time = default; string level = "", message = "";
        var full = new StringBuilder();
        bool open = false;

        void Flush()
        {
            if (open) list.Add(new LogEntry(time, level, message, full.ToString().TrimEnd()));
            full.Clear();
            open = false;
        }

        foreach (var raw in text.Split('\n'))
        {
            var line = raw.TrimEnd('\r');
            var m = LineStart().Match(line);
            if (m.Success)
            {
                Flush();
                time = DateTime.ParseExact(m.Groups[1].Value, "yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
                level = m.Groups[2].Value;
                message = m.Groups[3].Value;
                full.AppendLine(line);
                open = true;
            }
            else if (open && line.Length > 0)
            {
                full.AppendLine(line); // 오류 상세(예외·호출 위치)는 앞 기록에 붙인다
            }
        }
        Flush();
        list.Reverse(); // 최신 기록이 위
        return list;
    }

    private void FillGrid()
    {
        foreach (var (k, b) in _filterButtons)
        {
            bool on = k == _filter;
            b.BackColor = on ? AppStyle.Navy : Color.White;
            b.ForeColor = on ? Color.White : AppStyle.TextPrimary;
            b.Font = AppStyle.Font(10.5f, on);
        }

        var shown = _filter == "problem" ? _entries.Where(e => e.Level != "INFO").ToList() : _entries;
        int errors = _entries.Count(e => e.Level == "ERROR");
        int warns = _entries.Count(e => e.Level == "WARN");
        _count.Text = $"전체 {_entries.Count}건 · 오류 {errors}건 · 주의 {warns}건";

        _grid.SuspendLayout();
        _grid.Rows.Clear();
        foreach (var e in shown)
        {
            var hasMore = e.Full.Contains('\n') ? "  (자세히 ▼)" : "";
            int i = _grid.Rows.Add(e.Time.ToString("HH:mm:ss"), LevelText(e.Level), e.Message + hasMore);
            var row = _grid.Rows[i];
            row.Tag = e;
            if (e.Level == "ERROR")
            {
                row.DefaultCellStyle.BackColor = AppStyle.CheckRedBg;
                row.DefaultCellStyle.ForeColor = AppStyle.CheckRedText;
                row.Cells[1].Style.Font = AppStyle.Font(10f, true);
            }
            else if (e.Level == "WARN")
            {
                row.DefaultCellStyle.BackColor = WarnBg;
                row.DefaultCellStyle.ForeColor = WarnText;
                row.Cells[1].Style.Font = AppStyle.Font(10f, true);
            }
        }
        _grid.ResumeLayout();

        // 맨 위(가장 최근) 줄을 골라 자세히 칸을 채운다
        if (_grid.Rows.Count > 0)
        {
            _grid.ClearSelection();
            _grid.Rows[0].Selected = true;
            _grid.CurrentCell = _grid.Rows[0].Cells[0];
        }
        ShowDetail();
    }

    private void ShowDetail()
    {
        if (_grid.SelectedRows.Count > 0 && _grid.SelectedRows[0].Tag is LogEntry e)
            _detail.Text = e.Full; // AppendLine으로 모았으므로 이미 Windows 줄바꿈
        else
            _detail.Text = _entries.Count == 0 ? "기록이 없어요." : "";
    }

    private static string LevelText(string level) => level switch
    {
        "ERROR" => "오류",
        "WARN" => "주의",
        _ => "정보",
    };
}
