using SmileStore.App.Controls;
using SmileStore.App.Forms;
using SmileStore.App.Portal;
using SmileStore.Core.DailyClose;
using SmileStore.Core.DbPull;
using SmileStore.Core.Excel;
using SmileStore.Core.Firebird;
using SmileStore.Core.IO;
using SmileStore.Core.Portal;
using SmileStore.Core.Reconcile;
using SmileStore.Core.Storage;

namespace SmileStore.App.Views;

/// <summary>
/// 일정산 준비·실행 화면(사용자 제공 아티팩트 디자인 기준).
/// 모드바 → 큰 날짜 + 이동 → 전표 확인 안내 → 두 자료 준비 카드 → 실행 버튼.
/// 판매박사 전표는 DB, 세븐 입고/반품은 파트너포탈 자동. 자동이 안 될 때만 엑셀 직접 넣기.
/// 레이아웃은 FlowLayoutPanel/Dock Top + 카드별 2x2 TableLayoutPanel(Anchor=Right) 등 검증된 패턴만 사용.
/// </summary>
public sealed class DailyCloseView : UserControl
{
    private const int W = 980;

    private readonly AppHost _host;
    private readonly MainForm _shell;

    private readonly DateTimePicker _date = new() { Format = DateTimePickerFormat.Custom, CustomFormat = "yyyy-MM-dd", Width = 128, Font = AppStyle.Font(10.5f) };
    private readonly Label _dateBig = new() { AutoSize = true, Font = AppStyle.Font(27f, true), ForeColor = AppStyle.TextPrimary };

    private readonly Label _panCheck = Check();
    private readonly Label _sevCheck = Check();
    private readonly Label _panState = new() { AutoSize = true, Font = AppStyle.Font(11f, true) };
    private readonly Label _sevState = new() { AutoSize = true, Font = AppStyle.Font(11f, true) };
    private readonly Label _panMeta = new() { AutoSize = true, Font = AppStyle.Font(9.5f), ForeColor = AppStyle.Faint };
    private readonly Label _sevMeta = new() { AutoSize = true, Font = AppStyle.Font(9.5f), ForeColor = AppStyle.Faint };
    private readonly Button _connTest = AppStyle.SecondaryButton("연결 테스트");

    private readonly Label _fallbackLink = Link();
    private readonly Label _bottomHint = new() { AutoSize = true, Font = AppStyle.Font(9.5f), ForeColor = AppStyle.Faint };
    private readonly Button _run = AppStyle.PineButton("▶  일정산 실행");

    private bool _useExcel;

    // 진행 상태 카드의 단계 번호
    private const int StepPull = 0, StepPan = 1, StepSev = 2, StepClose = 3;
    private readonly RunProgress _progress = new(
        ["메인 PC DB 가져오기", "판매박사 전표 읽기", "세븐일레븐 자료 내려받기", "대사 · 결과 저장"]) { Width = W, Margin = new Padding(4, 0, 0, 12) };

    public DailyCloseView(AppHost host, MainForm shell)
    {
        _host = host;
        _shell = shell;
        BackColor = AppStyle.PageBg;
        _date.Value = DailyCloseService.DefaultTargetDate().ToDateTime(TimeOnly.MinValue);
        _useExcel = false; // 기본은 자동(DB·포탈). 자동이 안 되면 링크로 엑셀 전환.

        Build();

        _date.ValueChanged += (_, _) => { UpdateHero(); RefreshState(); };
        _connTest.Click += OnConnTest;
        _run.Click += OnRun;
        _fallbackLink.Click += (_, _) => { _useExcel = !_useExcel; RefreshState(); };

        Load += (_, _) => { UpdateHero(); RefreshState(); };
    }

    private void Build()
    {
        var root = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoScroll = true, Padding = new Padding(2, 0, 0, 0) };

        root.Controls.Add(BuildModeBar());
        root.Controls.Add(BuildHero());
        root.Controls.Add(BuildReminder());
        root.Controls.Add(BuildPrepHeader());
        root.Controls.Add(BuildSourceCard(_panCheck, "판매박사 전표",
            "판매박사 DB에서 그날 세븐일레븐 판매 전표를 한꺼번에 가져옵니다. 실행할 때마다 메인 PC DB를 먼저 가져옵니다.", _panMeta, _panState, null));
        root.Controls.Add(BuildSourceCard(_sevCheck, "세븐일레븐 입고 · 반품",
            "코리아세븐 파트너포탈에 자동으로 로그인해 내려받습니다.", _sevMeta, _sevState, _connTest));
        root.Controls.Add(_progress);   // 실행 중에만 보임(끝난 뒤에는 마지막 상태 유지)
        root.Controls.Add(BuildBottomBar());

