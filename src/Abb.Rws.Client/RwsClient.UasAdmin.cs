namespace Abb.Rws.Client;

public sealed partial class RwsClient
{
    // ── 角色 / 授权读取 ────────────────────────────────────────────────────

    /// <summary>列出 UAS 角色。</summary>
    public async Task<IReadOnlyList<UasRoleInfo>> ListUasRolesAsync(CancellationToken ct = default)
    {
        var result = await _protocol.GetAsync("uas/roles", ct).ConfigureAwait(false);
        return result.Items.Select(item => new UasRoleInfo(
            item.Value("rolename") ?? item.Title ?? string.Empty,
            item.Value("description"))).ToList();
    }

    /// <summary>读取角色描述。</summary>
    public async Task<string> GetUasRoleDescriptionAsync(string role, CancellationToken ct = default)
    {
        var item = (await _protocol.GetAsync($"uas/roles/{Escape(role)}/description", ct)
            .ConfigureAwait(false)).First();
        return item.Value("description") ?? string.Empty;
    }

    /// <summary>列出角色的 Grants。</summary>
    public async Task<IReadOnlyList<string>> GetUasRoleGrantsAsync(string role, CancellationToken ct = default)
    {
        var result = await _protocol.GetAsync($"uas/roles/{Escape(role)}/grants", ct)
            .ConfigureAwait(false);
        return result.Items.Select(item => item.Value("grant") ?? item.Value("grant-name") ?? item.Title ?? string.Empty)
            .Where(name => name.Length > 0).ToList();
    }

    /// <summary>列出控制器上全部 UAS Grants。</summary>
    public async Task<IReadOnlyList<UasGrantInfo>> ListAllUasGrantsAsync(CancellationToken ct = default)
    {
        var result = await _protocol.GetAsync("uas/grants", ct).ConfigureAwait(false);
        return result.Items.Select(item => new UasGrantInfo(
            item.Value("grant-name") ?? item.Title ?? string.Empty,
            item.Value("display-name"),
            item.Value("description"))).ToList();
    }

    // ── 用户读取 ──────────────────────────────────────────────────────────

    /// <summary>读取 UAS 用户详情。</summary>
    public async Task<UasUserDetails> GetUasUserAsync(string userName, CancellationToken ct = default)
    {
        var description = await GetUasUserDescriptionAsync(userName, ct).ConfigureAwait(false);
        var enabled = await GetUasUserEnabledAsync(userName, ct).ConfigureAwait(false);
        var passwordChange = await GetUasUserPasswordChangeAllowedAsync(userName, ct).ConfigureAwait(false);
        return new UasUserDetails(userName, description, enabled, passwordChange);
    }

    /// <summary>读取用户描述。</summary>
    public async Task<string> GetUasUserDescriptionAsync(string userName, CancellationToken ct = default)
    {
        var item = (await _protocol.GetAsync($"uas/users/{Escape(userName)}/description", ct)
            .ConfigureAwait(false)).First();
        return item.Value("description") ?? string.Empty;
    }

