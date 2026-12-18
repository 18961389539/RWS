using System.Diagnostics;
using System.Globalization;

namespace Abb.Rws.Client;

/// <summary>控制器时间信息：UTC、本地时间、时区、时间服务器与同步状态。</summary>
public sealed record ControllerTimeInfo(
    DateTimeOffset UtcTime,
    DateTimeOffset LocalTime,
    string TimeZoneName,
    string TimeServer,
    string TimeServerStatus,
    string SyncStatus,
    string RawDateTime);

/// <summary>备份任务进度。</summary>
public sealed record BackupProgress(
    BackupState State,
    string RawState,
    int? Percentage,
    string? Phase,
    string? Error,
    string? Location,
    DateTimeOffset Timestamp);

/// <summary>备份任务结果。</summary>
public sealed record BackupResult(
    bool Success,
    BackupState FinalState,
    string? BackupPath,
    string? Location,
    string? Error,
    TimeSpan Duration,
    bool TimedOut,
    bool Cancelled);

/// <summary>备份恢复结果。</summary>
public sealed record RestoreResult(
    bool Success,
    string? BackupPath,
    bool RestartRequired,
    bool Reconnected,
    string? Message,
    Exception? Error = null);

public sealed partial class RwsClient
{
    /// <summary>读取控制器时钟（UTC）。</summary>
    public async Task<ControllerClockInfo> GetSystemClockAsync(CancellationToken ct = default)
    {
        var item = (await _protocol.GetAsync("ctrl/clock", ct).ConfigureAwait(false)).First();
        return new ControllerClockInfo(item.Value("datetime") ?? string.Empty);
    }

    /// <summary>读取控制器时区。</summary>
    public async Task<string> GetTimeZoneAsync(CancellationToken ct = default)
    {
        var item = (await _protocol.GetAsync("ctrl/clock/timezone", ct).ConfigureAwait(false)).First();
        return item.Value("timezone") ?? item.Value("name") ?? item.Title ?? string.Empty;
    }

    /// <summary>读取控制器时间服务器。</summary>
    public async Task<string> GetTimeServerAsync(CancellationToken ct = default)
    {
        var result = await _protocol.GetAsync("ctrl/clock/timeserver", ct).ConfigureAwait(false);
        var item = result.Items.FirstOrDefault();
        return item?.Value("timeserver") ?? item?.Value("name") ?? string.Empty;
    }

    /// <summary>
    /// 读取控制器时间（DateTimeOffset）：UTC 时间、本地时间、时区、时间服务器与同步状态。
    /// </summary>
    public async Task<ControllerTimeInfo> GetControllerTimeAsync(CancellationToken ct = default)
    {
        var clock = await GetSystemClockAsync(ct).ConfigureAwait(false);
        var utc = ParseControllerUtc(clock.DateTime);

        var timeZoneName = string.Empty;
        try
        {
            timeZoneName = await GetTimeZoneAsync(ct).ConfigureAwait(false);
        }
        catch (RwsException)
        {
        }

        var timeServer = string.Empty;
        var timeServerStatus = string.Empty;
        var syncStatus = string.Empty;
        try
        {
            var result = await _protocol.GetAsync("ctrl/clock/timeserver", ct).ConfigureAwait(false);
            var item = result.Items.FirstOrDefault();
            if (item is not null)
            {
                timeServer = item.Value("timeserver") ?? item.Value("name") ?? string.Empty;
                timeServerStatus = item.Value("status") ?? item.Value("timeserver-status") ?? string.Empty;
                syncStatus = item.Value("sync-status") ?? item.Value("synchronized") ?? string.Empty;
            }
        }
        catch (RwsException)
        {
        }

        var local = utc;
        if (!string.IsNullOrEmpty(timeZoneName))
        {
            try
            {
                var zone = TimeZoneInfo.FindSystemTimeZoneById(timeZoneName);
                local = TimeZoneInfo.ConvertTime(utc, zone);
            }
            catch (Exception)
            {
                // 控制器时区数据库名称在当前系统上不可用，保留 UTC
            }
        }

        return new ControllerTimeInfo(utc, local, timeZoneName, timeServer, timeServerStatus, syncStatus,
            clock.DateTime);
    }