        Controls.Add(root);
    }

    private Control BuildModeBar()
    {
        var bar = new Label
        {
            Width = W, Height = 32, Margin = new Padding(2, 6, 0, 10),
            Font = AppStyle.Font(9.5f, true), TextAlign = ContentAlignment.MiddleLeft, Padding = new Padding(14, 0, 0, 0),
        };
        if (_host.IsDevelopment)
        {
            bar.Text = "●  개발 모드 · db 폴더 파일 사용 (메인 PC 연결·가져오기 건너뜀)";
            bar.BackColor = AppStyle.DevBannerBg; bar.ForeColor = AppStyle.DevBannerText;
        }
        else
        {
            bar.Text = "●  운영 모드 · 메인 PC 연결됨";
            bar.BackColor = AppStyle.ReadyBg; bar.ForeColor = AppStyle.Ready;
        }
        AppStyle.Rounded(bar, 8);
        return bar;
    }

    private Control BuildHero()
    {
        var hero = new Panel { Width = W, Height = 86, Margin = new Padding(2, 0, 0, 6) };
        hero.Controls.Add(new Label { Text = "어제 · 정산 대상일", AutoSize = true, Font = AppStyle.Body(), ForeColor = AppStyle.TextSecondary, Location = new Point(2, 4) });
        _dateBig.Location = new Point(0, 26);
        hero.Controls.Add(_dateBig);

        var nav = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.LeftToRight, WrapContents = false, Location = new Point(W - 290, 26) };
        var prev = AppStyle.SecondaryButton("◀"); prev.Width = 40; prev.Height = 34; prev.Font = AppStyle.Font(8.5f); prev.Margin = new Padding(0, 0, 8, 0);
        var next = AppStyle.SecondaryButton("▶"); next.Width = 40; next.Height = 34; next.Font = AppStyle.Font(8.5f); next.Margin = new Padding(8, 0, 0, 0);
        prev.Click += (_, _) => _date.Value = _date.Value.AddDays(-1);
        next.Click += (_, _) => _date.Value = _date.Value.AddDays(1);
        _date.Margin = new Padding(0, 4, 0, 0);
        nav.Controls.Add(prev);
        nav.Controls.Add(_date);
        nav.Controls.Add(next);
        hero.Controls.Add(nav);
        return hero;
    }

    private Control BuildReminder()
    {
        var card = new Card { Width = W, Height = 72, Margin = new Padding(2, 0, 0, 14), Padding = new Padding(16, 10, 16, 10) };
        card.BackColor = AppStyle.CardBg;
        var flow = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false };
        flow.Controls.Add(new Label { Text = "⚠  시작 전에 확인하세요", AutoSize = true, Font = AppStyle.Font(11f, true), ForeColor = AppStyle.Attn, Margin = new Padding(0, 0, 0, 3) });
        flow.Controls.Add(new Label { Text = "수정된 거래명세서대로 메인 PC 판매박사 전표를 먼저 고쳐 두셨나요? 고친 다음에 정산해야 결과가 맞습니다.", AutoSize = true, Font = AppStyle.Font(10f), ForeColor = AppStyle.TextSecondary });
        card.Controls.Add(flow);
        // 노란 테두리 느낌: 배경을 연노랑으로
        card.BackColor = Color.FromArgb(0xFF, 0xFB, 0xEF, 0xC7);
        return card;
    }

    private Control BuildPrepHeader()
    {
        var row = new FlowLayoutPanel { Width = W, Height = 30, FlowDirection = FlowDirection.LeftToRight, WrapContents = false, Margin = new Padding(4, 0, 0, 6) };
        row.Controls.Add(new Label { Text = "자료 준비", AutoSize = true, Font = AppStyle.Font(12f, true), ForeColor = AppStyle.TextPrimary, Margin = new Padding(0, 2, 0, 0) });
        return row;
    }

    private Control BuildSourceCard(Label check, string title, string desc, Label meta, Label state, Button? action)
    {
        var card = new Card { Width = W, Height = 100, Margin = new Padding(4, 0, 0, 12), Padding = new Padding(20, 0, 18, 0) };

        var grid = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 3, RowCount = 2 };
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 34));   // 체크
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));   // 본문
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 184));  // 상태/버튼
        grid.RowStyles.Add(new RowStyle(SizeType.Absolute, 30));
        grid.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        check.Anchor = AnchorStyles.Left;
        grid.Controls.Add(check, 0, 0);
        grid.SetRowSpan(check, 2);

        grid.Controls.Add(new Label { Text = title, AutoSize = true, Font = AppStyle.Font(13f, true), ForeColor = AppStyle.TextPrimary, Anchor = AnchorStyles.Left | AnchorStyles.Bottom, Margin = new Padding(0, 0, 0, 2) }, 1, 0);

        var body = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, Margin = new Padding(0), Padding = new Padding(0, 2, 0, 0) };
        body.Controls.Add(new Label { Text = desc, AutoSize = true, Font = AppStyle.Font(10f), ForeColor = AppStyle.TextSecondary, Margin = new Padding(0, 0, 0, 3) });
        body.Controls.Add(meta);
        grid.Controls.Add(body, 1, 1);

        state.Anchor = AnchorStyles.Right;
        grid.Controls.Add(state, 2, 0);
        if (action is not null)
        {
            action.AutoSize = false; action.Width = 142; action.Height = 32; action.Anchor = AnchorStyles.Right | AnchorStyles.Top; action.Margin = new Padding(0, 2, 0, 0);
            grid.Controls.Add(action, 2, 1);
        }

        card.Controls.Add(grid);
        return card;
    }

    private Control BuildBottomBar()
    {
        var panel = new Panel { Width = W, Height = 70, Margin = new Padding(4, 2, 0, 0) };
        var grid = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1 };
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 240));

        var left = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, Padding = new Padding(0, 10, 0, 0) };
        _bottomHint.Text = "준비가 끝났어요. 실행하면 1~2분 안에 결과가 나옵니다.";
        _bottomHint.Margin = new Padding(0, 0, 0, 4);
        left.Controls.Add(_bottomHint);
        _fallbackLink.Text = "자동으로 안 될 때 · 자료 직접 넣기 (엑셀)";
        left.Controls.Add(_fallbackLink);
        grid.Controls.Add(left, 0, 0);

        _run.AutoSize = false; _run.Width = 220; _run.Height = 50; _run.Anchor = AnchorStyles.Right;
        grid.Controls.Add(_run, 1, 0);

        panel.Controls.Add(grid);
        return panel;
    }

    private void UpdateHero()
    {
        var d = DateOnly.FromDateTime(_date.Value.Date);
        var dow = d.DayOfWeek switch
        {
            DayOfWeek.Monday => "월", DayOfWeek.Tuesday => "화", DayOfWeek.Wednesday => "수",
            DayOfWeek.Thursday => "목", DayOfWeek.Friday => "금", DayOfWeek.Saturday => "토", _ => "일",
        };
        _dateBig.Text = $"{d.Month}월 {d.Day}일 ({dow})";
    }

    private void RefreshState()
    {
        if (_useExcel)
        {
            SetState(_panCheck, _panState, AppStyle.Faint, "엑셀 사용");
            _panMeta.Text = "넣는곳 폴더의 판매박사 엑셀을 사용합니다.";
            SetState(_sevCheck, _sevState, AppStyle.Faint, "엑셀 사용");
            _sevMeta.Text = "넣는곳 폴더의 세븐일레븐 엑셀을 사용합니다.";
            _fallbackLink.Text = "자동으로 가져오기 (DB · 포탈)";
        }
        else
        {
            var dbPath = _host.ResolvePanmaeDbPath();
            bool dbOk = !string.IsNullOrWhiteSpace(dbPath) && File.Exists(dbPath);
            SetState(_panCheck, _panState, dbOk ? AppStyle.Ready : AppStyle.Problem, dbOk ? "준비됨" : "설정 필요");
            _panMeta.Text = dbOk
                ? $"DB 수정 {File.GetLastWriteTime(dbPath!):M월 d일 HH:mm} · {Path.GetFileName(dbPath)}"
                : "판매박사 DB 경로가 없습니다. 설정에서 확인하세요.";

            var id = _host.Settings.Get(SettingsRepository.KeyPortalId);
            bool sevOk = !string.IsNullOrWhiteSpace(id) && _host.Settings.HasPortalPassword();
            SetState(_sevCheck, _sevState, sevOk ? AppStyle.Ready : AppStyle.Problem, sevOk ? "준비됨" : "설정 필요");
            _sevMeta.Text = sevOk ? $"저장된 계정으로 자동 로그인 · 아이디 {id}" : "포탈 아이디/비밀번호가 없습니다. 설정에서 입력하세요.";

            _fallbackLink.Text = "자동으로 안 될 때 · 자료 직접 넣기 (엑셀)";
        }
    }

    private static void SetState(Label check, Label state, Color color, string text)
    {
        check.ForeColor = color;
        check.Text = color == AppStyle.Ready ? "✓" : color == AppStyle.Problem ? "!" : "·";
        state.ForeColor = color;
        state.Text = text;
    }

    /// <summary>
    /// 파트너포탈에서 선택한 날짜 자료를 실제로 내려받아 본다(판매박사 DB 없이 포탈만 확인).
    /// 받은 엑셀은 일정산 때와 같은 완료\yyyy-mm-dd\ 에 저장된다.
    /// </summary>
    private async void OnConnTest(object? sender, EventArgs e)
    {
        var id = _host.Settings.Get(SettingsRepository.KeyPortalId);
        if (string.IsNullOrWhiteSpace(id) || !_host.Settings.HasPortalPassword())
        {
            Ui.Warn(this, "설정에서 파트너포탈 아이디와 비밀번호를 먼저 입력해 주세요.");
            return;
        }

        var date = DateOnly.FromDateTime(_date.Value.Date);
        if (!CheckFilesClosed(date, includePortal: true, includeResult: false)) return;
        var oldText = _connTest.Text;
        _connTest.Enabled = false;
        _run.Enabled = false;
        _connTest.Text = "확인 중...";
        _bottomHint.Text = $"파트너포탈에서 {date:M월 d일} 자료를 받는 중입니다... (30초~1분)";
        try
        {
            _host.Log.Info($"===== 포탈 연결 테스트 버튼: {date:yyyy-MM-dd} =====");
            var downloader = new PlaywrightSevenDownloader(_host.Settings, _host.DataRootDir, _host.Log)
            {
                Progress = new Progress<string>(s => _bottomHint.Text = $"파트너포탈 · {s}..."),
            };
            var rows = await Task.Run(() => downloader.GetAsync(date));
            int inCnt = rows.Count(r => r.PurchaseKind == "입고");
            int rtCnt = rows.Count(r => r.PurchaseKind == "반품");
            _bottomHint.Text = $"포탈 연결 성공 — 입고 {inCnt}건, 반품 {rtCnt}건";
            Ui.Info(this,
                $"파트너포탈에서 {date:M월 d일} 자료를 받았습니다.\n\n" +
                $"입고 {inCnt}건 (합계 {rows.Where(r => r.PurchaseKind == "입고").Sum(r => r.Amount):N0}원)\n" +
                $"반품 {rtCnt}건 (합계 {rows.Where(r => r.PurchaseKind == "반품").Sum(r => r.Amount):N0}원)\n\n" +
                $"받은 엑셀 : 완료\\{date:yyyy-MM-dd}\\ 폴더");
        }
        catch (SevenDataException ex)
        {
            _bottomHint.Text = "포탈 연결 확인 실패";
            Ui.Warn(this, ex.Message);
        }
        catch (Exception ex)
        {
            _host.Log.Error("포탈 연결 테스트", ex);
            _bottomHint.Text = "포탈 연결 확인 중 오류";
            Ui.Error(this, $"포탈 연결 확인 중 문제가 발생했습니다.\n\n{ex.Message}\n\n문제가 계속되면 개발자에게 logs 폴더의 기록을 전달해 주세요.");
        }
        finally
        {
            _connTest.Text = oldText;
            _connTest.Enabled = true;
            _run.Enabled = true;
        }
    }

    /// <summary>
    /// 판매박사 DB를 읽기 전에 메인 PC DB를 무조건 가져온다(요구사항 5.3).
    /// 가져오지 못하면(설정 없음·연결 안 됨·판매박사 실행 중·복사 실패·취소) 일정산은 실패 — 안내 후 false.
    /// </summary>
    private bool PullFromMainPc(out string? error)
    {
        bool ok;
        using (var f = new DbPullForm(_host))
        {
            f.ShowDialog(this);
            ok = f.Succeeded;
            error = f.ErrorMessage;
        }
        RefreshState();
        if (ok) return true;

        _host.Log.Warn($"일정산 실패 - 메인 PC DB 가져오기 실패: {error}");
        Ui.Warn(this,
            "메인 PC에서 판매박사 DB를 가져오지 못해 일정산을 할 수 없습니다.\n\n" +
            $"{error}\n\n" +
            "문제를 해결한 뒤 다시 실행해 주세요.");
        return false;
    }

    /// <summary>
    /// 이번 실행에서 덮어쓸 엑셀(포탈 자료·일정산 결과)이 엑셀에 열려 있는지 확인한다.
    /// 열려 있으면 쉬운 말로 안내하고 false.
    /// </summary>
    private bool CheckFilesClosed(DateOnly date, bool includePortal, bool includeResult)
    {
        var paths = new List<string>();
        if (includePortal)
            paths.Add(Path.Combine(_host.DataRootDir, "완료", date.ToString("yyyy-MM-dd"),
                $"세븐일레븐_직납매입매출_점포별_{date:yyyy-MM-dd}.xlsx"));
        if (includeResult)
            paths.Add(new DailyCloseService(_host.Db, _host.DataRootDir, _host.Log).ResultExcelPath(date));

        var open = paths.FirstOrDefault(FileGuard.IsLocked);
        if (open is null) return true;
        _host.Log.Warn($"엑셀이 열려 있어 실행하지 않음: {open}");
        Ui.Warn(this, FileGuard.OpenFileMessage(open));
        return false;
    }

    private async void OnRun(object? sender, EventArgs e)
    {
        var date = DateOnly.FromDateTime(_date.Value.Date);
        var mode = _useExcel ? "엑셀 직접 넣기" : _host.IsDevelopment ? "자동(개발 모드)" : "자동";
        _host.Log.Info($"===== 일정산 실행 버튼: 정산일 {date:yyyy-MM-dd}({date.DayOfWeek}), 방식 {mode} =====");

        // 덮어쓸 결과·포탈 엑셀이 열려 있으면 오래 기다리기 전에 바로 안내
        if (!CheckFilesClosed(date, includePortal: !_useExcel, includeResult: true))
        {
            _bottomHint.Text = "열려 있는 엑셀을 닫은 뒤 다시 실행해 주세요.";
            return;
        }

        _run.Enabled = false;
        _connTest.Enabled = false;
        var runText = _run.Text;
        _run.Text = "처리 중...";
        _progress.Start();
        int current = StepPull; // 실패 표시용: 지금 진행 중인 단계
        void Begin(int step, string detail)
        {
            current = step;
            _progress.Begin(step, detail);
            _bottomHint.Text = detail;
        }
        void Stop(string reason, string? stepDetail = null)
        {
            _progress.Fail(current, stepDetail ?? reason);
            _progress.Finish(false, $"일정산을 끝내지 못했어요 — {reason}");
            _bottomHint.Text = $"중단 — {reason}";
            _host.Log.Warn($"일정산 중단 ({date:yyyy-MM-dd}, 단계 {current + 1}): {reason}");
        }

        try
        {
            // 1) 판매박사 DB를 읽기 전에 메인 PC DB를 무조건 가져온다. 못 가져오면 일정산 실패.
            //    (개발 모드는 메인 PC가 없으므로 db 폴더 파일 사용, 엑셀 직접 넣기는 DB를 읽지 않음)
            if (_useExcel) _progress.Skip(StepPull, "엑셀 직접 넣기라 건너뜀");
            else if (_host.IsDevelopment) _progress.Skip(StepPull, "개발 모드라 건너뜀 (db 폴더 파일 사용)");
            else
            {
                Begin(StepPull, "메인 PC에서 판매박사 DB를 가져오는 중...");
                if (!PullFromMainPc(out var pullError))
                {
                    Stop("메인 PC DB를 가져오지 못했어요", FirstLine(pullError));
                    return;
                }
                _progress.Done(StepPull, "메인 PC DB 가져옴");
            }

            // 2) 판매박사 전표
            Begin(StepPan, _useExcel ? "넣는곳의 판매박사 엑셀을 읽는 중..." : "판매박사 DB에서 전표를 읽는 중...");
            var (pan, panmaeTime, zeroInfo) = await Task.Run(() => GatherPan(date));
            // 판매박사 전표가 0건이면 오래된 DB를 읽었을 수 있으므로, 어느 DB인지 보여 주고 확인
            if (zeroInfo is not null)
            {
                _progress.Detail(StepPan, "전표 0건 — 계속할지 확인 중");
                if (!Ui.Confirm(this, zeroInfo))
                {
                    _host.Log.Info("판매박사 전표 0건 안내에서 사용자가 정산 취소");
                    Stop("전표 0건이라 정산을 취소했어요", "전표 0건 — 사용자가 취소");
                    return;
                }
                _host.Log.Info("판매박사 전표 0건 안내에서 사용자가 계속 진행 선택");
            }
            _progress.Done(StepPan, $"전표 {pan.Count}건 · 합계 {pan.Sum(p => p.Amount):N0}원");

            // 3) 세븐 입고·반품 (포탈 단계는 진행 상태에 그대로 보여 준다)
            Begin(StepSev, _useExcel ? "넣는곳의 세븐일레븐 엑셀을 읽는 중..." : "파트너포탈 준비 중...");
            var portalStep = new Progress<string>(s =>
            {
                _progress.Detail(StepSev, $"파트너포탈 · {s}...");
                _bottomHint.Text = $"세븐일레븐 자료 · {s}...";
            });
            var sev = await Task.Run(() => GatherSev(date, portalStep));
            int inCnt = sev.Count(r => r.PurchaseKind == "입고"), rtCnt = sev.Count(r => r.PurchaseKind == "반품");
            _progress.Done(StepSev, $"입고 {inCnt}건 · 반품 {rtCnt}건");

            // 4) 대사 · 결과 저장
            Begin(StepClose, "판매박사와 세븐 금액을 맞춰 보고 결과 엑셀을 만드는 중...");
            var output = await Task.Run(() =>
                new DailyCloseService(_host.Db, _host.DataRootDir, _host.Log).Run(date, pan, sev, panmaeTime));
            var sum = output.Result.Summary;
            _progress.Done(StepClose, $"전체 {sum.Total}건 · 확인 필요 {sum.CheckCount}건");
            _progress.Finish(true, "일정산을 마쳤어요");
            _bottomHint.Text = $"완료 — 확인 필요 {sum.CheckCount}건";
            _shell.ShowDailyCloseResult(date, output);
        }
        catch (ReconcileException ex) { Stop(FirstLine(ex.Message)); Ui.Warn(this, ex.Message); }
        catch (PanmaeReadException ex) { Stop(FirstLine(ex.Message)); Ui.Warn(this, ex.Message); }
        catch (SevenDataException ex) { Stop(FirstLine(ex.Message)); Ui.Warn(this, ex.Message); }
        catch (Exception ex)
        {
            _host.Log.Error($"일정산 실행 (단계 {current + 1})", ex);
            Stop("예상치 못한 오류", ex.Message);
            Ui.Error(this, $"일정산 중 문제가 발생했습니다.\n\n{ex.Message}\n\n문제가 계속되면 개발자에게 logs 폴더의 기록을 전달해 주세요.");
        }
        finally
        {
            _run.Enabled = true;
            _connTest.Enabled = true;
            _run.Text = runText;
        }
    }

    private static string FirstLine(string? text) =>
        string.IsNullOrWhiteSpace(text) ? "알 수 없는 이유" : text.Split('\n')[0].Trim();

    /// <returns>전표, DB 수정 시각, 0건일 때 사용자에게 보여 줄 확인 문구(아니면 null).</returns>
    private (IReadOnlyList<PanRow> pan, DateTime? time, string? zeroInfo) GatherPan(DateOnly date)
    {
        if (!_useExcel)
        {
            var dbPath = _host.ResolvePanmaeDbPath();
            if (string.IsNullOrWhiteSpace(dbPath) || !File.Exists(dbPath))
                throw new PanmaeReadException("판매박사 DB 경로가 설정되어 있지 않거나 파일이 없습니다.\n설정을 확인하거나 ‘자료 직접 넣기’를 사용하세요.");
            var fbembed = Path.Combine(_host.BaseDir, "fbembed.dll");
            if (!File.Exists(fbembed))
                throw new PanmaeReadException(
                    "판매박사 DB를 여는 데 필요한 파일(fbembed.dll)이 프로그램 폴더에 없습니다.\n" +
                    "프로그램을 다시 설치하거나 개발자에게 알려 주세요.\n" +
                    "지금은 ‘자료 직접 넣기’로 진행할 수 있습니다.");
            var reader = new PanmaeDbReader(new PanmaeDbOptions
            {
                SourceDbPath = dbPath,
                ClientLibrary = fbembed,
            }, _host.Log);
            // DB를 열면 Firebird가 내부 정보를 기록해 파일 수정 시각이 바뀌므로, 읽기 전에 기준 시각을 잡는다
            var modified = reader.GetSourceModified();
            var rows = reader.ReadForDate(date);
            string? zeroInfo = null;
            if (rows.Count == 0)
            {
                var last = reader.LastSlipDate is { } l ? $"{l:yyyy-MM-dd}" : "알 수 없음";
                zeroInfo =
                    $"판매박사 DB에 {date:M월 d일} 세븐일레븐 전표가 0건입니다.\n\n" +
                    $"읽은 DB : {reader.SourceDbPath}\n" +
                    $"DB 수정 시각 : {modified:yyyy-MM-dd HH:mm}\n" +
                    $"이 DB의 마지막 전표 날짜 : {last}\n\n" +
                    "마지막 전표 날짜가 정산일보다 이르면 오래된 DB를 읽은 것입니다.\n" +
                    "그래도 이대로 정산할까요?";
            }
            return (rows, modified, zeroInfo);
        }

        var scan = ScanInbox();
        _host.Log.Info($"넣는곳 판매박사 엑셀 {scan.pan.Count}개: {string.Join(", ", scan.pan.Select(Path.GetFileName))}");
        if (scan.pan.Count == 0)
            throw new ReconcileException("넣는곳에 판매박사 자료 엑셀이 없습니다.\n판매박사 전표 목록을 넣어 주세요.");
        if (scan.pan.Count > 1)
            throw new ReconcileException("판매박사 자료 엑셀이 여러 개입니다.\n이번 정산 대상 1개만 남겨 주세요.");
        var panRows = ExcelInputReader.ReadPan(scan.pan[0]);
        _host.Log.Info($"넣는곳 판매박사 엑셀 읽음: {panRows.Count}행");
        return (panRows, File.GetLastWriteTime(scan.pan[0]), null);
    }

    private IReadOnlyList<SevRow> GatherSev(DateOnly date, IProgress<string>? progress = null)
    {
        if (!_useExcel)
        {
            var downloader = new PlaywrightSevenDownloader(_host.Settings, _host.DataRootDir, _host.Log) { Progress = progress };
            return downloader.GetAsync(date).GetAwaiter().GetResult();
        }

        var scan = ScanInbox();
        _host.Log.Info($"넣는곳 세븐일레븐 엑셀 {scan.sev.Count}개: {string.Join(", ", scan.sev.Select(Path.GetFileName))}");
        if (scan.sev.Count == 0)
            throw new SevenDataException("넣는곳에 세븐일레븐 자료 엑셀이 없습니다.\n파트너포탈에서 내려받은 엑셀을 넣어 주세요.");
        var rows = new ManualSevenProvider(scan.sev).GetAsync(date).GetAwaiter().GetResult();
        _host.Log.Info($"넣는곳 세븐일레븐 엑셀 읽음: {rows.Count}행");
        return rows;
    }

    private (List<string> pan, List<string> sev) ScanInbox()
    {
        var pan = new List<string>();
        var sev = new List<string>();
        if (!Directory.Exists(_host.InboxDir)) return (pan, sev);
        foreach (var f in Directory.EnumerateFiles(_host.InboxDir))
        {
            var ext = Path.GetExtension(f).ToLowerInvariant();
            if (ext is not (".xlsx" or ".xls" or ".xlsm")) continue;
            if (Path.GetFileName(f).StartsWith("~$")) continue;
            try
            {
                switch (ExcelInputReader.Detect(f))
                {
                    case InputKind.Pan: pan.Add(f); break;
                    case InputKind.Sev:
                    case InputKind.SevStore: sev.Add(f); break;
                }
            }
            catch { /* 무시 */ }
        }
        return (pan, sev);
    }

    private static Label Check() => new()
    {
        AutoSize = false, Width = 28, Height = 28, Text = "✓",
        Font = AppStyle.Font(16f, true), ForeColor = AppStyle.Ready, TextAlign = ContentAlignment.MiddleCenter,
    };

    private static Label Link() => new()
    {
        AutoSize = true,
        Font = new Font(AppStyle.FontName, 10f, FontStyle.Underline),
        ForeColor = AppStyle.PineHover,
        Cursor = Cursors.Hand,
    };
}
