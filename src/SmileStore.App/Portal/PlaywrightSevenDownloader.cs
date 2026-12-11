using Microsoft.Playwright;
using SmileStore.Core.Excel;
using SmileStore.Core.IO;
using SmileStore.Core.Logging;
using SmileStore.Core.Portal;
using SmileStore.Core.Reconcile;
using SmileStore.Core.Storage;

namespace SmileStore.App.Portal;

/// <summary>
/// 코리아세븐 파트너포탈에서 세븐일레븐 입고/반품 자료를 자동으로 내려받는다.
/// 윈도우 기본 Edge(msedge 채널)를 헤드리스로 사용한다(별도 브라우저 설치 없음).
///
/// 포탈은 넥사크로(Nexacro N) 화면이라 일반 HTML 선택자 대신 넥사크로 컴포넌트 이름으로 찾는다.
/// 순서(2026-12-06 실제 화면 구조 확인, analysis.txt 4.6):
///   1) 로그인 : edtUserId / edtUserPw 입력 → btnLogin
///   2) 메뉴 검색칸(edtMenuNm)에 "직납 입고 내역 조정" → 검색 결과 클릭 (PPOD0140)
///   3) 입고일 시작~끝 = 그달 1일 ~ 오늘(그달 말일까지) (divCal.fnSetFromDate/ToDate + dsRetvCnd.strtDt/endDt, yyyyMMdd)
///   4) [조회] 탭(Tabpage1)에서 조회 → 조회 완료(fnTranCallback)까지 대기
///   5) 그리드 우클릭 → "엑셀 다운로드" (파일명은 grdTab01.xlsx) → 완료\기준 출고일\ 에 저장
/// ※ 이 화면에는 저장·수정·삭제 버튼과 [입고 및 조정] 탭(Tabpage2)이 있다. 자동화는 조회 버튼과
///    그리드의 "엑셀 다운로드"만 누르며, 다른 버튼·탭은 절대 건드리지 않는다.
/// 단계마다 화면을 logs\portal\ 에 캡처해 두어 사무 PC에서 실패해도 어디서 막혔는지 알 수 있게 한다.
/// </summary>
public sealed class PlaywrightSevenDownloader : ISevenDataProvider
{
    private readonly SettingsRepository _settings;
    private readonly string _downloadDir;
    private readonly AppLog? _log;

    private const string MenuName = "직납 입고 내역 조정";
    private const string ProgramId = "PPOD0140";

    // 넥사크로 컴포넌트의 HTML id 끝부분(앞부분 프레임 경로는 실행마다 달라질 수 있어 끝으로 찾는다)
    private const string SelMenuSearch = "input[id$='LeftFrame.form.divTop.form.edtMenuNm:input']";
    private const string SelMenuPopup = "[id*='LeftFrame.form.pdvFindMenu.form']"; // 숨은 pdvFindMenu_sample 제외
    private const string SelSearchBtn = "[id*='" + ProgramId + "'][id$='divWork.form.divSearch.form.btnSearch']";
    private const string SelGridBody = "[id*='" + ProgramId + "'][id$='tabMain.Tabpage1.form.grdTab01.body']"; // [조회] 탭 그리드 본문
    private const string SelGridMenuExport = "[id*='" + ProgramId + "'][id*='pdvMnugrdTab01.form.grdMenu.body'][id$=':text']:text-is('엑셀 다운로드')";

    // 현재 열린 PPOD0140 화면의 작업 폼(divWork.form)을 찾는 스크립트 조각
    private const string JsWorkForm = """
        (() => {
          const app = nexacro.getApplication();
          const f = app && app.getActiveForm && app.getActiveForm();
          const wf = f && f.divWork && f.divWork.form;
          return (wf && String(f.divWork.url || '').indexOf('PPOD0140') >= 0
                  && wf.divContent && wf.divContent.form.tabMain && wf.divContent.form.tabMain.Tabpage1) ? wf : null;
        })()
        """;

    // [조회] 탭(Tabpage1) 폼
    private const string JsQueryTab = "(" + JsWorkForm + ").divContent.form.tabMain.Tabpage1.form";

