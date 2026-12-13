using Microsoft.Playwright;
using SmileStore.Core.Logging;
using SmileStore.Core.Portal;
using SmileStore.Core.Storage;

namespace SmileStore.App.Portal;

/// <summary>
/// 파트너포탈 [입고 및 조정] 탭 API를 로그인한 브라우저 안에서 부른다 (requirement 5.8, analysis 4.7).
/// 세션 쿠키가 HttpOnly라 밖으로 꺼내지 않고, 포탈 페이지 안에서 fetch로 보낸다(화면이 보내는 것과 같은 출처·쿠키).
/// [입고 및 조정] 목록(PPOD0140) 조회·입고수량 저장(5.8, 2026-12-13), 직납 재고 현황(PPOD0130)·마감 내역(PPOD0160)은 조회만.
/// </summary>
internal sealed class PortalWarhClient : IAsyncDisposable
{
    private readonly PortalBrowser _portal;
    private readonly AppLog? _log;
    private string _wmonId = "";

    public SevenWarhApi Api { get; }

    /// <summary>직납 재고 현황 조회(PPOD0130, 조회 전용). 발주서 재고 채우기에 쓴다.</summary>
    public SevenStockApi Stock { get; }

    /// <summary>직납 마감 내역 조회(PPOD0160, 조회 전용). 월정산 화면에 쓴다.</summary>
    public SevenCloseApi Close { get; }

    private PortalWarhClient(PortalBrowser portal, AppLog? log)
    {
        _portal = portal;
        _log = log;
        Api = new SevenWarhApi(PostAsync, () => _wmonId);
        Stock = new SevenStockApi(PostAsync, () => _wmonId);
        Close = new SevenCloseApi(PostAsync, () => _wmonId);
    }

    /// <summary>브라우저를 열고 로그인한다. 실패하면 SevenDataException.</summary>
    public static async Task<PortalWarhClient> OpenAsync(SettingsRepository settings, AppLog? log, IProgress<string>? progress = null)
    {
        var id = settings.Get(SettingsRepository.KeyPortalId);
        var pw = settings.GetPortalPassword();
        if (string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(pw))
            throw new SevenDataException("파트너포탈 아이디/비밀번호가 설정되어 있지 않습니다.\n설정 화면에서 입력해 주세요.");
        var loginUrl = settings.Get(SettingsRepository.KeyPortalLoginUrl, PortalBrowser.DefaultLoginUrl)!;
        bool show = settings.Get(SettingsRepository.KeyPortalShowBrowser) == "1";

        var portal = await PortalBrowser.LaunchAsync(show);
        try
        {
            await portal.LoginAsync(loginUrl, id, pw, log,
                name => { log?.Info($"파트너포탈(입고 API) 단계: {name}"); progress?.Report(name); return name; },
                _ => Task.CompletedTask, progress);
            var client = new PortalWarhClient(portal, log);
            await client.RefreshWmonIdAsync();
            return client;
        }
        catch (TimeoutException ex)
        {
            await portal.DisposeAsync();
            log?.Error("파트너포탈(입고 API) 로그인 시간 초과", ex);
            throw new SevenDataException("파트너포탈 접속에 시간이 너무 오래 걸립니다.\n인터넷 연결을 확인한 뒤 다시 해 주세요.", ex);
        }
        catch (PlaywrightException ex)
        {
            await portal.DisposeAsync();
            log?.Error("파트너포탈(입고 API) 브라우저 오류", ex);
            throw new SevenDataException("파트너포탈에 접속하지 못했습니다.\n잠시 뒤 다시 해 주세요.", ex);
        }
        catch
        {
            await portal.DisposeAsync();
            throw;
        }
    }

    public ValueTask DisposeAsync() => _portal.DisposeAsync();

    private async Task RefreshWmonIdAsync()
    {
        var cookies = await _portal.Context.CookiesAsync([new Uri(_portal.Page.Url).GetLeftPart(UriPartial.Authority)]);
        _wmonId = cookies.FirstOrDefault(c => c.Name == "WMONID")?.Value ?? "";
        if (_wmonId.Length == 0) _log?.Warn("파트너포탈 WMONID 쿠키가 없음 (빈 값으로 보냄)");
    }

    // 포탈 페이지 안에서 fetch : 캡처한 화면 요청과 같은 헤더(analysis 4.7)
    private const string FetchJs = """
        async ([path, body]) => {
          const r = await fetch(path, {
            method: 'POST',
            credentials: 'include',
            cache: 'no-store',
            headers: {
              'Content-Type': 'text/plain',
              'Accept': 'application/xml, text/xml, */*',
              'sys-content-type': 'PlatformSsv',
              'X-Requested-With': 'Fetch',
              'Cache-Control': 'no-cache, no-store',
              'Pragma': 'no-cache',
              'Expires': '-1',
              'If-Modified-Since': 'Sat, 01 Jan 2000 00:00:00 GMT'
            },
            body
          });
          return { status: r.status, body: await r.text() };
        }
        """;

    private async Task<SsvHttpResult> PostAsync(string path, string body, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        try
        {
            var r = await _portal.Page.EvaluateAsync<FetchResult>(FetchJs, new object[] { path, body });
            _log?.Info($"파트너포탈 API {path} → HTTP {r.Status}, {r.Body?.Length ?? 0}자");
            return new SsvHttpResult(r.Status, r.Body ?? "");
        }
        catch (PlaywrightException ex)
        {
            _log?.Error($"파트너포탈 API 호출 실패 {path}", ex);
            throw new SevenDataException("파트너포탈에 요청을 보내지 못했습니다.\n잠시 뒤 다시 해 주세요.", ex);
        }
    }

    private sealed class FetchResult
    {
        public int Status { get; set; }
        public string? Body { get; set; }
    }
}
