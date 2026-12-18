namespace Abb.Rws.Client;

public sealed partial class RwsClient
{
    /// <summary>读取操作模式钥匙开关锁定状态。</summary>
    public async Task<string> GetOperationModeLockStateAsync(CancellationToken ct = default)
    {
        var item = (await _protocol.GetAsync("rw/panel/opmode/lock-state", ct).ConfigureAwait(false)).First();
        return item.Value("lockstate") ?? string.Empty;
    }

    /// <summary>切换操作模式（仅虚拟控制器支持）。需要 ControllerControl 授权。</summary>
    public async Task SetOperationModeAsync(string opmode, CancellationToken ct = default)
    {
        if (!IsRws2Family)
        {
            throw new NotSupportedException("RWS 1.0 不提供操作模式切换");
        }

        await EnsureOperationReadyAsync(RwsOperationType.ControllerControl, ct).ConfigureAwait(false);
        var form = new Dictionary<string, string> { ["opmode"] = opmode };
        await _protocol.PostAsync("rw/panel/opmode", form, ct).ConfigureAwait(false);
    }

    /// <summary>切换操作模式（强类型，仅虚拟控制器支持）。</summary>
    public Task SetOperationModeAsync(ControllerOperationMode mode, CancellationToken ct = default) =>
        SetOperationModeAsync(RwsEnumMapper.ToRwsValue(mode), ct);

    /// <summary>确认挂起的操作模式切换。通常由人在示教器确认。</summary>
    public async Task AcknowledgeOperationModeAsync(string opmode, CancellationToken ct = default)
    {
        if (!IsRws2Family)
        {
            throw new NotSupportedException("RWS 1.0 不提供操作模式确认");
        }

        await EnsureOperationReadyAsync(RwsOperationType.ControllerControl, ct).ConfigureAwait(false);
        var form = new Dictionary<string, string> { ["opmode"] = opmode };
        await _protocol.PostAsync("rw/panel/opmode/acknowledge", form, ct).ConfigureAwait(false);
    }

    /// <summary>用 PIN 锁定操作模式切换。高风险，可能锁住模式切换。</summary>
    public async Task LockOperationModeAsync(string pin, bool permanent = true, CancellationToken ct = default)
    {
        await EnsureOperationReadyAsync(RwsOperationType.ControllerControl, ct).ConfigureAwait(false);
        var form = new Dictionary<string, string>
        {
            ["pin"] = pin,
            ["permanent"] = permanent ? "1" : "0"
        };
        var resource = IsRws2Family
            ? "rw/panel/opmode/lock"
            : "rw/panel/opmode?action=lock";
        await _protocol.PostAsync(resource, form, ct).ConfigureAwait(false);
    }

    /// <summary>用 PIN 解锁操作模式切换。</summary>
    public async Task UnlockOperationModeAsync(string pin, CancellationToken ct = default)
    {
        await EnsureOperationReadyAsync(RwsOperationType.ControllerControl, ct).ConfigureAwait(false);
        var form = new Dictionary<string, string> { ["pin"] = pin };
        var resource = IsRws2Family
            ? "rw/panel/opmode/unlock"
            : "rw/panel/opmode?action=unlock";
        await _protocol.PostAsync(resource, form, ct).ConfigureAwait(false);
    }

    /// <summary>读取碰撞检测状态。</summary>
    public async Task<string> GetCollisionDetectionStateAsync(CancellationToken ct = default)
    {
        var item = (await _protocol.GetAsync("rw/panel/coldetstate", ct).ConfigureAwait(false)).First();
        return item.Value("coldetstate") ?? string.Empty;
    }

    /// <summary>读取使能请求状态。</summary>
    public async Task<string> GetEnableRequestStateAsync(CancellationToken ct = default)
    {
        var item = (await _protocol.GetAsync("rw/panel/enreq", ct).ConfigureAwait(false)).First();
        return item.Value("enreq") ?? string.Empty;
    }

    /// <summary>设置面板语言。该资源只支持写入，无法读回；客户端会记录实际写入值。</summary>
    public async Task SetPanelLanguageAsync(string languageCode, CancellationToken ct = default)
    {
        await EnsureOperationReadyAsync(RwsOperationType.ConfigWrite, ct).ConfigureAwait(false);
        var form = new Dictionary<string, string> { ["lang-code"] = languageCode };
        var resource = IsRws2Family
            ? "rw/panel/lang"
            : "rw/panel?action=setlang";
        await _protocol.PostAsync(resource, form, ct).ConfigureAwait(false);
        LastPanelLanguageCode = languageCode;
        LastPanelLanguage = RwsEnumMapper.FromPanelLanguageCode(languageCode);
    }

    /// <summary>设置面板语言（强类型枚举）。</summary>
    public Task SetPanelLanguageAsync(PanelLanguage language, CancellationToken ct = default)
    {
        var code = RwsEnumMapper.ToPanelLanguageCode(language)
                   ?? throw new ArgumentOutOfRangeException(nameof(language), language, "不支持的面板语言");
        return SetPanelLanguageAsync(code, ct);
    }
}