    /// <summary>내려받은 포탈 엑셀을 두는 경로 : 완료\기준 출고일\세븐일레븐_직납입고내역_시작~끝.xlsx</summary>
    public static string PortalExcelPath(string dataRoot, DateOnly folderDate, DateOnly from, DateOnly to) =>
        Path.Combine(dataRoot, "완료", folderDate.ToString("yyyy-MM-dd"),
            $"세븐일레븐_직납입고내역_{from:yyyy-MM-dd}~{to:yyyy-MM-dd}.xlsx");

    /// <summary>포탈 엑셀을 저장할 완료 폴더의 날짜(기준 출고일). 지정하지 않으면 조회 끝 날짜.</summary>
    public DateOnly? FolderDate { get; set; }

    /// <summary>진행 단계(쉬운 말)를 화면에 알리는 통로. UI 스레드에서 만든 Progress를 넣는다.</summary>
    public IProgress<string>? Progress { get; set; }

    /// <summary>로그 단계 이름 → 화면에 보여 줄 쉬운 말.</summary>
    private static string StepText(string step) => step switch
    {
        "로그인 화면 열기" => "포탈 접속 중",
        "로그인" => "로그인 중",
        "입고일자 입력" => "조회 날짜 넣는 중",
        "조회" => "자료 조회 중",
        "엑셀 다운로드" => "엑셀 내려받는 중",
        "엑셀 읽기" => "엑셀 읽는 중",
        _ when step.StartsWith("메뉴") => "조회 화면 여는 중",
        _ => step,
    };

    public PlaywrightSevenDownloader(SettingsRepository settings, string downloadDir, AppLog? log = null)
    {
        _settings = settings;
        _downloadDir = downloadDir;
        _log = log;
    }

