namespace Abb.Rws.Client;

/// <summary>高权限管理客户端可执行的操作范围。必须显式声明。</summary>
[Flags]
public enum RwsAdminScope
{
    None = 0,
    ControllerRestart = 1 << 0,
    BackupRestore = 1 << 1,
    SafetyOperations = 1 << 2,
    SystemUpdate = 1 << 3,
    UserAdministration = 1 << 4,
    All = ControllerRestart | BackupRestore | SafetyOperations | SystemUpdate | UserAdministration
}

/// <summary>创建高权限管理客户端时的显式授权选项。</summary>
public sealed class RwsAdminOptions
{
    /// <summary>允许执行的管理操作范围，默认无权限。</summary>
    public RwsAdminScope Scope { get; set; } = RwsAdminScope.None;

    /// <summary>是否已由人工确认高风险操作（部分客户端要求为 true）。</summary>
    public bool ConfirmDangerousOperations { get; set; }

    /// <summary>可选的额外审计回调。</summary>
    public Action<RwsAuditEntry>? AuditSink { get; set; }
}

/// <summary>
/// 高权限管理客户端：把控制器重启、备份恢复、安全操作、系统升级和用户管理从普通业务客户端中隔离出来。
/// 必须通过 <see cref="Create"/> 显式声明授权范围后才能创建，并且底层 <see cref="RwsClientOptions"/> 仍需开启对应 Allow* 开关。
/// </summary>
public sealed class RwsAdminClient
{
    private readonly RwsClient _client;
    private readonly RwsAdminOptions _options;

    private RwsAdminClient(RwsClient client, RwsAdminOptions options)
    {
        _client = client;
        _options = options;
    }

    /// <summary>创建高权限客户端。Scope 不能为空。</summary>
    public static RwsAdminClient Create(RwsClient client, RwsAdminOptions options)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(options);
        if (options.Scope == RwsAdminScope.None)
        {
            throw new RwsOperationRejectedException("创建 RwsAdminClient 必须显式声明 RwsAdminScope")
            {
                Category = RwsErrorCategory.OperationRejected,
                SuggestedAction = "在 RwsAdminOptions.Scope 中声明需要的高权限操作范围",
                ControllerAddress = client.BaseUri
            };
        }

        if (options.Scope.HasFlag(RwsAdminScope.SafetyOperations) && !options.ConfirmDangerousOperations)
        {
            throw new RwsOperationRejectedException("包含安全控制器操作时必须设置 ConfirmDangerousOperations=true")
            {
                Category = RwsErrorCategory.OperationRejected,
                SuggestedAction = "确认现场安全后显式设置 RwsAdminOptions.ConfirmDangerousOperations=true",
                ControllerAddress = client.BaseUri
            };
        }

