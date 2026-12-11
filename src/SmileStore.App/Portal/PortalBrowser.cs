using Microsoft.Playwright;
using SmileStore.Core.Logging;
using SmileStore.Core.Portal;

namespace SmileStore.App.Portal;

/// <summary>
/// 파트너포탈 브라우저(헤드리스 Edge) 열기·로그인 공용 코드.
/// 자료 받기(PlaywrightSevenDownloader)와 입고 입력 API(PortalWarhClient)가 같이 쓴다.
/// </summary>
internal sealed class PortalBrowser : IAsyncDisposable
{
    public const string DefaultLoginUrl = "https://pp.korea7.co.kr/nxgen/index.html";

    // 넥사크로 컴포넌트의 HTML id 끝부분(앞부분 프레임 경로는 실행마다 달라질 수 있어 끝으로 찾는다)
    private const string SelUserId = "input[id$='div00.form.edtUserId:input']";
    private const string SelUserPw = "input[id$='div00.form.edtUserPw:input']";
    private const string SelLoginBtn = "[id$='div00.form.btnLogin']";

    private const int MaxLoginAttempts = 2;   // 처음 1회 + 자동 재시도 1회 (계정 잠김 방지로 더 늘리지 않는다)
    private const int MaxTypeAttempts = 3;    // 입력값이 다르게 들어갔을 때 다시 입력하는 횟수
    private const string WrongInfoText = "사용자 정보가 일치하지 않습니다";

    private enum LoginResult { Success, WrongInfo, Timeout }

    private readonly IPlaywright _playwright;
    public IBrowser Browser { get; }
    public IBrowserContext Context { get; }
    public IPage Page { get; }

    private PortalBrowser(IPlaywright playwright, IBrowser browser, IBrowserContext context, IPage page)
    {
        _playwright = playwright;
        Browser = browser;
        Context = context;
        Page = page;
    }