    public async Task<IReadOnlyList<SevRow>> GetAsync(DateOnly from, DateOnly to, CancellationToken ct = default)
    {
        if (to < from || to.DayNumber - from.DayNumber > 31)
            throw new SevenDataException($"파트너포탈 조회 기간이 올바르지 않습니다. ({from:yyyy-MM-dd} ~ {to:yyyy-MM-dd})");
        var id = _settings.Get(SettingsRepository.KeyPortalId);
        var pw = _settings.GetPortalPassword();
        if (string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(pw))
            throw new SevenDataException(
                "파트너포탈 아이디/비밀번호가 설정되어 있지 않습니다.\n설정 화면에서 입력해 주세요.");

        var loginUrl = _settings.Get(SettingsRepository.KeyPortalLoginUrl, PortalBrowser.DefaultLoginUrl)!;
        bool showBrowser = _settings.Get(SettingsRepository.KeyPortalShowBrowser) == "1"; // 개발자 확인용

        Directory.CreateDirectory(_downloadDir);
        var shotDir = ShotDir();
        _log?.Info($"파트너포탈 자동 다운로드 시작 (직납 입고 내역 조정, 입고일 {from:yyyy-MM-dd} ~ {to:yyyy-MM-dd}, 브라우저 {(showBrowser ? "보이게" : "숨김")})");
        var sw = System.Diagnostics.Stopwatch.StartNew();
        // 단계 진입을 기록한다(어느 단계에서 오래 걸리거나 멈췄는지 로그로 바로 보이게)
        Progress?.Report("브라우저 여는 중");
        string Step(string name)
        {
            _log?.Info($"파트너포탈 단계: {name} ({sw.Elapsed.TotalSeconds:N1}초)");
            Progress?.Report(StepText(name));
            return name;
        }

        PortalBrowser? portal = null;
        IPage? page = null;
        string step = "브라우저 시작";
        try
        {
            portal = await PortalBrowser.LaunchAsync(showBrowser);
            var context = portal.Context;
            page = portal.Page;

            // 1) 로그인 (실패 시 1회 자동 재시도는 PortalBrowser가 함)
            var p = page;
            await portal.LoginAsync(loginUrl, id!, pw!, _log, name => step = Step(name), name => Shot(p, shotDir, name), Progress);

            // 2) 메뉴 열기 : 메뉴 검색칸 → 검색 결과 클릭
            step = Step("메뉴(" + MenuName + ") 열기");
            var menuSearch = page.Locator(SelMenuSearch);
            await PortalBrowser.TypeInto(menuSearch, MenuName);
            await menuSearch.PressAsync("Enter");
            await page.Locator(SelMenuPopup).GetByText(MenuName, new() { Exact = true }).Last.ClickAsync(); // 가장 안쪽(결과 칸)
            await page.WaitForFunctionAsync($"() => !!{JsWorkForm}");
            await Shot(page, shotDir, "3-조회화면");

            // 3) 입고일 = 시작 ~ 끝, [조회] 탭
            step = Step("입고일자 입력");
            var ymdFrom = from.ToString("yyyyMMdd");
            var ymdTo = to.ToString("yyyyMMdd");
            var want = ymdFrom + "~" + ymdTo;
            // 포탈 달력 부품(CommCalFromTo)은 화면이 열린 뒤 타이머로 늦게 초기화되며
            // 이때 기간을 "이번 달 1일~오늘"로 덮어쓴다. 초기화가 끝난 뒤에 날짜를 넣어야 한다.
            await page.WaitForFunctionAsync($$"""
                () => {
                  const wf = {{JsWorkForm}};
                  const cal = wf.divSearch.form.divCal.form;
                  return !!cal.mskCalFrom.value && !!cal.mskCalTo.value
                      && !!wf.dsRetvCnd.getColumn(0, 'strtDt') && !!wf.dsRetvCnd.getColumn(0, 'endDt');
                }
                """, null, new() { Timeout = 20_000 });
            await page.WaitForTimeoutAsync(1000); // 초기화 직후 남은 처리 여유
            var set = await page.EvaluateAsync<string>($$"""
                ([from, to]) => {
                  const wf = {{JsWorkForm}};
                  wf.divContent.form.tabMain.set_tabindex(0);   // [조회] 탭 (Tabpage2 [입고 및 조정]은 쓰지 않음)
                  const cal = wf.divSearch.form.divCal.form;
                  cal.fnSetFromDate(from); cal.fnSetToDate(to);
                  // 조회는 달력 표시가 아니라 조회조건 데이터셋(dsRetvCnd.strtDt/endDt)을 쓴다.
                  const ds = wf.dsRetvCnd;
                  ds.setColumn(0, 'strtDt', from); ds.setColumn(0, 'endDt', to);
                  return ds.getColumn(0, 'strtDt') + '~' + ds.getColumn(0, 'endDt');
                }
                """, new[] { ymdFrom, ymdTo });
            // 넣은 날짜가 덮어써지지 않았는지 잠시 뒤 화면 표시·조회조건을 다시 확인
            await page.WaitForTimeoutAsync(500);
            var shown = await page.EvaluateAsync<string>($$"""
                () => {
                  const wf = {{JsWorkForm}};
                  const cal = wf.divSearch.form.divCal.form;
                  const ds = wf.dsRetvCnd;
                  return cal.fnGetFromDate() + '~' + cal.fnGetToDate() + '|' + ds.getColumn(0, 'strtDt') + '~' + ds.getColumn(0, 'endDt');
                }
                """);
            if (shown != $"{want}|{want}")
                throw new SevenDataException($"파트너포탈 조회 날짜가 바뀌었습니다. 다시 실행해 주세요. (화면|조건 {shown})");
            if (set != want)
                throw new SevenDataException($"파트너포탈 조회 날짜를 넣지 못했습니다. (입력값 {set})");

            // 4) 조회 : [조회] 탭의 조회 완료 콜백을 가로채 끝날 때까지 기다린다
            step = Step("조회");
            await page.EvaluateAsync($$"""
                () => {
                  const tf = {{JsQueryTab}};
                  window.__ssDone = null;
                  if (!tf.__ssHooked) {
                    const orig = tf.fnTranCallback;
                    tf.fnTranCallback = function (svcId, code, msg) {
                      window.__ssDone = { svcId: String(svcId), code: Number(code), msg: String(msg || '') };
                      return orig.apply(this, arguments);
                    };
                    tf.__ssHooked = true;
                  }
                }
                """);
            await page.Locator(SelSearchBtn).ClickAsync();
            await page.WaitForFunctionAsync("() => window.__ssDone", null, new() { Timeout = 90_000 });
            var code = await page.EvaluateAsync<int>("() => window.__ssDone.code");
            await Shot(page, shotDir, "4-조회결과");
            if (code < 0)
            {
                var msg = await page.EvaluateAsync<string>("() => window.__ssDone.msg");
                throw new SevenDataException($"파트너포탈 조회 중 오류가 났습니다.\n{msg}");
            }

            // 다른 기간 자료로 대사하지 않도록, 실제 조회에 쓰인 기간을 다시 확인
            var used = await page.EvaluateAsync<string>(
                $"() => {{ const ds = {JsWorkForm}.dsRetvCnd; return ds.getColumn(0,'strtDt') + '~' + ds.getColumn(0,'endDt'); }}");
            if (used != want)
                throw new SevenDataException($"파트너포탈 조회 기간이 정산 기간과 다릅니다. (조회 기간 {used})");

            int rowCount = await page.EvaluateAsync<int>($"() => {JsQueryTab}.dsTab01.getRowCount()");
            _log?.Info($"파트너포탈 조회 완료: {rowCount}건");
            if (rowCount == 0)
                throw new SevenDataException(
                    $"파트너포탈에 {from:M월 d일} ~ {to:M월 d일} 입고·반품 자료가 없습니다(0건).\n" +
                    "날짜를 확인하거나, 점주 입력이 끝난 뒤 다시 실행해 주세요.");

            // 5) 엑셀 다운로드 : 사용자와 똑같이 그리드 우클릭 → "엑셀 다운로드"
            //    (fnGridExport를 직접 부르면 화면 권한값(fvAuthSeq=-1) 때문에 "엑셀다운로드 권한이 없습니다"가 뜸.
            //     우클릭 메뉴는 공통 메뉴(gdsGridMenu, export/DO)가 권한을 넣어 호출한다.)
            step = Step("엑셀 다운로드");
            var download = await WaitDownload(context, page, async () =>
            {
                await page.Locator(SelGridBody).ClickAsync(new() { Button = MouseButton.Right, Position = new() { X = 300, Y = 15 } });
                await page.Locator(SelGridMenuExport).ClickAsync();
            });
            var saved = PortalExcelPath(_downloadDir, FolderDate ?? to, from, to);
            Directory.CreateDirectory(Path.GetDirectoryName(saved)!);
            if (FileGuard.IsLocked(saved))
                throw new SevenDataException(FileGuard.OpenFileMessage(saved));
            await download.SaveAsAsync(saved);
            _log?.Info($"파트너포탈 엑셀 저장: {saved} (원래 이름 {download.SuggestedFilename})");

            // 6) 읽기
            step = Step("엑셀 읽기");
            if (ExcelInputReader.Detect(saved) != InputKind.Sev)
                throw new SevenDataException(
                    "내려받은 파일이 '직납 입고 내역 조정' 조회 엑셀 형식이 아닙니다.\n" +
                    "포탈 화면이 바뀌었을 수 있습니다. 잠시 뒤 다시 실행하고, 계속 안 되면 개발자에게 logs 폴더의 기록을 전달해 주세요.");
            var rows = ExcelInputReader.ReadSev(saved);
            var outside = rows.Count(r => r.Date < from || r.Date > to);
            if (outside > 0)
                throw new SevenDataException(
                    $"내려받은 엑셀에 조회 기간({from:M/d}~{to:M/d}) 밖의 입고일이 {outside}건 있습니다.\n다시 실행해 주세요.");
            if (rows.Count != rowCount)
                _log?.Warn($"파트너포탈 화면 {rowCount}건과 엑셀 {rows.Count}행 수가 다름");
            _log?.Info($"파트너포탈 엑셀 읽기: 화면 {rowCount}건 → 엑셀 {rows.Count}행, " +
                       string.Join(", ", rows.GroupBy(r => r.PurchaseKind).Select(g => $"{g.Key} {g.Count()}건 {g.Sum(r => r.Amount):N0}원")) +
                       $" (총 {sw.Elapsed.TotalSeconds:N1}초)");
            return rows;
        }
        catch (SevenDataException ex)
        {
            await ShotSafe(page, shotDir, "오류-자료");
            _log?.Warn($"파트너포탈 자동 다운로드 중단 (단계: {step}) : {ex.Message}");
            throw;
        }
        catch (TimeoutException ex)
        {
            await ShotSafe(page, shotDir, "오류-시간초과");
            _log?.Error($"파트너포탈 자동 다운로드 시간 초과 (단계: {step})", ex);
            throw new SevenDataException(
                $"파트너포탈 '{step}' 단계에서 시간이 너무 오래 걸립니다.\n" +
                "인터넷 연결을 확인한 뒤 다시 실행해 주세요. 계속 안 되면 개발자에게 logs 폴더의 기록을 전달해 주세요.", ex);
        }
        catch (Exception ex) when (ex is PlaywrightException or ReconcileException)
        {
            await ShotSafe(page, shotDir, "오류");
            _log?.Error($"파트너포탈 자동 다운로드 오류 (단계: {step})", ex);
            throw new SevenDataException(
                $"파트너포탈 자동 다운로드가 '{step}' 단계에서 멈췄습니다.\n" +
                "포탈 화면이 바뀌었을 수 있습니다. 잠시 뒤 다시 실행하고, 계속 안 되면 개발자에게 logs 폴더의 기록을 전달해 주세요.", ex);
        }
        finally
        {
            if (portal is not null) await portal.DisposeAsync();
        }
    }

