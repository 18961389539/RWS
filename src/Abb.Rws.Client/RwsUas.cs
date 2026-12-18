using System.Security.Cryptography;

namespace Abb.Rws.Client;

/// <summary>最小权限角色模板。</summary>
public sealed record UasRoleTemplate(string Name, string Description, IReadOnlyList<string> Grants);

/// <summary>预定义的最小权限角色模板（授权名称需按现场 RobotWare 版本核对）。</summary>
public static class UasRoleTemplates
{
    public static UasRoleTemplate Monitoring { get; } = new(
        "Monitoring",
        "只读监控：不授予任何写入、运动或控制授权",
        []);

    public static UasRoleTemplate Operator { get; } = new(
        "Operator",
        "操作员：自动模式下修改与启停程序",
        [RwsGrants.RemoteModifyInAuto, RwsGrants.RemoteStartStopInAuto]);

    public static UasRoleTemplate Programmer { get; } = new(
        "Programmer",
        "程序员：RAPID 编辑、文件访问与自动模式操作",
        [
            RwsGrants.RemoteModifyInAuto, RwsGrants.RemoteStartStopInAuto, RwsGrants.EditRapid,
            RwsGrants.FileAccess
        ]);

    public static UasRoleTemplate Maintenance { get; } = new(
        "Maintenance",
        "维护：含手动模式修改、配置与备份",
        [
            RwsGrants.RemoteModifyInAuto, RwsGrants.RemoteStartStopInAuto, RwsGrants.RemoteModifyInManual,
            RwsGrants.EditRapid, RwsGrants.EditConfiguration, RwsGrants.Backup, RwsGrants.FileAccess
        ]);

    public static UasRoleTemplate Administrator { get; } = new(
        "Administrator",
        "管理员：全部授权（含安全控制器与用户管理）",
        [
            RwsGrants.Admin, RwsGrants.AccessSafety, RwsGrants.Backup, RwsGrants.EditConfiguration,
            RwsGrants.EditRapid, RwsGrants.FileAccess, RwsGrants.Calibration, RwsGrants.RemoteModifyInAuto,
            RwsGrants.RemoteStartStopInAuto, RwsGrants.RemoteModifyInManual
        ]);

    public static IReadOnlyList<UasRoleTemplate> All { get; } =
        [Monitoring, Operator, Programmer, Maintenance, Administrator];

    public static UasRoleTemplate? Find(string name) =>
        All.FirstOrDefault(template => template.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
}

/// <summary>角色授权与模板的对比结果。</summary>
public sealed record UasRoleTemplateCheckResult(
    string Role,
    string TemplateName,
    bool Compliant,
    IReadOnlyList<string> MissingGrants,
    IReadOnlyList<string> ExtraGrants,
    IReadOnlyList<string> ActualGrants);

/// <summary>UAS 配置导入（带回滚）结果。</summary>
public sealed record UasConfigImportResult(
    bool Success,
    bool RolledBack,
    int ConfigurationBytes,
    string? Sha256,
    string? Message,
    Exception? Error = null);

public sealed partial class RwsClient
{
    /// <summary>对比角色现有授权与最小权限模板，返回缺失与多余授权。</summary>
    public async Task<UasRoleTemplateCheckResult> CompareUasRoleWithTemplateAsync(string role,
        UasRoleTemplate template, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(role);
        ArgumentNullException.ThrowIfNull(template);
        var actual = await GetUasRoleGrantsAsync(role, ct).ConfigureAwait(false);
        var actualSet = actual.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var expectedSet = template.Grants.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var missing = expectedSet.Where(grant => !actualSet.Contains(grant)).ToList();
        var extra = actualSet.Where(grant => !expectedSet.Contains(grant)).ToList();
        return new UasRoleTemplateCheckResult(role, template.Name, missing.Count == 0 && extra.Count == 0,
            missing, extra, actual);
    }

    /// <summary>
    /// 导入 UAS 配置数据库并自动备份与回滚：导入后校验哈希，不一致或异常时恢复原配置。
    /// </summary>
    public async Task<UasConfigImportResult> ImportUasConfigurationWithRollbackAsync(byte[] configuration,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        if (configuration.Length == 0)
        {
            throw new ArgumentException("UAS 配置内容不能为空", nameof(configuration));
        }

        await EnsureOperationReadyAsync(RwsOperationType.UserAdmin, ct).ConfigureAwait(false);
        var limit = _options.MaxFileBytes > 0 ? _options.MaxFileBytes : 16L * 1024 * 1024;
        if (configuration.LongLength > limit)
        {
            throw RwsFilePolicy.Reject($"UAS 配置大小 {configuration.Length} 超过限制 {limit} 字节");
        }

        var sha256 = Convert.ToHexString(SHA256.HashData(configuration)).ToLowerInvariant();
        byte[]? backup;
        try
        {
            backup = await DownloadUasConfigurationAsync(ct).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            RecordAudit("Uas", "ImportConfiguration", "uas/configuration", false,
                $"备份失败：{RwsSecretRedactor.Redact(ex.Message)}");
            return new UasConfigImportResult(false, false, configuration.Length, sha256,
                $"无法备份当前 UAS 配置，已中止导入：{RwsSecretRedactor.Redact(ex.Message)}", ex);
        }

        try
        {
            await _protocol.PutBytesAsync("uas/configuration", configuration, ct).ConfigureAwait(false);
            var verify = await DownloadUasConfigurationAsync(ct).ConfigureAwait(false);
            var verifyHash = Convert.ToHexString(SHA256.HashData(verify)).ToLowerInvariant();
            if (!string.Equals(verifyHash, sha256, StringComparison.OrdinalIgnoreCase))
            {
                var rolledBack = await TryRestoreUasConfigurationAsync(backup).ConfigureAwait(false);
                RecordAudit("Uas", "ImportConfiguration", "uas/configuration", false,
                    $"校验哈希不一致 rolledBack={rolledBack}");
                return new UasConfigImportResult(false, rolledBack, configuration.Length, sha256,
                    $"导入后配置校验不一致（期望 {sha256}，实际 {verifyHash}）");
            }

            RecordAudit("Uas", "ImportConfiguration", "uas/configuration", true, $"sha256={sha256}");
            return new UasConfigImportResult(true, false, configuration.Length, sha256, "UAS 配置已导入并校验");
        }
        catch (Exception ex)
        {
            var rolledBack = await TryRestoreUasConfigurationAsync(backup).ConfigureAwait(false);
            RecordAudit("Uas", "ImportConfiguration", "uas/configuration", false,
                $"{RwsSecretRedactor.Redact(ex.Message)} rolledBack={rolledBack}");
            return new UasConfigImportResult(false, rolledBack, configuration.Length, sha256,
                RwsSecretRedactor.Redact(ex.Message), ex);
        }
    }

