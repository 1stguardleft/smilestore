using SmileStore.Core.Logging;
using SmileStore.Core.Portal;
using SmileStore.Core.Storage;

namespace SmileStore.App.Portal;

/// <summary>
/// 앱 전체가 함께 쓰는 파트너포탈 로그인 세션 (2026-12-11 사용자 요청).
/// 한 번 로그인한 브라우저(PortalWarhClient)를 남겨 두고 발주서 재고 채우기·일정산 상세·상품 바코드가 같이 쓴다.
/// <list type="bullet">
/// <item>발주서 작성 화면에 들어가면 <see cref="Warmup"/>으로 뒤에서 미리 로그인해 둔다.</item>
/// <item>프로그램이 뜨면 <see cref="StartKeepWarm"/>으로 뒤에서 로그인하고, 사람이 쓰는 동안(마지막 조작 뒤 <see cref="ActiveWindow"/>)
/// 오래 안 써서 다시 로그인해야 할 때가 되기 전에 뒤에서 미리 다시 로그인해 둔다(2026-12-13 사용자 요청 : 버튼을 누르면 바로 쓰게).</item>
/// <item>한 번에 한 작업만 쓴다(브라우저 페이지가 하나). 다른 작업이 쓰는 중이면 끝날 때까지 기다린다.</item>
/// <item>로그인이 끊긴 응답이면 한 번만 다시 로그인해 작업을 다시 한다(조회 전용 작업만, 저장은 retryOnExpired=false).</item>
/// <item>오래(<see cref="IdleLimit"/>) 안 썼으면 쓰기 전에 새로 로그인한다.</item>
/// <item>미리 로그인이 실패하면 이번 실행에서는 다시 미리 하지 않는다(계정 잠김 방지). 버튼을 누르면 그때 다시 해 본다.</item>
/// </list>
/// 일정산의 세븐 엑셀 받기(PlaywrightSevenDownloader)는 화면 조작·다운로드라 따로 로그인한다.
/// </summary>
internal sealed class PortalSession
{
    public static readonly TimeSpan IdleLimit = TimeSpan.FromMinutes(20);

    /// <summary>IdleLimit이 되기 이만큼 전에 뒤에서 미리 다시 로그인한다.</summary>
    public static readonly TimeSpan RefreshMargin = TimeSpan.FromMinutes(2);

    /// <summary>마지막 조작(마우스·키보드) 뒤 이 시간까지만 로그인을 유지한다(켜 두고 자리를 비우면 계속 로그인하지 않게).</summary>
    public static readonly TimeSpan ActiveWindow = TimeSpan.FromHours(1);

    private System.Threading.Timer? _keepWarm;
    private DateTime _lastActivity = DateTime.Now;

    private readonly SettingsRepository _settings;
    private readonly AppLog _log;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private PortalWarhClient? _client;
    private string? _user;
    private DateTime _lastUsed;
    private bool _warming;
    private bool _warmFailed;
    private bool _closed;

    public PortalSession(SettingsRepository settings, AppLog log)
    {
        _settings = settings;
        _log = log;
    }

    /// <summary>로그인해 둔 세션이 있는지(오래되지 않은).</summary>
    public bool IsReady => _client is not null && DateTime.Now - _lastUsed < IdleLimit;

    /// <summary>
    /// 뒤에서 미리 로그인한다. 아이디·비밀번호가 없거나, 이미 로그인돼 있거나, 하는 중이거나, 앞서 미리 로그인이 실패했으면 아무것도 안 한다.
    /// 화면을 막지 않고 오류도 띄우지 않는다(로그만).
    /// </summary>
    public void Warmup()
    {
        if (_closed || _warming || _warmFailed || IsReady) return;
        if (string.IsNullOrWhiteSpace(_settings.Get(SettingsRepository.KeyPortalId)) || !_settings.HasPortalPassword()) return;
        _warming = true;
        _ = Task.Run(async () =>
        {
            try
            {
                if (!await _gate.WaitAsync(0)) return;   // 다른 작업이 이미 쓰는 중이면 그쪽이 로그인한다
                try
                {
                    _log.Info("파트너포탈 미리 로그인 (뒤에서)");
                    await EnsureAsync(null);
                    _log.Info("파트너포탈 미리 로그인 완료");
                }
                finally { _gate.Release(); }
            }
            catch (Exception ex)
            {
                _warmFailed = true;
                _log.Warn($"파트너포탈 미리 로그인 실패 (버튼을 누르면 다시 시도): {ex.Message.Replace('\n', ' ')}");
            }
            finally { _warming = false; }
        });
    }

    /// <summary>사용자가 프로그램을 조작했음을 알린다(마우스·키보드). 로그인 유지 여부 판단용.</summary>
    public void NoteActivity() => _lastActivity = DateTime.Now;