    /// <summary>
    /// 넥사크로 엑셀 내보내기는 서버에서 파일을 만든 뒤 숨은 프레임이나 새 창으로 내려줄 수 있어
    /// 현재 페이지와 새로 열리는 페이지 모두의 다운로드를 기다린다.
    /// </summary>
    private static async Task<IDownload> WaitDownload(IBrowserContext context, IPage page, Func<Task> trigger)
    {
        var tcs = new TaskCompletionSource<IDownload>(TaskCreationOptions.RunContinuationsAsynchronously);
        void OnDownload(object? _, IDownload d) => tcs.TrySetResult(d);
        void OnPage(object? _, IPage p) => p.Download += OnDownload;
        page.Download += OnDownload;
        context.Page += OnPage;
        try
        {
            await trigger();
            var finished = await Task.WhenAny(tcs.Task, Task.Delay(TimeSpan.FromSeconds(90)));
            if (finished != tcs.Task)
                throw new TimeoutException("엑셀 다운로드가 시작되지 않았습니다.");
            return await tcs.Task;
        }
        finally
        {
            page.Download -= OnDownload;
            context.Page -= OnPage;
        }
    }

    // ---- 단계별 화면 캡처 (logs\portal\, 최근 실행분만 유지) ----

    private string? ShotDir()
    {
        try
        {
            var root = _log?.LogDirectory;
            if (string.IsNullOrEmpty(root)) return null;
            var dir = Path.Combine(root, "portal");
            if (Directory.Exists(dir))
                foreach (var f in Directory.EnumerateFiles(dir, "*.png")) File.Delete(f);
            Directory.CreateDirectory(dir);
            return dir;
        }
        catch { return null; }
    }

    private static async Task Shot(IPage page, string? dir, string name)
    {
        if (dir is null) return;
        await page.ScreenshotAsync(new PageScreenshotOptions { Path = Path.Combine(dir, name + ".png") });
    }

    private static async Task ShotSafe(IPage? page, string? dir, string name)
    {
        if (page is null) return;
        try { await Shot(page, dir, name); } catch { /* 캡처 실패는 무시 */ }
    }
}