    internal static DateTimeOffset ParseControllerUtc(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return DateTimeOffset.MinValue;
        }

        var normalized = raw.Trim().Replace(" T", " ", StringComparison.Ordinal);
        if (DateTimeOffset.TryParse(normalized, CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var offset))
        {
            return offset;
        }

        if (DateTime.TryParse(normalized, CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var dateTime))
        {
            return new DateTimeOffset(DateTime.SpecifyKind(dateTime, DateTimeKind.Utc));
        }

        return DateTimeOffset.MinValue;
    }

    /// <summary>读取控制器网络接口配置。</summary>
    public async Task<IReadOnlyList<NetworkInterfaceInfo>> GetNetworkSettingsAsync(
        CancellationToken ct = default)
    {
        var result = await _protocol.GetAsync("ctrl/network", ct).ConfigureAwait(false);
        return result.Items
            .Where(item => item.Type == "ctrl-netw")
            .Select(item => new NetworkInterfaceInfo(
                item.Title ?? string.Empty,
                item.Value("logical-name") ?? string.Empty,
                item.Value("network") ?? string.Empty,
                item.Value("addr") ?? string.Empty,
                item.Value("mask") ?? string.Empty,
                string.Equals(item.Value("dhcp"), "Enabled", StringComparison.OrdinalIgnoreCase),
                item.Value("gateway"))).ToList();
    }

    /// <summary>读取备份/恢复状态，如 Backup Ready、Backup in progress。</summary>
    public async Task<string> GetBackupStateAsync(CancellationToken ct = default)
    {
        var item = (await _protocol.GetAsync("ctrl/backup/state", ct).ConfigureAwait(false)).First();
        return item.Value("backup-state") ?? item.Title ?? string.Empty;
    }

    /// <summary>创建控制器备份（异步）。返回进度 Location。需要 Backup 授权。</summary>
    public async Task<string?> CreateBackupAsync(string backupPath, bool archive = true,
        CancellationToken ct = default)
    {
        await EnsureOperationReadyAsync(RwsOperationType.Backup, ct).ConfigureAwait(false);
        ArgumentException.ThrowIfNullOrWhiteSpace(backupPath);
        var form = new Dictionary<string, string>
        {
            ["backup"] = backupPath,
            ["archive"] = archive ? "TRUE" : "FALSE"
        };
        var result = await _protocol.PostAsync("ctrl/backup?action=backup", form, ct).ConfigureAwait(false);
        RecordAudit("Backup", "Create", backupPath, true, $"Location={result.Location}");
        return result.Location;
    }

    /// <summary>读取备份任务当前进度（百分比、阶段、错误信息）。</summary>
    public async Task<BackupProgress> GetBackupProgressAsync(string? location = null,
        CancellationToken ct = default)
    {
        var resource = string.IsNullOrEmpty(location) ? "ctrl/backup/state" : location!;
        Internal.RwsResult result;
        try
        {
            result = await _protocol.GetAsync(resource, ct).ConfigureAwait(false);
        }
        catch (RwsException) when (!string.IsNullOrEmpty(location))
        {
            result = await _protocol.GetAsync("ctrl/backup/state", ct).ConfigureAwait(false);
        }

        var item = result.Items.FirstOrDefault() ?? new Internal.RwsItem();
        var rawState = item.Value("backup-state") ?? item.Value("state") ?? item.Title ?? string.Empty;
        var state = RwsEnumMapper.MapBackupState(rawState);
        var percentage = ParseNullableInt(item.Value("progress") ?? item.Value("percent") ??
                                         item.Value("percentage"));
        var phase = item.Value("phase") ?? item.Value("step") ?? item.Value("current-phase");
        var error = item.Value("error") ?? item.Value("message") ?? item.Value("errmsg");
        if (string.IsNullOrEmpty(error))
        {
            error = null;
        }

        return new BackupProgress(state, rawState, percentage, phase, error, location, DateTimeOffset.UtcNow);
    }

    /// <summary>
    /// 等待备份任务完成，支持进度回调、超时与取消。
    /// </summary>
    public async Task<BackupResult> WaitForBackupCompletionAsync(string? location = null,
        TimeSpan? timeout = null, IProgress<BackupProgress>? progress = null, string? backupPath = null,
        CancellationToken ct = default)
    {
        var effectiveTimeout = timeout is { } t && t > TimeSpan.Zero
            ? t
            : _options.BackupTimeout > TimeSpan.Zero
                ? _options.BackupTimeout
                : TimeSpan.FromMinutes(30);
        var pollInterval = _options.BackupPollInterval > TimeSpan.Zero
            ? _options.BackupPollInterval
            : TimeSpan.FromSeconds(2);

        var stopwatch = Stopwatch.StartNew();
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(effectiveTimeout);

        BackupProgress? last = null;
        try
        {
            while (true)
            {
                last = await GetBackupProgressAsync(location, timeoutCts.Token).ConfigureAwait(false);
                progress?.Report(last);

                if (last.State is BackupState.Completed or BackupState.Ready && !IsBackupInProgress(last))
                {
                    if (last.State == BackupState.Completed || last.Percentage is null or 100)
                    {
                        return new BackupResult(true, BackupState.Completed, backupPath, location, null,
                            stopwatch.Elapsed, false, false);
                    }
                }

                if (last.State == BackupState.Failed || !string.IsNullOrEmpty(last.Error))
                {
                    return new BackupResult(false, BackupState.Failed, backupPath, location, last.Error,
                        stopwatch.Elapsed, false, false);
                }

                await Task.Delay(pollInterval, timeoutCts.Token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return new BackupResult(false, last?.State ?? BackupState.Unknown, backupPath, location,
                "备份已取消", stopwatch.Elapsed, false, true);
        }
        catch (OperationCanceledException)
        {
            return new BackupResult(false, last?.State ?? BackupState.Unknown, backupPath, location,
                $"备份超时（{effectiveTimeout}）", stopwatch.Elapsed, true, false);
        }
        catch (Exception ex)
        {
            return new BackupResult(false, last?.State ?? BackupState.Unknown, backupPath, location,
                RwsSecretRedactor.Redact(ex.Message), stopwatch.Elapsed, false, false);
        }
    }

    private static bool IsBackupInProgress(BackupProgress progress)
    {
        var text = (progress.RawState ?? string.Empty).ToLowerInvariant();
        return text.Contains("in progress", StringComparison.Ordinal) ||
               text.Contains("inprogress", StringComparison.Ordinal) ||
               (progress.Percentage is { } percent and < 100);
    }

    /// <summary>检查备份是否可恢复。</summary>
    public async Task<string> CheckRestoreAsync(string backupPath, string ignore = "none",
        bool includeControllerSettings = true, bool includeSafetySettings = true, string include = "all",
        CancellationToken ct = default)
    {
        var query = "ctrl/backup?action=check-restore" +
                    $"&backup={Uri.EscapeDataString(backupPath)}" +
                    $"&ignore={Uri.EscapeDataString(ignore)}" +
                    $"&include-cs={(includeControllerSettings ? "true" : "false")}" +
                    $"&includess={(includeSafetySettings ? "true" : "false")}" +
                    $"&include={Uri.EscapeDataString(include)}";
        var item = (await _protocol.GetAsync(query, ct).ConfigureAwait(false)).First();
        return item.Value("status") ?? string.Empty;
    }

    /// <summary>恢复备份；成功后控制器会重启。高风险操作，需要 Restore 授权。</summary>
    public async Task RestoreBackupAsync(string backupPath, string ignore = "none", bool deleteDirectory = true,
        bool includeControllerSettings = true, bool includeSafetySettings = true, string include = "all",
        CancellationToken ct = default)
    {
        await EnsureOperationReadyAsync(RwsOperationType.Restore, ct).ConfigureAwait(false);
        ArgumentException.ThrowIfNullOrWhiteSpace(backupPath);
        var form = new Dictionary<string, string>
        {
            ["backup"] = backupPath,
            ["ignore"] = ignore,
            ["delete-dir"] = deleteDirectory ? "true" : "false",
            ["include-cs"] = includeControllerSettings ? "true" : "false",
            ["include-ss"] = includeSafetySettings ? "true" : "false",
            ["include"] = include
        };
        await _protocol.PostAsync("ctrl/backup?action=restore", form, ct).ConfigureAwait(false);
        RecordAudit("Backup", "Restore", backupPath, true);
    }

    /// <summary>
    /// 完整恢复流程：恢复前校验 → 恢复 → 等待控制器重启 → 重新连接。
    /// 需要 Restore 授权，并建议通过 <see cref="RwsAdminClient"/> 调用。
    /// </summary>
    public async Task<RestoreResult> RestoreBackupWithReconnectAsync(string backupPath, string ignore = "none",
        bool deleteDirectory = true, bool includeControllerSettings = true, bool includeSafetySettings = true,
        string include = "all", TimeSpan? reconnectTimeout = null, CancellationToken ct = default)
    {
        await EnsureOperationReadyAsync(RwsOperationType.Restore, ct).ConfigureAwait(false);
        ArgumentException.ThrowIfNullOrWhiteSpace(backupPath);

        try
        {
            var status = await CheckRestoreAsync(backupPath, ignore, includeControllerSettings,
                includeSafetySettings, include, ct).ConfigureAwait(false);
            var lower = status.ToLowerInvariant();
            if (lower.Contains("fail", StringComparison.Ordinal) ||
                lower.Contains("error", StringComparison.Ordinal) ||
                lower.Contains("not possible", StringComparison.Ordinal))
            {
                return new RestoreResult(false, backupPath, true, false,
                    $"恢复前校验未通过：{status}");
            }
        }
        catch (RwsException ex) when (ex.HttpStatusCode is 404 or 405)
        {
            // 旧版本不提供 check-restore，继续执行恢复
        }

        await RestoreBackupAsync(backupPath, ignore, deleteDirectory, includeControllerSettings,
            includeSafetySettings, include, ct).ConfigureAwait(false);

        var timeout = reconnectTimeout is { } t && t > TimeSpan.Zero ? t : TimeSpan.FromMinutes(5);
        var reconnected = await WaitForReconnectAsync(timeout, ct).ConfigureAwait(false);
        return new RestoreResult(true, backupPath, RestartRequired: true, Reconnected: reconnected,
            reconnected ? "恢复完成并已重新连接" : "恢复指令已接受，控制器尚未恢复响应");
    }

    /// <summary>等待控制器重启后恢复响应。</summary>
    public async Task<bool> WaitForReconnectAsync(TimeSpan? timeout = null, CancellationToken ct = default)
    {
        var effectiveTimeout = timeout is { } t && t > TimeSpan.Zero ? t : TimeSpan.FromMinutes(5);
        var deadline = DateTimeOffset.UtcNow + effectiveTimeout;
        var delay = TimeSpan.FromSeconds(1);
        while (DateTimeOffset.UtcNow < deadline && !ct.IsCancellationRequested)
        {
            try
            {
                await _protocol.GetAsync("rw/system", ct).ConfigureAwait(false);
                SetConnectionState(RwsConnectionState.Connected, "控制器已重新响应");
                return true;
            }
            catch (Exception)
            {
                await Task.Delay(delay, ct).ConfigureAwait(false);
                delay = TimeSpan.FromMilliseconds(Math.Min(delay.TotalMilliseconds * 1.5, 5000));
            }
        }

        return false;
    }

    /// <summary>重启或关闭控制器。高风险操作；mode 可为 restart/xstart/shutdown/istart/pstart/bstart。</summary>
    public async Task RestartControllerAsync(string mode = "restart", CancellationToken ct = default)
    {
        await EnsureOperationReadyAsync(RwsOperationType.ControllerRestart, ct).ConfigureAwait(false);
        var form = new Dictionary<string, string> { ["restart-mode"] = mode };
        await _protocol.PostAsync("ctrl", form, ct).ConfigureAwait(false);
        RecordAudit("Controller", "Restart", BaseUri.ToString(), true, $"mode={mode}");
    }

    /// <summary>设置控制器时钟（UTC）。需要 ControllerControl 授权。</summary>
    public async Task SetSystemClockAsync(DateTime utc, CancellationToken ct = default)
    {
        await EnsureOperationReadyAsync(RwsOperationType.ControllerControl, ct).ConfigureAwait(false);
        var form = new Dictionary<string, string>
        {
            ["sys-clock-year"] = utc.Year.ToString(CultureInfo.InvariantCulture),
            ["sys-clock-month"] = utc.Month.ToString("00", CultureInfo.InvariantCulture),
            ["sys-clock-day"] = utc.Day.ToString("00", CultureInfo.InvariantCulture),
            ["sys-clock-hour"] = utc.Hour.ToString("00", CultureInfo.InvariantCulture),
            ["sys-clock-min"] = utc.Minute.ToString("00", CultureInfo.InvariantCulture),
            ["sys-clock-sec"] = utc.Second.ToString("00", CultureInfo.InvariantCulture)
        };
        await _protocol.PutFormAsync("ctrl/clock", form, ct).ConfigureAwait(false);
    }

    /// <summary>设置控制器时区（tz database 名称，如 Asia/Shanghai）。</summary>
    public async Task SetTimeZoneAsync(string timeZone, CancellationToken ct = default)
    {
        await EnsureOperationReadyAsync(RwsOperationType.ConfigWrite, ct).ConfigureAwait(false);
        var form = new Dictionary<string, string> { ["timezone"] = timeZone };
        await _protocol.PostAsync("ctrl/clock/timezone?action=set-timezone", form, ct).ConfigureAwait(false);
    }

    /// <summary>设置控制器时间服务器。</summary>
    public async Task SetTimeServerAsync(string timeServer, CancellationToken ct = default)
    {
        await EnsureOperationReadyAsync(RwsOperationType.ConfigWrite, ct).ConfigureAwait(false);
        var form = new Dictionary<string, string> { ["timeserver"] = timeServer };
        await _protocol.PostAsync("ctrl/clock/timeserver?action=set-timeserver", form, ct).ConfigureAwait(false);
    }

    /// <summary>设置控制器网络配置；method 为 fixip/dhcp/noip。高风险操作，需重启生效。</summary>
    public async Task SetNetworkSettingsAsync(string method, string? address = null, string? mask = null,
        string? gateway = null, CancellationToken ct = default)
    {
        await EnsureOperationReadyAsync(RwsOperationType.ConfigWrite, ct).ConfigureAwait(false);
        var form = new Dictionary<string, string> { ["method"] = method };
        if (!string.IsNullOrEmpty(address))
        {
            form["address"] = address;
        }

        if (!string.IsNullOrEmpty(mask))
        {
            form["mask"] = mask;
        }

        if (!string.IsNullOrEmpty(gateway))
        {
            form["gateway"] = gateway;
        }

        await _protocol.PostAsync("ctrl/network?action=set", form, ct).ConfigureAwait(false);
    }

    private static int? ParseNullableInt(string? text) =>
        int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) ? value : null;
}
