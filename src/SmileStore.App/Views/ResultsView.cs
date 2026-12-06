using SmileStore.App.Forms;
using SmileStore.Core.DailyClose;
using SmileStore.Core.Excel;
using SmileStore.Core.Reconcile;
using SmileStore.Core.Storage;

namespace SmileStore.App.Views;

/// <summary>
/// 일정산 결과 화면(아티팩트 ② 기준). 셸 안에서 열리며 '일정산으로 돌아가기'로 준비 화면으로 간다.
/// 요약 카드 4개 + 금액 줄 + 필터 탭 + 결과 표(확인 필요 상단·빨강, 확인메모 입력).
/// </summary>
public sealed class ResultsView : UserControl
{
    private readonly AppHost _host;
    private readonly MainForm _shell;
    private readonly DateOnly _date;
    private readonly DailyCloseOutput _output;
    private readonly ReconcileResult _result;
    private readonly CloseRepository _repo;

    private readonly DataGridView _grid = new();
    private readonly Dictionary<string, Button> _filterButtons = new();
    private string _filter = "check";
    private const int MemoCol = 7;

    public ResultsView(AppHost host, MainForm shell, DateOnly date, DailyCloseOutput output)
    {
        _host = host;
        _shell = shell;
        _date = date;
        _output = output;
        _result = output.Result;
        _repo = new CloseRepository(host.Db);
        BackColor = AppStyle.PageBg;

        // 확인 필요 건이 없으면 기본 필터를 전체로
        if (_result.Summary.CheckCount == 0) _filter = "all";

        Build();
        _repo.ApplyMemos(_date, _result.Rows);
        Load += (_, _) => FillGrid();
    }