        return new RwsAdminClient(client, options);
    }

    /// <summary>授权范围。</summary>
    public RwsAdminScope Scope => _options.Scope;

    // ── 控制器重启 ────────────────────────────────────────────────────────

    public Task RestartControllerAsync(string mode = "restart", CancellationToken ct = default)
    {
        EnsureScope(RwsAdminScope.ControllerRestart, "RestartController");
        return _client.RestartControllerAsync(mode, ct);
    }

    // ── 备份与恢复 ────────────────────────────────────────────────────────

    public Task<string?> CreateBackupAsync(string backupPath, bool archive = true,
        CancellationToken ct = default)
    {
        EnsureScope(RwsAdminScope.BackupRestore, "CreateBackup");
        return _client.CreateBackupAsync(backupPath, archive, ct);
    }

    public Task<BackupProgress> GetBackupProgressAsync(string? location = null,
        CancellationToken ct = default)
    {
        EnsureScope(RwsAdminScope.BackupRestore, "GetBackupProgress");
        return _client.GetBackupProgressAsync(location, ct);
    }

    public Task<BackupResult> WaitForBackupCompletionAsync(string? location = null, TimeSpan? timeout = null,
        IProgress<BackupProgress>? progress = null, string? backupPath = null, CancellationToken ct = default)
    {
        EnsureScope(RwsAdminScope.BackupRestore, "WaitForBackupCompletion");
        return _client.WaitForBackupCompletionAsync(location, timeout, progress, backupPath, ct);
    }

    public Task RestoreBackupAsync(string backupPath, string ignore = "none", bool deleteDirectory = true,
        bool includeControllerSettings = true, bool includeSafetySettings = true, string include = "all",
        CancellationToken ct = default)
    {
        EnsureScope(RwsAdminScope.BackupRestore, "RestoreBackup");
        return _client.RestoreBackupAsync(backupPath, ignore, deleteDirectory, includeControllerSettings,
            includeSafetySettings, include, ct);
    }

    public Task<RestoreResult> RestoreBackupWithReconnectAsync(string backupPath, string ignore = "none",
        bool deleteDirectory = true, bool includeControllerSettings = true, bool includeSafetySettings = true,
        string include = "all", TimeSpan? reconnectTimeout = null, CancellationToken ct = default)
    {
        EnsureScope(RwsAdminScope.BackupRestore, "RestoreBackupWithReconnect");
        return _client.RestoreBackupWithReconnectAsync(backupPath, ignore, deleteDirectory,
            includeControllerSettings, includeSafetySettings, include, reconnectTimeout, ct);
    }

    // ── 安全控制器操作 ────────────────────────────────────────────────────

    public Task ResetSafetyControllerAsync(CancellationToken ct = default)
    {
        EnsureScope(RwsAdminScope.SafetyOperations, "ResetSafetyController");
        return _client.ResetSafetyControllerAsync(ct);
    }

    public Task ValidateSafetyConfigurationAsync(string validatedBy, CancellationToken ct = default)
    {
        EnsureScope(RwsAdminScope.SafetyOperations, "ValidateSafetyConfiguration");
        return _client.ValidateSafetyConfigurationAsync(validatedBy, ct);
    }

    public Task InvalidateSafetyConfigurationAsync(CancellationToken ct = default)
    {
        EnsureScope(RwsAdminScope.SafetyOperations, "InvalidateSafetyConfiguration");
        return _client.InvalidateSafetyConfigurationAsync(ct);
    }

    public Task LockSafetyControllerAsync(string lockedBy, CancellationToken ct = default)
    {
        EnsureScope(RwsAdminScope.SafetyOperations, "LockSafetyController");
        return _client.LockSafetyControllerAsync(lockedBy, ct);
    }

    public Task UnlockSafetyControllerAsync(CancellationToken ct = default)
    {
        EnsureScope(RwsAdminScope.SafetyOperations, "UnlockSafetyController");
        return _client.UnlockSafetyControllerAsync(ct);
    }

    public Task AcknowledgeSafetySyncAsync(int index, CancellationToken ct = default)
    {
        EnsureScope(RwsAdminScope.SafetyOperations, "AcknowledgeSafetySync");
        return _client.AcknowledgeSafetySyncAsync(index, ct);
    }

    // ── 系统软件更新 ──────────────────────────────────────────────────────

    public Task UpdateControllerSystemAsync(string path, CancellationToken ct = default)
    {
        EnsureScope(RwsAdminScope.SystemUpdate, "UpdateControllerSystem");
        return _client.UpdateControllerSystemAsync(path, ct);
    }

    public Task SetSoftwareUpdateInboxAsync(string operation, CancellationToken ct = default)
    {
        EnsureScope(RwsAdminScope.SystemUpdate, "SetSoftwareUpdateInbox");
        return _client.SetSoftwareUpdateInboxAsync(operation, ct);
    }

    // ── 用户管理 ──────────────────────────────────────────────────────────

    public Task UploadUasConfigurationAsync(byte[] configuration, CancellationToken ct = default)
    {
        EnsureScope(RwsAdminScope.UserAdministration, "UploadUasConfiguration");
        return _client.UploadUasConfigurationAsync(configuration, ct);
    }

    public Task CreateOrUpdateUasUserAsync(string userName, string? password = null, string? description = null,
        bool? enabled = null, bool? passwordChangeAllowed = null, CancellationToken ct = default)
    {
        EnsureScope(RwsAdminScope.UserAdministration, "CreateOrUpdateUasUser");
        return _client.CreateOrUpdateUasUserAsync(userName, password, description, enabled, passwordChangeAllowed, ct);
    }

    public Task DeleteUasUserAsync(string userName, CancellationToken ct = default)
    {
        EnsureScope(RwsAdminScope.UserAdministration, "DeleteUasUser");
        return _client.DeleteUasUserAsync(userName, ct);
    }

    public Task SetUasUserEnabledAsync(string userName, bool enabled, CancellationToken ct = default)
    {
        EnsureScope(RwsAdminScope.UserAdministration, "SetUasUserEnabled");
        return _client.SetUasUserEnabledAsync(userName, enabled, ct);
    }

    public Task SetUasUserDescriptionAsync(string userName, string description, CancellationToken ct = default)
    {
        EnsureScope(RwsAdminScope.UserAdministration, "SetUasUserDescription");
        return _client.SetUasUserDescriptionAsync(userName, description, ct);
    }

    public Task SetUasUserPasswordAsync(string userName, string password, CancellationToken ct = default)
    {
        EnsureScope(RwsAdminScope.UserAdministration, "SetUasUserPassword");
        return _client.SetUasUserPasswordAsync(userName, password, ct);
    }

    public Task CreateOrUpdateUasRoleAsync(string role, string description, CancellationToken ct = default)
    {
        EnsureScope(RwsAdminScope.UserAdministration, "CreateOrUpdateUasRole");
        return _client.CreateOrUpdateUasRoleAsync(role, description, ct);
    }

    public Task DeleteUasRoleAsync(string role, CancellationToken ct = default)
    {
        EnsureScope(RwsAdminScope.UserAdministration, "DeleteUasRole");
        return _client.DeleteUasRoleAsync(role, ct);
    }

    private void EnsureScope(RwsAdminScope scope, string action)
    {
        if (_options.Scope.HasFlag(scope))
        {
            return;
        }

        var message = $"RwsAdminClient 未授权执行 {action}（需要 {scope}）";
        _client.RecordAudit("Admin", action, _client.BaseUri.ToString(), false, message);
        throw new RwsOperationRejectedException(message)
        {
            Category = RwsErrorCategory.OperationRejected,
            SuggestedAction = $"在 RwsAdminOptions.Scope 中添加 {scope}",
            ControllerAddress = _client.BaseUri
        };
    }
}