    /// <summary>윈도우 기본 Edge(msedge 채널)를 연다(별도 브라우저 설치 없음).</summary>
    public static async Task<PortalBrowser> LaunchAsync(bool showBrowser)
    {
        // 단일 exe 배포에서는 Playwright가 자기 위치를 못 찾아 엉뚱한 폴더에서 node.exe를 찾는다.
        // exe 옆의 .playwright 폴더를 쓰도록 직접 지정한다.
        if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("PLAYWRIGHT_DRIVER_SEARCH_PATH")))
            Environment.SetEnvironmentVariable("PLAYWRIGHT_DRIVER_SEARCH_PATH", AppContext.BaseDirectory);
        var playwright = await Playwright.CreateAsync();
        try
        {
            var browser = await playwright.Chromium.LaunchAsync(new BrowserTypeLaunchOptions
            {
                Channel = "msedge",   // 윈도우 기본 Edge 사용
                Headless = !showBrowser,
            });
            var context = await browser.NewContextAsync(new BrowserNewContextOptions
            {
                AcceptDownloads = true,
                ViewportSize = new ViewportSize { Width = 1600, Height = 900 },
                Locale = "ko-KR",
            });
            var page = await context.NewPageAsync();
            page.SetDefaultTimeout(30_000);
            return new PortalBrowser(playwright, browser, context, page);
        }
        catch
        {
            playwright.Dispose();
            throw;
        }
    }

    public async ValueTask DisposeAsync()
    {
        try { await Browser.DisposeAsync(); }
        finally { _playwright.Dispose(); }
    }

    /// <summary>
    /// 로그인한다. 가끔 '사용자 정보가 일치하지 않습니다'로 실패했다가 다시 하면 성공 → 1회 자동 재시도.
    /// 실패하면 SevenDataException(쉬운 말).
    /// </summary>
    /// <param name="step">단계 이름을 알리는 통로(로그·진행 표시), 받은 이름을 그대로 돌려줌</param>
    /// <param name="shot">화면 캡처(이름)</param>
    public async Task LoginAsync(string loginUrl, string id, string pw, AppLog? log,
                                 Func<string, string> step, Func<string, Task> shot, IProgress<string>? progress)
    {
        var page = Page;
        LoginResult login = LoginResult.Timeout;
        for (int attempt = 1; attempt <= MaxLoginAttempts; attempt++)
        {
            step("로그인 화면 열기");
            await page.GotoAsync(loginUrl, new PageGotoOptions { WaitUntil = WaitUntilState.Load });
            await page.WaitForFunctionAsync("() => !!(window.nexacro && nexacro.getApplication && nexacro.getApplication())");
            await page.Locator(SelUserId).WaitForAsync();
            await WaitQuiet(page); // 넥사크로가 화면 준비를 끝낼 때까지(늦게 입력칸을 비우는 경우 대비)
            await shot(attempt == 1 ? "1-로그인화면" : $"1-로그인화면-{attempt}차");

            step("로그인");
            await FillLogin(page, id, pw, attempt, log);
            await page.Locator(SelLoginBtn).ClickAsync();
            login = await WaitLoggedIn(page);
            if (login == LoginResult.Success) break;

            await shot($"1-로그인실패-{attempt}차");
            log?.Warn($"파트너포탈 로그인 실패 ({attempt}/{MaxLoginAttempts}차, " +
                      (login == LoginResult.WrongInfo ? "포탈 안내: 사용자 정보 불일치" : "30초 안에 로그인되지 않음") + ")");
            if (attempt < MaxLoginAttempts) progress?.Report("로그인이 안 되어 다시 시도하는 중");
        }
        if (login != LoginResult.Success)
        {
            throw new SevenDataException(
                "파트너포탈 로그인에 실패했습니다.\n비밀번호가 바뀌었을 수 있습니다.\n설정 화면에서 비밀번호를 다시 입력해 주세요.");
        }
        await shot("2-로그인후");
    }

    /// <summary>넥사크로 입력칸은 키 입력 이벤트로 값을 받으므로 클릭 후 실제로 타이핑한다.</summary>
    public static async Task TypeInto(ILocator input, string text)
    {
        await input.ClickAsync();
        await input.PressAsync("Control+A");
        await input.PressAsync("Delete");
        await input.PressSequentiallyAsync(text, new() { Delay = 30 });
    }

    /// <summary>
    /// 로그인 화면 열린 직후 네트워크가 잠잠해질 때까지 잠깐 기다린다(최대 5초, 안 돼도 진행).
    /// </summary>
    private static async Task WaitQuiet(IPage page)
    {
        try { await page.WaitForLoadStateAsync(LoadState.NetworkIdle, new() { Timeout = 5_000 }); }
        catch (TimeoutException) { }
        await page.WaitForTimeoutAsync(300);
    }

    /// <summary>
    /// 아이디·비밀번호를 입력하고, 포탈 입력칸에 실제로 들어간 값이 저장된 값과 같은지 확인한다.
    /// 다르면 다시 입력한다. 기록에는 값이 아니라 글자 수만 남긴다(비밀번호 보호).
    /// </summary>
    private static async Task FillLogin(IPage page, string id, string pw, int loginAttempt, AppLog? log)
    {
        for (int t = 1; t <= MaxTypeAttempts; t++)
        {
            await TypeInto(page.Locator(SelUserId), id);
            await page.Locator(SelUserId).PressAsync("Tab");   // 넥사크로는 칸을 벗어날 때 값을 확정한다
            await TypeInto(page.Locator(SelUserPw), pw);
            await page.Locator(SelUserPw).PressAsync("Tab");

            var idCheck = await CheckField(page, SelUserId, id);
            var pwCheck = await CheckField(page, SelUserPw, pw);
            if (idCheck.Ok && pwCheck.Ok)
            {
                if (t > 1) log?.Info($"파트너포탈 로그인 입력: {t}번째 입력에서 값이 맞게 들어감 (로그인 {loginAttempt}차)");
                return;
            }
            log?.Warn($"파트너포탈 로그인 입력값이 다르게 들어감 (로그인 {loginAttempt}차, 입력 {t}/{MaxTypeAttempts}번째): " +
                      $"아이디 칸 {idCheck.Describe(id.Length)}, 비밀번호 칸 {pwCheck.Describe(pw.Length)}");
            await page.WaitForTimeoutAsync(500);
        }
        // 여러 번 해도 다르면 그대로 로그인해 보고, 실패하면 바깥에서 화면을 새로 열어 재시도한다.
    }

    private readonly record struct FieldCheck(bool Ok, int Length, string Source)
    {
        public string Describe(int expected) =>
            Ok ? $"정상({expected}자)" : $"{expected}자 중 {Length}자 들어감, 일치 안 함 [{Source}]";
    }

    /// <summary>
    /// 입력칸의 넥사크로 컴포넌트 값(포탈이 실제로 서버에 보내는 값)을 읽어 기대값과 비교한다.
    /// 컴포넌트를 찾지 못하면 화면의 입력칸(DOM) 값으로 비교한다. 비교는 브라우저 안에서 하고 결과만 받는다.
    /// </summary>
    private static async Task<FieldCheck> CheckField(IPage page, string selector, string expected)
    {
        try
        {
            var r = await page.Locator(selector).EvaluateAsync<FieldCheckJs>("""
                (el, expected) => {
                  let v = null, src = 'dom';
                  try {
                    // HTML id 'mainframe.….form.edtUserId:input' → 넥사크로 컴포넌트 경로를 따라간다
                    const parts = el.id.replace(/:input$/, '').split('.');
                    let o = nexacro.getApplication().mainframe;
                    if (o && parts[0] === o.name) {
                      for (const p of parts.slice(1)) { o = o && o[p]; }
                      if (o && 'value' in o) { v = o.value; src = 'component'; }
                    }
                  } catch (e) { }
                  if (v === null || v === undefined) { v = el.value; src = 'dom'; }
                  v = String(v ?? '');
                  return { ok: v === expected, length: v.length, source: src };
                }
                """, expected);
            return new FieldCheck(r.Ok, r.Length, r.Source ?? "?");
        }
        catch (Exception)
        {
            // 확인 자체가 안 되면 막지 않는다(로그인 결과로 판단)
            return new FieldCheck(true, expected.Length, "확인불가");
        }
    }

    private sealed class FieldCheckJs
    {
        public bool Ok { get; set; }
        public int Length { get; set; }
        public string? Source { get; set; }
    }

    /// <summary>
    /// 로그인 후 메뉴 목록(gdsMenu)이 채워지면 성공. 포탈이 '사용자 정보가 일치하지 않습니다'를 띄우면 바로 실패.
    /// 30초 안에 둘 다 아니면 시간 초과.
    /// </summary>
    private static async Task<LoginResult> WaitLoggedIn(IPage page)
    {
        var until = DateTime.Now.AddSeconds(30);
        while (DateTime.Now < until)
        {
            try
            {
                if (await page.EvaluateAsync<bool>(
                        "() => { const a = nexacro.getApplication(); return !!(a && a.gdsMenu && a.gdsMenu.getRowCount() > 0); }"))
                    return LoginResult.Success;
                if (await page.GetByText(WrongInfoText).CountAsync() > 0)
                    return LoginResult.WrongInfo;
            }
            catch (PlaywrightException) { /* 로그인 직후 화면 전환 중에는 잠깐 실패할 수 있음 */ }
            await page.WaitForTimeoutAsync(500);
        }
        return LoginResult.Timeout;
    }
}