    /// <summary>
    /// 로그인 유지를 시작한다 : 처음 delay 뒤 한 번, 그다음 1분마다 확인해서
    /// 로그인이 없거나 곧 오래돼 다시 로그인해야 하면 뒤에서 (다시) 로그인한다. 사람이 안 쓰는 동안·미리 로그인 실패 뒤에는 하지 않는다.
    /// </summary>
    public void StartKeepWarm(TimeSpan delay)
    {
        if (_keepWarm is not null) return;
        _keepWarm = new System.Threading.Timer(_ => KeepWarmTick(), null, delay, TimeSpan.FromMinutes(1));
    }

    private void KeepWarmTick()
    {
        if (_closed || _warming || _warmFailed) return;
        if (DateTime.Now - _lastActivity > ActiveWindow) return;
        if (_client is not null && DateTime.Now - _lastUsed < IdleLimit - RefreshMargin) return;
        if (string.IsNullOrWhiteSpace(_settings.Get(SettingsRepository.KeyPortalId)) || !_settings.HasPortalPassword()) return;
        _warming = true;
        _ = Task.Run(async () =>
        {
            try
            {
                if (!await _gate.WaitAsync(0)) return;   // 다른 작업이 쓰는 중이면 다음 번에
                try
                {
                    if (_client is not null)
                    {
                        _log.Info("파트너포탈 로그인 유지 : 곧 오래돼 뒤에서 다시 로그인");
                        await DropAsync();
                    }
                    else _log.Info("파트너포탈 미리 로그인 (프로그램 시작·로그인 유지, 뒤에서)");
                    await EnsureAsync(null);
                    _log.Info("파트너포탈 미리 로그인 완료");
                }
                finally { _gate.Release(); }
            }
            catch (Exception ex)
            {
                _warmFailed = true;
                _log.Warn($"파트너포탈 미리 로그인 실패 (버튼을 누르면 다시 시도): {ex.Message.Replace('\n', ' ')}");
            }
            finally { _warming = false; }
        });
    }

    /// <summary>
    /// 로그인된 세션으로 작업한다(없으면 로그인). 로그인이 끊긴 응답이면 retryOnExpired일 때 한 번 다시 로그인해 작업을 처음부터 다시 한다.
    /// </summary>
    public async Task<T> UseAsync<T>(Func<PortalWarhClient, Task<T>> work, IProgress<string>? progress = null, bool retryOnExpired = true)
    {
        if (!await _gate.WaitAsync(0))
        {
            progress?.Report("다른 포탈 작업이 끝나길 기다리는 중");
            await _gate.WaitAsync();
        }
        try
        {
            var client = await EnsureAsync(progress);
            try
            {
                var r = await work(client);
                _lastUsed = DateTime.Now;
                return r;
            }
            catch (SevenSessionExpiredException) when (retryOnExpired)
            {
                _log.Warn("파트너포탈 로그인이 끊겨 다시 로그인한 뒤 다시 함");
                await DropAsync();
                client = await EnsureAsync(progress);
                var r = await work(client);
                _lastUsed = DateTime.Now;
                return r;
            }
            catch (SevenSessionExpiredException)
            {
                await DropAsync();
                throw;
            }
        }
        finally { _gate.Release(); }
    }

    public Task UseAsync(Func<PortalWarhClient, Task> work, IProgress<string>? progress = null, bool retryOnExpired = true)
        => UseAsync<bool>(async c => { await work(c); return true; }, progress, retryOnExpired);

    /// <summary>프로그램을 닫을 때 브라우저를 닫는다.</summary>
    public void Close()
    {
        _closed = true;
        _keepWarm?.Dispose();
        _keepWarm = null;
        var c = _client;
        _client = null;
        if (c is null) return;
        try { Task.Run(async () => await c.DisposeAsync()).Wait(TimeSpan.FromSeconds(5)); }
        catch (Exception ex) { _log.Warn($"파트너포탈 브라우저 닫기 실패: {ex.Message}"); }
    }

    // _gate를 잡은 상태에서만 부른다
    private async Task<PortalWarhClient> EnsureAsync(IProgress<string>? progress)
    {
        if (_closed) throw new SevenDataException("프로그램을 닫는 중이에요.");
        var id = _settings.Get(SettingsRepository.KeyPortalId);
        if (_client is not null && (_user != id || DateTime.Now - _lastUsed >= IdleLimit))
        {
            _log.Info(_user != id ? "파트너포탈 아이디가 바뀌어 다시 로그인" : "파트너포탈을 오래 안 써서 다시 로그인");
            await DropAsync();
        }
        if (_client is not null)
        {
            _log.Info("파트너포탈 로그인 세션 재사용");
            return _client;
        }
        progress?.Report("로그인 중");
        _client = await PortalWarhClient.OpenAsync(_settings, _log, progress);
        _user = id;
        _lastUsed = DateTime.Now;
        _warmFailed = false;
        return _client;
    }

    private async Task DropAsync()
    {
        var c = _client;
        _client = null;
        if (c is null) return;
        try { await c.DisposeAsync(); }
        catch (Exception ex) { _log.Warn($"파트너포탈 브라우저 닫기 실패: {ex.Message}"); }
    }
}
