namespace Abb.Rws.Client;

public sealed partial class RwsClient
{
    /// <summary>设置电机上下电。需要 ControllerControl 授权，执行前检查安全状态。</summary>
    public async Task SetControllerStateAsync(bool motorOn, CancellationToken ct = default)
    {
        await EnsureOperationReadyAsync(RwsOperationType.ControllerControl, ct).ConfigureAwait(false);
        var form = new Dictionary<string, string> { ["ctrl-state"] = motorOn ? "motoron" : "motoroff" };
        var resource = IsRws2Family
            ? "rw/panel/ctrl-state"
            : "rw/panel/ctrlstate?action=setctrlstate";
        await _protocol.PostAsync(resource, form, ct).ConfigureAwait(false);
    }

    /// <summary>读取事件日志单条详情。</summary>
    public async Task<AbbEventLogEntry> GetEventLogMessageAsync(int domain, long sequenceNumber,
        CancellationToken ct = default)
    {
        var resource = $"rw/elog/{domain}/{sequenceNumber}?lang=en";
        var item = (await _protocol.GetAsync(resource, ct).ConfigureAwait(false)).First();
        return ParseEventLog(item, domain, sequenceNumber);
    }

    /// <summary>清空一个事件日志域。需要 ControllerControl 授权。</summary>
    public async Task ClearEventLogAsync(int domain = 0, CancellationToken ct = default)
    {
        await EnsureOperationReadyAsync(RwsOperationType.ControllerControl, ct).ConfigureAwait(false);
        var resource = IsRws2Family
            ? $"rw/elog/{domain}/clear"
            : $"rw/elog/{domain}?action=clear";
        await _protocol.PostAsync(resource, null, ct).ConfigureAwait(false);
    }

    /// <summary>清空全部事件日志域。需要 ControllerControl 授权。</summary>
    public async Task ClearAllEventLogsAsync(CancellationToken ct = default)
    {
        await EnsureOperationReadyAsync(RwsOperationType.ControllerControl, ct).ConfigureAwait(false);
        var resource = IsRws2Family
            ? "rw/elog/clearall"
            : "rw/elog?action=clearall";
        await _protocol.PostAsync(resource, null, ct).ConfigureAwait(false);
    }
}