    /// <summary>读取用户是否启用。</summary>
    public async Task<bool> GetUasUserEnabledAsync(string userName, CancellationToken ct = default)
    {
        var item = (await _protocol.GetAsync($"uas/users/{Escape(userName)}/enable", ct)
            .ConfigureAwait(false)).First();
        return string.Equals(item.Value("enabled"), "true", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>读取用户是否允许修改密码。</summary>
    public async Task<bool> GetUasUserPasswordChangeAllowedAsync(string userName,
        CancellationToken ct = default)
    {
        var item = (await _protocol.GetAsync($"uas/users/{Escape(userName)}/password-change-allow", ct)
            .ConfigureAwait(false)).First();
        return string.Equals(item.Value("password-change-allow"), "true", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>列出 LDAP 相关资源名称。</summary>
    public async Task<IReadOnlyList<string>> ListLdapAsync(CancellationToken ct = default)
    {
        var result = await _protocol.GetAsync("uas/ldap", ct).ConfigureAwait(false);
        return result.Items.Select(item => item.Title ?? string.Empty)
            .Where(name => name.Length > 0).ToList();
    }

    // ── UAS 配置导入导出 ──────────────────────────────────────────────────

    /// <summary>下载 UAS 配置数据库（加密/不透明二进制）。</summary>
    public Task<byte[]> DownloadUasConfigurationAsync(CancellationToken ct = default)
    {
        return _protocol.GetBytesAsync("uas/configuration", "application/xhtml+xml;v=2.0", ct);
    }

    /// <summary>
    /// 上传 UAS 配置数据库（带自动备份、校验与回滚）。极高风险，需要 UserAdmin 授权，
    /// 建议通过 <see cref="RwsAdminClient"/> 调用。
    /// </summary>
    public async Task UploadUasConfigurationAsync(byte[] configuration, CancellationToken ct = default)
    {
        var result = await ImportUasConfigurationWithRollbackAsync(configuration, ct).ConfigureAwait(false);
        if (!result.Success)
        {
            var exception = result.Error as RwsException ?? new RwsControllerException(
                $"UAS 配置导入失败：{result.Message}");
            exception.Data["RolledBack"] = result.RolledBack;
            throw exception;
        }
    }

    // ── 用户写入 ──────────────────────────────────────────────────────────

    /// <summary>创建或更新 UAS 用户。需要 UAS 管理员权限；密码不会写入日志或审计。</summary>
    public async Task CreateOrUpdateUasUserAsync(string userName, string? password = null,
        string? description = null, bool? enabled = null, bool? passwordChangeAllowed = null,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userName);
        await EnsureOperationReadyAsync(RwsOperationType.UserAdmin, ct).ConfigureAwait(false);
        if (enabled == false)
        {
            await EnsureNotLastAdminAsync(userName, "禁用", ct).ConfigureAwait(false);
        }

        var form = new Dictionary<string, string>();
        if (password is not null)
        {
            form["password"] = password;
        }

        if (description is not null)
        {
            form["description"] = description;
        }

        if (enabled is not null)
        {
            form["enabled"] = enabled.Value ? "true" : "false";
        }

        if (passwordChangeAllowed is not null)
        {
            form["password-change-allowed"] = passwordChangeAllowed.Value ? "true" : "false";
        }

        await _protocol.PostAsync($"uas/users/{Escape(userName)}", form, ct).ConfigureAwait(false);
        RecordAudit("Uas", "CreateOrUpdateUser", userName, true,
            $"passwordChanged={password is not null} enabled={enabled}");
    }

    /// <summary>删除 UAS 用户。禁止删除当前登录用户与最后一个管理员。</summary>
    public async Task DeleteUasUserAsync(string userName, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userName);
        await EnsureOperationReadyAsync(RwsOperationType.UserAdmin, ct).ConfigureAwait(false);

        try
        {
            var login = await GetLoginInfoAsync(ct).ConfigureAwait(false);
            if (string.Equals(login.UserName, userName, StringComparison.OrdinalIgnoreCase))
            {
                var message = $"不能删除当前登录用户 {userName}";
                RecordAudit("Uas", "DeleteUser", userName, false, message);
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
            // 登录信息不可用时继续
        }

        await EnsureNotLastAdminAsync(userName, "删除", ct).ConfigureAwait(false);
        await _protocol.DeleteAsync($"uas/users/{Escape(userName)}", ct).ConfigureAwait(false);
        RecordAudit("Uas", "DeleteUser", userName, true);
    }

    /// <summary>启用/禁用 UAS 用户。禁用最后一个管理员会被拒绝。</summary>
    public async Task SetUasUserEnabledAsync(string userName, bool enabled, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userName);
        await EnsureOperationReadyAsync(RwsOperationType.UserAdmin, ct).ConfigureAwait(false);
        if (!enabled)
        {
            await EnsureNotLastAdminAsync(userName, "禁用", ct).ConfigureAwait(false);
        }

        var form = new Dictionary<string, string> { ["enabled"] = enabled ? "true" : "false" };
        await _protocol.PostAsync($"uas/users/{Escape(userName)}", form, ct).ConfigureAwait(false);
        RecordAudit("Uas", "SetUserEnabled", userName, true, $"enabled={enabled}");
    }

    /// <summary>修改 UAS 用户描述。</summary>
    public async Task SetUasUserDescriptionAsync(string userName, string description,
        CancellationToken ct = default)
    {
        await EnsureOperationReadyAsync(RwsOperationType.UserAdmin, ct).ConfigureAwait(false);
        var form = new Dictionary<string, string> { ["description"] = description };
        await _protocol.PostAsync($"uas/users/{Escape(userName)}", form, ct).ConfigureAwait(false);
        RecordAudit("Uas", "SetUserDescription", userName, true);
    }

    /// <summary>管理员设置 UAS 用户密码。密码不会写入日志、异常或审计。</summary>
    public async Task SetUasUserPasswordAsync(string userName, string password, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userName);
        if (string.IsNullOrEmpty(password))
        {
            throw new ArgumentException("密码不能为空", nameof(password));
        }

        await EnsureOperationReadyAsync(RwsOperationType.UserAdmin, ct).ConfigureAwait(false);
        var form = new Dictionary<string, string> { ["password"] = password };
        await _protocol.PostAsync($"uas/users/{Escape(userName)}", form, ct).ConfigureAwait(false);
        RecordAudit("Uas", "SetUserPassword", userName, true, "password changed");
    }

    /// <summary>模拟其他用户（RWS 2.0）。需要 UserAdmin 授权。</summary>
    public async Task ImpersonateUserAsync(string uid, CancellationToken ct = default)
    {
        if (!IsRws2Family)
        {
            throw new NotSupportedException("Impersonate 仅在 RWS 2.0 上提供");
        }

        await EnsureOperationReadyAsync(RwsOperationType.UserAdmin, ct).ConfigureAwait(false);
        var form = new Dictionary<string, string> { ["uid"] = uid };
        await _protocol.PostAsync("users/impersonate", form, ct).ConfigureAwait(false);
        RecordAudit("Uas", "Impersonate", uid, true);
    }

    // ── 角色写入 ──────────────────────────────────────────────────────────

    /// <summary>创建或修改角色描述。需要 UAS 管理员权限。</summary>
    public async Task CreateOrUpdateUasRoleAsync(string role, string description,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(role);
        await EnsureOperationReadyAsync(RwsOperationType.UserAdmin, ct).ConfigureAwait(false);
        var form = new Dictionary<string, string> { ["description"] = description };
        await _protocol.PostAsync($"uas/roles/{Escape(role)}", form, ct).ConfigureAwait(false);
        RecordAudit("Uas", "CreateOrUpdateRole", role, true);
    }

    /// <summary>删除 UAS 角色。禁止删除最后一个管理员角色。</summary>
    public async Task DeleteUasRoleAsync(string role, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(role);
        await EnsureOperationReadyAsync(RwsOperationType.UserAdmin, ct).ConfigureAwait(false);
        await EnsureNotLastAdminRoleAsync(role, ct).ConfigureAwait(false);
        await _protocol.DeleteAsync($"uas/roles/{Escape(role)}", ct).ConfigureAwait(false);
        RecordAudit("Uas", "DeleteRole", role, true);
    }

    /// <summary>修改角色描述。</summary>
    public Task SetUasRoleDescriptionAsync(string role, string description,
        CancellationToken ct = default)
    {
        return CreateOrUpdateUasRoleAsync(role, description, ct);
    }
}