    private void Build()
    {
        var root = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 7, BackColor = AppStyle.PageBg };
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 44));  // 상단바
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 72));  // 제목
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 98));  // 요약 카드
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 96));  // 금액 카드
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 46));  // 필터
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));  // 표
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 30));  // 하단 안내

        root.Controls.Add(BuildTopBar(), 0, 0);
        root.Controls.Add(BuildHeader(), 0, 1);
        root.Controls.Add(BuildSummary(), 0, 2);
        root.Controls.Add(BuildAmounts(), 0, 3);
        root.Controls.Add(BuildFilter(), 0, 4);
        root.Controls.Add(BuildGrid(), 0, 5);
        root.Controls.Add(BuildBottom(), 0, 6);

        Controls.Add(root);
    }

    private Control BuildTopBar()
    {
        // 검증된 LeftToRight FlowLayoutPanel + 스페이서로 오른쪽 버튼 배치
        var bar = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.LeftToRight, WrapContents = false };

        var back = new Label
        {
            Text = "‹  일정산으로 돌아가기", AutoSize = true, Margin = new Padding(2, 12, 0, 0),
            Font = AppStyle.Font(10.5f), ForeColor = AppStyle.PineHover, Cursor = Cursors.Hand,
        };
        back.Click += (_, _) => _shell.NavigateTo(NavKey.DailyClose);
        bar.Controls.Add(back);

        bar.Controls.Add(new Panel { Width = 470, Height = 2 }); // 스페이서(버튼을 오른쪽으로)

        var memo = AppStyle.SecondaryButton("메모를 엑셀에 반영");
        memo.AutoSize = false; memo.Width = 170; memo.Height = 34; memo.Font = AppStyle.Font(10f); memo.Margin = new Padding(0, 4, 10, 0);
        memo.Click += (_, _) => Ui.RunSafe(this, _host.Log, "메모 엑셀 반영", () =>
        {
            ResultExcelWriter.UpdateMemos(_output.ExcelPath, _result);
            _host.Log.Info($"확인메모 엑셀 반영: {_output.ExcelPath} (메모 {_result.Rows.Count(r => r.Memo.Length > 0)}건)");
            Ui.Info(this, "확인메모를 결과 엑셀에 반영했습니다.");
        });
        bar.Controls.Add(memo);

        var open = AppStyle.PineButton("결과 엑셀 열기");
        open.AutoSize = false; open.Width = 158; open.Height = 34; open.Font = AppStyle.Font(10.5f, true); open.Margin = new Padding(0, 4, 0, 0);
        open.Click += (_, _) => Ui.OpenFile(_output.ExcelPath);
        bar.Controls.Add(open);
        return bar;
    }

    private Control BuildHeader()
    {
        var flow = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, Padding = new Padding(2, 2, 0, 0) };
        flow.Controls.Add(new Label { Text = $"{DateText(_date)} 정산 결과", AutoSize = true, Font = AppStyle.Font(19f, true), ForeColor = AppStyle.TextPrimary, Margin = new Padding(0, 0, 0, 2) });
        var sub = _output.PanmaeDbTime is { } dbt
            ? $"판매박사 DB {dbt:M월 d일 HH:mm} 기준 · 정산한 시각 {_output.RanAt:M월 d일 HH:mm}"
            : $"정산한 시각 {_output.RanAt:M월 d일 HH:mm}";
        flow.Controls.Add(new Label { Text = sub, AutoSize = true, Font = AppStyle.Font(9.5f), ForeColor = AppStyle.Faint });
        return flow;
    }

    private Control BuildSummary()
    {
        var s = _result.Summary;
        var grid = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 4, RowCount = 1 };
        for (int i = 0; i < 4; i++) grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 25));
        grid.Controls.Add(SummaryCard("확인 필요", s.CheckCount, AppStyle.CheckRedText, AppStyle.CheckRedBg), 0, 0);
        grid.Controls.Add(SummaryCard("일치", s.OkCount, AppStyle.Ready, AppStyle.CardBg), 1, 0);
        grid.Controls.Add(SummaryCard("확인 불필요(0원)", s.ZeroCount, AppStyle.Faint, AppStyle.CardBg), 2, 0);
        grid.Controls.Add(SummaryCard("전체", s.Total, AppStyle.TextPrimary, AppStyle.CardBg), 3, 0);
        return grid;
    }

    private Card SummaryCard(string label, int count, Color numColor, Color fill)
    {
        var card = new Card { Dock = DockStyle.Fill, Margin = new Padding(0, 0, 10, 0), Padding = new Padding(16, 10, 10, 8) };
        card.FillColor = fill; card.BackColor = fill;
        if (fill == AppStyle.CheckRedBg) card.EdgeColor = Color.FromArgb(0xF2, 0xC6, 0xC6);
        var flow = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, BackColor = fill };
        flow.Controls.Add(new Label { Text = label, AutoSize = true, Font = AppStyle.Font(9.5f, true), ForeColor = AppStyle.TextSecondary, Margin = new Padding(0, 0, 0, 2) });
        flow.Controls.Add(new Label { Text = $"{count}건", AutoSize = true, Font = AppStyle.Font(22f, true), ForeColor = numColor });
        card.Controls.Add(flow);
        return card;
    }

    /// <summary>금액 카드 3장: 판매박사 합계 · 세븐 합계 · 차이(세븐-판매박사). 차이가 있으면 빨강, 없으면 초록.</summary>
    private Control BuildAmounts()
    {
        var s = _result.Summary;
        bool hasDiff = Math.Round(s.Diff) != 0;

        var grid = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 3, RowCount = 1, Padding = new Padding(0, 10, 0, 0) };
        for (int i = 0; i < 3; i++) grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f / 3));
        grid.Controls.Add(AmountCard("판매박사 합계", "판매박사 판매 전표", s.PanSum, AppStyle.TextPrimary, AppStyle.CardBg, null), 0, 0);
        grid.Controls.Add(AmountCard("세븐 합계", "세븐 입고·반품", s.SevSum, AppStyle.TextPrimary, AppStyle.CardBg, null), 1, 0);
        grid.Controls.Add(hasDiff
            ? AmountCard("차이 (세븐 − 판매박사)", "금액이 맞지 않아요", s.Diff, AppStyle.CheckRedText, AppStyle.CheckRedBg, Color.FromArgb(0xF2, 0xC6, 0xC6))
            : AmountCard("차이 (세븐 − 판매박사)", "금액이 모두 맞아요", s.Diff, AppStyle.OkGreenText, AppStyle.OkGreenBg, Color.FromArgb(0xC5, 0xDD, 0xB8)), 2, 0);
        return grid;
    }

    private static Card AmountCard(string label, string hint, decimal amount, Color numColor, Color fill, Color? edge)
    {
        var card = new Card { Dock = DockStyle.Fill, Margin = new Padding(0, 0, 10, 0), Padding = new Padding(16, 8, 16, 8) };
        card.FillColor = fill; card.BackColor = fill;
        if (edge is { } e) card.EdgeColor = e;

        // 위: 항목 이름(왼쪽) + 짧은 설명(오른쪽), 아래: 금액(오른쪽 정렬, 크게)
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 2, BackColor = fill };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 24));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.Controls.Add(new Label
        {
            Text = label, Dock = DockStyle.Fill, AutoEllipsis = true, TextAlign = ContentAlignment.MiddleLeft,
            Font = AppStyle.Font(9.5f, true), ForeColor = AppStyle.TextSecondary,
        }, 0, 0);
        layout.Controls.Add(new Label
        {
            Text = hint, Dock = DockStyle.Fill, AutoEllipsis = true, TextAlign = ContentAlignment.MiddleRight,
            Font = AppStyle.Font(9f), ForeColor = AppStyle.Faint,
        }, 1, 0);
        var num = new Label
        {
            Text = $"{amount:N0}원", Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleRight,
            Font = AppStyle.Font(18f, true), ForeColor = numColor,
        };
        layout.Controls.Add(num, 0, 1);
        layout.SetColumnSpan(num, 2);
        card.Controls.Add(layout);
        return card;
    }

    private Control BuildFilter()
    {
        var grid = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1 };
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 420));
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));

        var tabs = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.LeftToRight, WrapContents = false };
        tabs.Controls.Add(FilterButton("check", "확인 필요"));
        tabs.Controls.Add(FilterButton("all", "전체"));
        tabs.Controls.Add(FilterButton("ok", "일치"));
        tabs.Controls.Add(FilterButton("zero", "0원"));
        grid.Controls.Add(tabs, 0, 0);

        grid.Controls.Add(new Label
        {
            Text = "빨간 줄은 확인이 필요해요. 원인을 조사해 메모에 적어 주세요.",
            Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleRight,
            Font = AppStyle.Font(9.5f), ForeColor = AppStyle.Faint, Padding = new Padding(0, 0, 4, 0),
        }, 1, 0);
        return grid;
    }

    private Button FilterButton(string key, string text)
    {
        var b = AppStyle.SecondaryButton(text);
        b.AutoSize = false; b.Width = 92; b.Height = 32; b.Margin = new Padding(0, 0, 8, 0);
        b.Click += (_, _) => { _filter = key; FillGrid(); };
        _filterButtons[key] = b;
        return b;
    }

    private Control BuildGrid()
    {
        _grid.Dock = DockStyle.Fill;
        _grid.AllowUserToAddRows = false;
        _grid.AllowUserToDeleteRows = false;
        _grid.SelectionMode = DataGridViewSelectionMode.CellSelect;
        _grid.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.None;
        _grid.EditMode = DataGridViewEditMode.EditOnEnter;
        AppStyle.StyleGrid(_grid);

        string[] headers = ["상태", "점포", "구분", "판매박사", "세븐", "차이", "참고", "확인메모 (원인/조치)"];
        int[] widths = [200, 190, 56, 104, 104, 94, 200, 280]; // 상태: '판매박사 판매 이력 미존재'가 한 줄에 들어가게
        for (int i = 0; i < headers.Length; i++)
        {
            var col = new DataGridViewTextBoxColumn
            {
                HeaderText = headers[i],
                Width = widths[i],
                ReadOnly = i != MemoCol,
                SortMode = DataGridViewColumnSortMode.NotSortable,
                AutoSizeMode = i == MemoCol ? DataGridViewAutoSizeColumnMode.Fill : DataGridViewAutoSizeColumnMode.None,
            };
            if (i is 3 or 4 or 5) col.DefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleRight;
            if (i == 2) col.DefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleCenter;
            if (i is 6 or 7) col.DefaultCellStyle.WrapMode = DataGridViewTriState.True;
            _grid.Columns.Add(col);
        }
        _grid.CellEndEdit += OnMemoEdited;
        return _grid;
    }

    private IEnumerable<ReconcileRow> Filtered() => _filter switch
    {
        "check" => _result.Rows.Where(r => r.Status.NeedsCheck()),
        "ok" => _result.Rows.Where(r => r.Status == ReconcileStatus.일치),
        "zero" => _result.Rows.Where(r => r.Status == ReconcileStatus.확인불필요0원),
        _ => _result.Rows,
    };

    private void FillGrid()
    {
        foreach (var (k, b) in _filterButtons)
        {
            bool on = k == _filter;
            b.BackColor = on ? AppStyle.Navy : Color.White;
            b.ForeColor = on ? Color.White : AppStyle.TextPrimary;
            b.Font = AppStyle.Font(10.5f, on);
        }

        _grid.Rows.Clear();
        foreach (var d in Filtered())
        {
            int idx = _grid.Rows.Add(
                d.Status.ToDisplay(),
                string.IsNullOrEmpty(d.StoreName) ? d.StoreCode : $"{d.StoreName} ({d.StoreCode})",
                d.Kind.ToString(),
                d.PanAmount?.ToString("N0") ?? "",
                d.SevAmount?.ToString("N0") ?? "",
                d.Diff.ToString("N0"),
                d.Note,
                d.Memo);
            var row = _grid.Rows[idx];
            row.Tag = d;
            if (d.Status.NeedsCheck())
            {
                row.DefaultCellStyle.BackColor = AppStyle.CheckRedBg;
                row.Cells[0].Style.ForeColor = AppStyle.CheckRedText;
                row.Cells[0].Style.Font = AppStyle.Font(10f, true);
                row.Cells[MemoCol].Style.BackColor = AppStyle.MemoYellow;
            }
            else if (d.Status == ReconcileStatus.확인불필요0원)
            {
                row.DefaultCellStyle.ForeColor = AppStyle.Faint;
            }
        }
    }

    private void OnMemoEdited(object? sender, DataGridViewCellEventArgs e)
    {
        if (e.ColumnIndex != MemoCol || e.RowIndex < 0) return;
        var row = _grid.Rows[e.RowIndex];
        if (row.Tag is not ReconcileRow d) return;
        var memo = Convert.ToString(row.Cells[MemoCol].Value) ?? "";
        d.Memo = memo;
        Ui.RunSafe(this, _host.Log, "확인메모 저장", () =>
        {
            _repo.SaveMemo(_date, d.StoreCode, d.Kind, memo);
            _host.Log.Info($"확인메모 저장: {_date:yyyy-MM-dd} {d.StoreName}({d.StoreCode}) {d.Kind} — {(memo.Length == 0 ? "(지움)" : memo)}");
        });
    }

    private Control BuildBottom()
    {
        return new Label
        {
            Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft,
            Font = AppStyle.Font(9f), ForeColor = AppStyle.Faint, Padding = new Padding(4, 0, 0, 0),
            Text = $"메모는 자동으로 저장돼요. 같은 날짜를 다시 정산해도 그대로 남아 있어요.   결과 엑셀: 완료 · {_date:yyyy-MM-dd} · {Path.GetFileName(_output.ExcelPath)}",
        };
    }

    private static string DateText(DateOnly d)
    {
        var dow = d.DayOfWeek switch
        {
            DayOfWeek.Monday => "월", DayOfWeek.Tuesday => "화", DayOfWeek.Wednesday => "수",
            DayOfWeek.Thursday => "목", DayOfWeek.Friday => "금", DayOfWeek.Saturday => "토", _ => "일",
        };
        return $"{d.Month}월 {d.Day}일 ({dow})";
    }
}
