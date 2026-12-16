using System.Reflection;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;
using SmileStore.App.Controls;
using SmileStore.App.Forms;
using SmileStore.Core.Firebird;
using SmileStore.Core.Stats;
using SmileStore.Core.Storage;

namespace SmileStore.App.Views;

/// <summary>
/// 통계 화면 공통 틀 (2026-12-16 사용자 요청). 판매박사 판매 전표를 읽어 웹 화면에 넘기고, 그림은 웹 화면이 그린다.
/// WebView2(Windows 11 기본 탑재)로 Stats\web\의 페이지를 띄운다. 판매박사는 읽기만 한다.
/// 웹 파일은 exe 안에 넣어 두고 가상 주소(https://smilestore.stats/)로만 내준다(인터넷을 쓰지 않음).
///  - 종합 대시보드(dashboard.html) : 최근 24개월, 지역·달·품목·기사·업체 구분·매장이 서로 걸러짐
///  - 매장 순위(store-rank.html) : 전체 기간 매장 × 달, 주요 매장의 년·월별 매출 추이
/// </summary>
public sealed class StatsWebView : UserControl
{
    /// <summary>통계 › 종합 대시보드.</summary>
    public static StatsWebView Dashboard(AppHost host) => new(host, "종합 대시보드",
        "판매박사 판매 전표로 최근 매출을 지역·달·품목·기사·매장별로 봐요 (판매박사는 읽기만 해요)",
        "dashboard.html", "최근 24개월 판매 전표를 읽어요. 잠시만 기다려 주세요.",
        (opt, log, today) => DashboardPayload.Build(new SalesStatsReader(opt, log).Read(today), opt.Describe()));

    /// <summary>통계 › 매장 순위 (주요 매장의 년·월별 매출 추이).</summary>
    public static StatsWebView StoreRank(AppHost host) => new(host, "매장 순위",
        "매출 많은 매장의 순위와 해마다·달마다 매출이 어떻게 바뀌었는지 봐요 (판매박사는 읽기만 해요)",
        "store-rank.html", "처음부터 지금까지 매장별 판매를 읽어요. 잠시만 기다려 주세요.",
        (opt, log, today) => StoreTrendPayload.Build(new SalesStatsReader(opt, log).ReadStoreMonths(today), opt.Describe()));

    /// <summary>통계 › 매장 흐름 (해마다 새로 시작·거래 멈춤 매장, 거래 중인 매장 수, 2026-12-16). 자료는 매장 순위와 같음.</summary>
    public static StatsWebView StoreFlow(AppHost host) => new(host, "매장 흐름",
        "해마다 새로 거래를 시작한 매장과 거래를 멈춘 매장, 거래 중인 매장 수를 봐요 (판매박사는 읽기만 해요)",
        "store-flow.html", "처음부터 지금까지 매장별 판매를 읽어요. 잠시만 기다려 주세요.",
        (opt, log, today) => StoreTrendPayload.Build(new SalesStatsReader(opt, log).ReadStoreMonths(today), opt.Describe()));

    /// <summary>
    /// 통계 › 기사·코스 (2026-12-16) : 최근 12주 기사·요일별 매출과 프로그램 코스(발주서 작성의 코스 순서)대로 본 매장 매출.
    /// 판매박사 전표(전표 기사)는 읽기만, 코스는 이 프로그램 DB에서 읽는다.
    /// </summary>
    public static StatsWebView DriverCourse(AppHost host) => new(host, "기사·코스",
        "기사마다 요일별 매출과, 코스 순서대로 매장 매출을 봐요 (최근 12주, 판매박사는 읽기만 해요)",
        "driver-course.html", "최근 12주 판매 전표를 읽어요. 잠시만 기다려 주세요.",
        (opt, log, today) => DriverCoursePayload.Build(new SalesStatsReader(opt, log).ReadStoreDays(today, 12),
                                                       new SmileStore.Core.Storage.CourseRepository(host.Db).GetAllCourses(), opt.Describe(),
                                                       coords: new SmileStore.Core.Storage.StoreCoordRepository(host.Db).GetAll()
                                                               .ToDictionary(kv => kv.Key, kv => (kv.Value.Lat, kv.Value.Lng)),
                                                       baseAt: DriverCoursePayload.TryParseLatLng(host.Settings.Get(SettingsRepository.KeyRouteBase), out var bLat, out var bLng) ? (bLat, bLng) : null));

    private readonly string _title, _subtitle, _page, _busyText;
    private readonly Func<PanmaeDbOptions, SmileStore.Core.Logging.AppLog, DateOnly, string> _build;
    private const string Origin = "https://smilestore.stats/";
    private readonly AppHost _host;
    private readonly WebView2 _web = new() { Dock = DockStyle.Fill, DefaultBackgroundColor = AppStyle.PageBg };
    private readonly AntdUI.Button _reload = AppStyle.PineButton("판매박사에서 다시 읽기");
    private readonly Label _problem = new() { Dock = DockStyle.Fill, Visible = false, Font = AppStyle.Font(12f), ForeColor = AppStyle.TextSecondary, TextAlign = ContentAlignment.MiddleCenter };
    private bool _started, _pageReady, _loading;
    private string? _payload;   // 마지막으로 읽은 자료(JSON). 화면이 다시 준비되면 다시 보냄