/// <summary>
/// 安全控制器专用高权限客户端。创建时必须显式确认高风险操作。
/// </summary>
public sealed class RwsSafetyAdminClient
{
    private readonly RwsClient _client;

    private RwsSafetyAdminClient(RwsClient client) => _client = client;

    /// <summary>创建安全控制器管理客户端；confirmDangerousOperations 必须为 true。</summary>
    public static RwsSafetyAdminClient Create(RwsClient client, bool confirmDangerousOperations)
    {
        ArgumentNullException.ThrowIfNull(client);
        if (!confirmDangerousOperations)
        {
            throw new RwsOperationRejectedException(
                "创建 RwsSafetyAdminClient 必须显式确认安全控制器操作的高风险")
            {
                Category = RwsErrorCategory.OperationRejected,
                SuggestedAction = "确认现场安全规程后传入 confirmDangerousOperations=true",
                ControllerAddress = client.BaseUri
            };
        }

        return new RwsSafetyAdminClient(client);
    }

    public Task<SafetyModeInfo> GetSafetyModeAsync(CancellationToken ct = default) =>
        _client.GetSafetyModeAsync(ct);

    public Task<SafetyBrakeCheckInfo> GetSafetyBrakeCheckAsync(int driveNumber = 1,
        CancellationToken ct = default) => _client.GetSafetyBrakeCheckAsync(driveNumber, ct);

    public Task<string> GetSafetyLoadStatusAsync(CancellationToken ct = default) =>
        _client.GetSafetyLoadStatusAsync(ct);

    public Task<SafetyConfigurationInfo> GetSafetyConfigurationAsync(CancellationToken ct = default) =>
        _client.GetSafetyConfigurationAsync(ct);

    public Task<SafetyViolationInfo> GetSafetyViolationAsync(CancellationToken ct = default) =>
        _client.GetSafetyViolationAsync(ct);

    public Task ResetSafetyControllerAsync(CancellationToken ct = default) =>
        _client.ResetSafetyControllerAsync(ct);

    public Task ValidateSafetyConfigurationAsync(string validatedBy, CancellationToken ct = default) =>
        _client.ValidateSafetyConfigurationAsync(validatedBy, ct);

    public Task InvalidateSafetyConfigurationAsync(CancellationToken ct = default) =>
        _client.InvalidateSafetyConfigurationAsync(ct);

    public Task LockSafetyControllerAsync(string lockedBy, CancellationToken ct = default) =>
        _client.LockSafetyControllerAsync(lockedBy, ct);

    public Task UnlockSafetyControllerAsync(CancellationToken ct = default) =>
        _client.UnlockSafetyControllerAsync(ct);

    public Task AcknowledgeSafetySyncAsync(int index, CancellationToken ct = default) =>
        _client.AcknowledgeSafetySyncAsync(index, ct);
}