    private async Task<bool> TryRestoreUasConfigurationAsync(byte[] backup)
    {
        try
        {
            await _protocol.PutBytesAsync("uas/configuration", backup, CancellationToken.None)
                .ConfigureAwait(false);
            return true;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>列出拥有管理员授权的用户（用于“最后一个管理员”保护）。失败时返回 null。</summary>
    private async Task<HashSet<string>?> GetAdminUsersAsync(CancellationToken ct)
    {
        try
        {
            var users = await ListUasUsersAsync(ct).ConfigureAwait(false);
            var roleAdminCache = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
            var admins = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var user in users)
            {
                var isAdmin = false;
                try
                {
                    var grants = await GetUasUserGrantsAsync(user, ct).ConfigureAwait(false);
                    isAdmin = grants.Any(IsAdminGrant);
                }
                catch (RwsException)
                {
                }

                if (!isAdmin)
                {
                    try
                    {
                        var roles = await GetUasUserRolesAsync(user, ct).ConfigureAwait(false);
                        foreach (var role in roles)
                        {
                            if (!roleAdminCache.TryGetValue(role, out var roleAdmin))
                            {
                                var roleGrants = await GetUasRoleGrantsAsync(role, ct).ConfigureAwait(false);
                                roleAdmin = roleGrants.Any(IsAdminGrant);
                                roleAdminCache[role] = roleAdmin;
                            }

                            if (roleAdmin)
                            {
                                isAdmin = true;
                                break;
                            }
                        }
                    }
                    catch (RwsException)
                    {
                    }
                }

                if (isAdmin)
                {
                    admins.Add(user);
                }
            }

            return admins;
        }
        catch (RwsException)
        {
            return null;
        }
    }

    private static bool IsAdminGrant(string grant) =>
        grant.Contains("ADMIN", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(grant, RwsGrants.Admin, StringComparison.OrdinalIgnoreCase);

    private async Task EnsureNotLastAdminAsync(string userName, string action, CancellationToken ct)
    {
        var admins = await GetAdminUsersAsync(ct).ConfigureAwait(false);
        if (admins is null)
        {
            return;
        }

        if (admins.Contains(userName) && admins.Count <= 1)
        {
            var message = $"不能{action}最后一个管理员用户 {userName}";
            RecordAudit("Uas", action, userName, false, message);
            throw new RwsOperationRejectedException(message)
            {
                Operation = RwsOperationType.UserAdmin,
                Category = RwsErrorCategory.OperationRejected,
                IsRetryable = false,
                SuggestedAction = "先创建或启用另一个管理员用户",
                ControllerAddress = BaseUri
            };
        }
    }

    private async Task EnsureNotLastAdminRoleAsync(string role, CancellationToken ct)
    {
        try
        {
            var grants = await GetUasRoleGrantsAsync(role, ct).ConfigureAwait(false);
            if (!grants.Any(IsAdminGrant))
            {
                return;
            }

            var roles = await ListUasRolesAsync(ct).ConfigureAwait(false);
            var adminRoles = new List<string>();
            foreach (var candidate in roles.Select(item => item.Name).Where(name => name.Length > 0))
            {
                try
                {
                    var candidateGrants = await GetUasRoleGrantsAsync(candidate, ct).ConfigureAwait(false);
                    if (candidateGrants.Any(IsAdminGrant))
                    {
                        adminRoles.Add(candidate);
                    }
                }
                catch (RwsException)
                {
                }
            }

            if (adminRoles.Count <= 1)
            {
                var message = $"不能删除最后一个管理员角色 {role}";
                RecordAudit("Uas", "DeleteRole", role, false, message);
                throw new RwsOperationRejectedException(message)
                {
                    Operation = RwsOperationType.UserAdmin,
                    Category = RwsErrorCategory.OperationRejected,
                    IsRetryable = false,
                    ControllerAddress = BaseUri
                };
            }
        }
        catch (RwsException)
        {
            // 控制器不支持角色查询时跳过保护
        }
    }
}