    private StatsWebView(AppHost host, string title, string subtitle, string page, string busyText,
                         Func<PanmaeDbOptions, SmileStore.Core.Logging.AppLog, DateOnly, string> build)
    {
        _host = host;
        _title = title; _subtitle = subtitle; _page = page; _busyText = busyText; _build = build;
        BackColor = AppStyle.PageBg;
        Build();
    }

    private void Build()
    {
        // 다른 화면과 같은 모양 : 제목 + 설명, 오른쪽 위에 이 화면의 할 일(초록 큰 버튼)
        var root = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2, BackColor = AppStyle.PageBg };
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        var head = new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 2, RowCount = 1, Margin = new Padding(0, 0, 0, 8) };
        head.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        head.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        var titleBox = AppStyle.PageHead(_title, _subtitle);
        titleBox.Anchor = AnchorStyles.Left | AnchorStyles.Top;
        head.Controls.Add(titleBox, 0, 0);
        _reload.Height = AppStyle.BtnBig; AppStyle.FitWidth(_reload, 44); _reload.Anchor = AnchorStyles.Right | AnchorStyles.Top; _reload.Margin = new Padding(12, 4, 0, 0);
        _reload.Click += async (_, _) => await LoadAsync();
        head.Controls.Add(_reload, 1, 0);
        root.Controls.Add(head, 0, 0);

        var body = new Panel { Dock = DockStyle.Fill, Margin = new Padding(0), BackColor = AppStyle.PageBg };
        body.Controls.Add(_web);
        body.Controls.Add(_problem);
        root.Controls.Add(body, 0, 1);
        Controls.Add(root);
    }

    protected override async void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        if (_started) return;
        _started = true;
        try { await StartWebAsync(); }
        catch (Exception ex) { ShowProblem(ex); }
    }

    private async Task StartWebAsync()
    {
        // WebView2 자료 폴더는 프로그램 data 폴더 아래(사무 PC 프로그램 폴더는 쓸 수 있음)
        var dataDir = Path.Combine(_host.BaseDir, "data", "webview2");
        var env = await CoreWebView2Environment.CreateAsync(null, dataDir);
        await _web.EnsureCoreWebView2Async(env);
        var core = _web.CoreWebView2;
        core.Settings.AreDevToolsEnabled = _host.IsDevelopment;
        core.Settings.AreDefaultContextMenusEnabled = _host.IsDevelopment;
        core.Settings.IsStatusBarEnabled = false;
        core.Settings.AreBrowserAcceleratorKeysEnabled = _host.IsDevelopment;   // F5·Ctrl+F 등은 개발 때만
        core.AddWebResourceRequestedFilter(Origin + "*", CoreWebView2WebResourceContext.All);
        core.WebResourceRequested += ServeResource;
        // 이 화면 밖으로 나가지 않게 : 다른 주소로 이동·새 창은 막음
        core.NavigationStarting += (_, a) => { if (!a.Uri.StartsWith(Origin, StringComparison.OrdinalIgnoreCase)) a.Cancel = true; };
        core.NewWindowRequested += (_, a) => a.Handled = true;
        core.WebMessageReceived += OnWebMessage;
        core.ProcessFailed += (_, a) => _host.Log.Warn($"{_title} 웹 화면 문제: {a.ProcessFailedKind} {a.Reason}");
        // 글자 크기를 프로그램(왼쪽 메뉴)과 맞춤 (2026-12-16 사용자 요청) : 프로그램 글자는 화면 배율(125%·150%)에서도
        // 커지지 않게 픽셀로 정해 두었으나(AppStyle.Font) 웹 화면은 배율만큼 커진다 → 웹 화면 배율을 그 반대로 둔다
        FitZoom();
        _web.ZoomFactorChanged += (_, _) => { if (!_fitting) FitZoom(); };   // Ctrl+휠 등으로 바뀌어도 되돌림
        DpiChangedAfterParent += (_, _) => FitZoom();
        core.Navigate(Origin + _page);
    }

    private bool _fitting;
    private void FitZoom()
    {
        double z = 96.0 / Math.Max(96, DeviceDpi);
        if (Math.Abs(_web.ZoomFactor - z) < 0.001) return;
        _fitting = true;
        try { _web.ZoomFactor = z; }
        finally { _fitting = false; }
    }

    /// <summary>exe 안에 넣어 둔 웹 파일(stats/이름)을 내준다. 없는 파일은 404.</summary>
    private void ServeResource(object? sender, CoreWebView2WebResourceRequestedEventArgs e)
    {
        try
        {
            var name = Uri.UnescapeDataString(new Uri(e.Request.Uri).AbsolutePath.TrimStart('/'));
            var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("stats/" + name);
            var core = _web.CoreWebView2;
            if (stream is null)
            {
                e.Response = core.Environment.CreateWebResourceResponse(null, 404, "Not Found", "");
                return;
            }
            var type = Path.GetExtension(name).ToLowerInvariant() switch
            {
                ".html" => "text/html; charset=utf-8",
                ".js" => "text/javascript; charset=utf-8",
                ".json" => "application/json; charset=utf-8",
                ".css" => "text/css; charset=utf-8",
                _ => "application/octet-stream",
            };
            e.Response = core.Environment.CreateWebResourceResponse(stream, 200, "OK", $"Content-Type: {type}");
        }
        catch (Exception ex)
        {
            _host.Log.Warn($"{_title} 파일 내주기 실패: {e.Request.Uri} - {ex.Message}");
        }
    }

    private async void OnWebMessage(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        try
        {
            if (e.TryGetWebMessageAsString() != "ready") return;
            _pageReady = true;
            if (_payload is not null) Send(_payload);
            else await LoadAsync();
        }
        catch (Exception ex)
        {
            _host.Log.Error($"{_title} 준비 처리 실패", ex);
        }
    }

    /// <summary>판매박사에서 읽어 화면에 보낸다. 서버에 못 붙으면 공통 비상 창(PanmaeGate)에서 묻는다.</summary>
    private async Task LoadAsync()
    {
        if (_loading) return;
        _loading = true;
        _reload.Enabled = false;
        try
        {
            _host.Log.Info($"===== {_title} 자료 읽기 =====");
            var opt = await PanmaeGate.AcquireAsync(_host, FindForm()!, _title);
            if (opt is null)
            {
                SendWait("판매박사 자료를 읽지 않았어요. 오른쪽 위 [판매박사에서 다시 읽기]를 눌러 주세요.");
                return;
            }
            var today = DateOnly.FromDateTime(DateTime.Today);
            var json = await BusyForm.RunAsync(FindForm(), "판매박사 자료를 읽는 중이에요", _busyText,
                progress => Task.Run(() =>
                {
                    progress.Report("판매 전표 읽는 중...");
                    return _build(opt, _host.Log, today);
                }));
            _payload = json;
            _host.Log.Info($"{_title} 자료 {json.Length / 1024:N0}KB ({opt.Describe()})");
            if (_pageReady) Send(json);
        }
        catch (PanmaeReadException ex)
        {
            _host.Log.Warn($"{_title} 읽기 실패: {ex.Message.Replace('\n', ' ')}");
            Ui.Warn(FindForm(), ex.Message);
            if (_payload is null) SendWait("판매박사 자료를 읽지 못했어요. 오른쪽 위 [판매박사에서 다시 읽기]를 눌러 주세요.");
        }
        catch (Exception ex)
        {
            _host.Log.Error($"{_title} 읽기 실패", ex);
            Ui.Error(FindForm(), "자료를 읽다가 문제가 생겼어요.\n\n한 번 더 눌러 보고, 또 안 되면 [문제 기록] 화면을 사진 찍어 보내 주세요.");
            if (_payload is null) SendWait("자료를 읽지 못했어요. 오른쪽 위 [판매박사에서 다시 읽기]를 눌러 주세요.");
        }
        finally
        {
            _loading = false;
            _reload.Enabled = true;
        }
    }

    private void Send(string payloadJson)
    {
        if (_web.CoreWebView2 is null) return;
        _web.CoreWebView2.PostWebMessageAsString("{\"type\":\"data\",\"data\":" + payloadJson + "}");
    }

    private void SendWait(string text)
    {
        if (_web.CoreWebView2 is null || !_pageReady) return;
        _web.CoreWebView2.PostWebMessageAsString(System.Text.Json.JsonSerializer.Serialize(new { type = "wait", text }));
    }

    /// <summary>WebView2를 띄우지 못하면(런타임 없음 등) 화면 가운데 쉬운 안내.</summary>
    private void ShowProblem(Exception ex)
    {
        _host.Log.Error($"{_title} 웹 화면 열기 실패", ex);
        _problem.Text = ex is WebView2RuntimeNotFoundException
            ? "이 PC에 그래프를 그리는 윈도우 구성 요소(WebView2)가 없어요.\n개발자에게 알려 주세요."
            : "통계 화면을 열지 못했어요.\n다른 메뉴로 갔다가 다시 와 보고, 또 안 되면 [문제 기록] 화면을 사진 찍어 보내 주세요.";
        _problem.Visible = true;
        _web.Visible = false;
        _reload.Enabled = false;
    }
}
