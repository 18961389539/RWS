using System.Globalization;

namespace Abb.Rws.Client;

/// <summary>控制器状态快照：强类型状态 + 控制器原始值。</summary>
public sealed record ControllerStatusSnapshot(
    RwsConnectionState ConnectionState,
    ControllerState ControllerState,
    string RawControllerState,
    ControllerOperationMode OperationMode,
    string RawOperationMode,
    RwsSafetyState SafetyState,
    RapidRunState RapidRunState,
    string RawExecutionState,
    string Cycle,
    double SpeedRatio,
    IReadOnlyDictionary<string, string> RawValues)
{
    /// <summary>电机是否已上电。</summary>
    public bool MotorsOn => ControllerState is ControllerState.MotorOn or ControllerState.Running;

    /// <summary>RAPID 程序是否正在运行或暂停。</summary>
    public bool ProgramRunning => RapidRunState is RapidRunState.Running or RapidRunState.Paused or RapidRunState.Stopping;

    /// <summary>是否处于自动模式。</summary>
    public bool IsAuto => OperationMode == ControllerOperationMode.Auto;

    /// <summary>是否处于手动模式（含全速手动）。</summary>
    public bool IsManual => OperationMode is ControllerOperationMode.Manual or ControllerOperationMode.ManualFullSpeed;

    /// <summary>是否处于安全正常状态。</summary>
    public bool IsSafetyNormal => SafetyState == RwsSafetyState.Normal;
}

public sealed partial class RwsClient
{
    // ── 强类型状态 ────────────────────────────────────────────────────────

    /// <summary>读取控制器状态快照（强类型状态 + 原始值）。</summary>
    public async Task<ControllerStatusSnapshot> GetControllerStatusAsync(CancellationToken ct = default)
    {
        var rawState = await GetControllerStateAsync(ct).ConfigureAwait(false);
        var rawMode = await GetOperationModeAsync(ct).ConfigureAwait(false);

        var speed = 0d;
        try
        {
            speed = await GetSpeedRatioAsync(ct).ConfigureAwait(false);
        }
        catch (RwsException)
        {
            // 速度倍率读取失败不影响主状态
        }

        var rawExec = string.Empty;
        var cycle = string.Empty;
        try
        {
            var execution = await GetExecutionStateAsync(ct).ConfigureAwait(false);
            rawExec = execution.CtrlExecState;
            cycle = execution.Cycle;
        }
        catch (RwsException)
        {
            // 执行状态读取失败不影响主状态
        }

        var raw = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["ctrlstate"] = rawState,
            ["opmode"] = rawMode,
            ["speedratio"] = speed.ToString(CultureInfo.InvariantCulture),
            ["ctrlexecstate"] = rawExec,
            ["cycle"] = cycle
        };

        return new ControllerStatusSnapshot(
            ConnectionState,
            RwsEnumMapper.MapControllerState(rawState, rawExec),
            rawState,
            RwsEnumMapper.MapOperationMode(rawMode),
            rawMode,
            RwsEnumMapper.MapSafetyState(rawState, rawExec),
            RwsEnumMapper.MapRapidRunState(rawExec),
            rawExec,
            cycle,
            speed,
            raw);
    }

    /// <summary>读取强类型操作模式。</summary>
    public async Task<ControllerOperationMode> GetOperationModeEnumAsync(CancellationToken ct = default) =>
        RwsEnumMapper.MapOperationMode(await GetOperationModeAsync(ct).ConfigureAwait(false));

    /// <summary>读取强类型控制器状态。</summary>
    public async Task<ControllerState> GetControllerStateEnumAsync(CancellationToken ct = default) =>
        RwsEnumMapper.MapControllerState(await GetControllerStateAsync(ct).ConfigureAwait(false));

    /// <summary>读取强类型 RAPID 运行状态。</summary>
    public async Task<RapidRunState> GetRapidRunStateAsync(CancellationToken ct = default) =>
        RwsEnumMapper.MapRapidRunState((await GetExecutionStateAsync(ct).ConfigureAwait(false)).CtrlExecState);

    /// <summary>读取强类型备份状态（保留原始字符串）。</summary>
    public async Task<(BackupState State, string Raw)> GetBackupStateTypedAsync(CancellationToken ct = default)
    {
        var raw = await GetBackupStateAsync(ct).ConfigureAwait(false);
        return (RwsEnumMapper.MapBackupState(raw), raw);
    }

    // ── 控制权状态 ────────────────────────────────────────────────────────

    /// <summary>判断当前客户端是否持有指定域的控制权。</summary>
    public async Task<bool> IsMastershipHeldAsync(MastershipDomain domain = MastershipDomain.Edit,
        CancellationToken ct = default)
    {
        var state = await GetMastershipStateAsync(domain, ct).ConfigureAwait(false);
        return IsMastershipStateHeld(state);
    }

    internal static bool IsMastershipStateHeld(string? state) =>
        (state ?? string.Empty).Trim().ToLowerInvariant() switch
        {
            "remote" or "granted" or "held" or "true" or "1" or "master" or "owned" => true,
            _ => false
        };

    // ── UAS 授权检查 ──────────────────────────────────────────────────────

    /// <summary>
    /// 检查当前用户是否拥有指定 UAS 授权，返回所属用户、角色、来源与缺失权限名称。
    /// </summary>
    public async Task<GrantCheckResult> CheckGrantAsync(string grantName, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(grantName);

        string? userName = null;
        try
        {
            userName = (await GetLoginInfoAsync(ct).ConfigureAwait(false)).UserName;
        }
        catch (Exception)
        {
            // 登录信息不是所有版本都提供
        }

        IReadOnlyList<string> grants;
        try
        {
            grants = await GetUserGrantsAsync(ct).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            return new GrantCheckResult(grantName, false, userName, [], [], null, grantName,
                RwsSecretRedactor.Redact(ex.Message));
        }

        if (grants.Any(grant => string.Equals(grant, grantName, StringComparison.OrdinalIgnoreCase)))
        {
            return new GrantCheckResult(grantName, true, userName, [], grants, "User", null);
        }

        var roles = new List<string>();
        if (!string.IsNullOrEmpty(userName))
        {
            try
            {
                roles.AddRange(await GetUasUserRolesAsync(userName, ct).ConfigureAwait(false));
                foreach (var role in roles)
                {
                    var roleGrants = await GetUasRoleGrantsAsync(role, ct).ConfigureAwait(false);
                    if (roleGrants.Any(grant => string.Equals(grant, grantName, StringComparison.OrdinalIgnoreCase)))
                    {
                        return new GrantCheckResult(grantName, true, userName, roles, grants,
                            $"Role:{role}", null);
                    }
                }
            }
            catch (Exception)
            {
                // 角色授权接口可能不可用
            }
        }

        return new GrantCheckResult(grantName, false, userName, roles, grants, null, grantName);
    }

    // ── 操作前检查 ────────────────────────────────────────────────────────

    /// <summary>
    /// 操作前检查：控制器连接、模式、电机、安全状态、控制权、UAS 权限、程序状态与报警等。
    /// 返回结构化结果，不抛异常。
    /// </summary>
    public async Task<RwsOperationValidationResult> ValidateOperationAsync(RwsOperationType operation,
        CancellationToken ct = default)
    {
        var checks = new List<RwsOperationCheck>
        {
            new("Connection", IsConnected, IsConnected ? "已连接" : $"当前状态 {ConnectionState}")
        };

        if (operation == RwsOperationType.Read)
        {
            return RwsOperationValidationResult.From(operation, checks);
        }

        if (!IsConnected)
        {
            return RwsOperationValidationResult.From(operation, checks);
        }

        ControllerStatusSnapshot? status = null;
        try
        {
            status = await GetControllerStatusAsync(ct).ConfigureAwait(false);
            checks.Add(new RwsOperationCheck("ControllerState", true,
                $"{status.RawControllerState} / {status.RawOperationMode} / {status.RawExecutionState}"));
        }
        catch (Exception ex)
        {
            checks.Add(new RwsOperationCheck("ControllerState", false,
                $"无法读取控制器状态：{RwsSecretRedactor.Redact(ex.Message)}"));
        }

        switch (operation)
        {
            case RwsOperationType.Motion:
                if (status is not null)
                {
                    AddManualModeCheck(checks, status);
                    checks.Add(new RwsOperationCheck("MotorsOn", status.MotorsOn,
                        status.MotorsOn ? "电机已上电" : $"当前 {status.RawControllerState}"));
                    checks.Add(new RwsOperationCheck("SafetyState", status.IsSafetyNormal,
                        status.IsSafetyNormal ? "安全状态正常" : $"当前 {status.SafetyState}"));
                    checks.Add(new RwsOperationCheck("ProgramNotRunning", !status.ProgramRunning,
                        status.ProgramRunning ? "RAPID 程序正在运行" : "未运行程序"));
                }

                await AddMastershipCheckAsync(checks, MastershipDomain.Motion, "MotionMastership", ct)
                    .ConfigureAwait(false);
                await AddGrantCheckAsync(checks, RwsGrants.RemoteModifyInManual, ct).ConfigureAwait(false);
                break;

            case RwsOperationType.ControllerControl:
                if (status is not null)
                {
                    checks.Add(new RwsOperationCheck("SafetyState", status.IsSafetyNormal,
                        status.IsSafetyNormal ? "安全状态正常" : $"当前 {status.SafetyState}",
                        IsWarning: !status.IsSafetyNormal));
                }

                break;

            case RwsOperationType.IoWrite:
            case RwsOperationType.RapidWrite:
            case RwsOperationType.ConfigWrite:
            case RwsOperationType.FileWrite:
                await AddMastershipCheckAsync(checks, MastershipDomain.Edit, "EditMastership", ct)
                    .ConfigureAwait(false);
                break;

            case RwsOperationType.RapidStart:
                if (status is not null)
                {
                    AddAutoModeCheck(checks, status);
                    checks.Add(new RwsOperationCheck("MotorsOn", status.MotorsOn,
                        status.MotorsOn ? "电机已上电" : $"当前 {status.RawControllerState}"));
                    checks.Add(new RwsOperationCheck("SafetyState", status.IsSafetyNormal,
                        status.IsSafetyNormal ? "安全状态正常" : $"当前 {status.SafetyState}"));
                    checks.Add(new RwsOperationCheck("ProgramNotRunning", !status.ProgramRunning,
                        status.ProgramRunning ? "已有任务在运行" : "任务未运行"));
                }

                await AddMastershipCheckAsync(checks, MastershipDomain.Edit, "EditMastership", ct,
                    warningWhenMissing: true).ConfigureAwait(false);
                await AddGrantCheckAsync(checks, RwsGrants.RemoteStartStopInAuto, ct).ConfigureAwait(false);
                await AddProgramPointerCheckAsync(checks, ct).ConfigureAwait(false);
                break;

            case RwsOperationType.RapidStop:
                if (status is not null)
                {
                    checks.Add(new RwsOperationCheck("SafetyState", status.SafetyState != RwsSafetyState.Fault,
                        $"当前 {status.SafetyState}", IsWarning: status.SafetyState == RwsSafetyState.Fault));
                }

                break;

            case RwsOperationType.ControllerRestart:
                if (status is not null)
                {
                    checks.Add(new RwsOperationCheck("ProgramNotRunning", !status.ProgramRunning,
                        status.ProgramRunning ? "RAPID 程序正在运行，禁止重启" : "未运行程序"));
                    checks.Add(new RwsOperationCheck("SafetyState", status.IsSafetyNormal,
                        status.IsSafetyNormal ? "安全状态正常" : $"当前 {status.SafetyState}",
                        IsWarning: !status.IsSafetyNormal));
                }

                break;

            case RwsOperationType.Backup:
            case RwsOperationType.Restore:
                if (status is not null)
                {
                    checks.Add(new RwsOperationCheck("ProgramNotRunning", !status.ProgramRunning,
                        status.ProgramRunning ? "RAPID 程序正在运行，禁止备份/恢复" : "未运行程序"));
                }

                break;

            case RwsOperationType.Calibration:
                if (status is not null)
                {
                    AddManualModeCheck(checks, status);
                    checks.Add(new RwsOperationCheck("SafetyState", status.IsSafetyNormal,
                        status.IsSafetyNormal ? "安全状态正常" : $"当前 {status.SafetyState}"));
                    checks.Add(new RwsOperationCheck("MotorsOff", !status.MotorsOn,
                        status.MotorsOn ? "电机已上电，校准前建议下电" : "电机已下电",
                        IsWarning: status.MotorsOn));
                }

                await AddMastershipCheckAsync(checks, MastershipDomain.Motion, "MotionMastership", ct)
                    .ConfigureAwait(false);
                await AddGrantCheckAsync(checks, RwsGrants.Calibration, ct).ConfigureAwait(false);
                break;

            case RwsOperationType.SafetyOperation:
                await AddGrantCheckAsync(checks, RwsGrants.AccessSafety, ct).ConfigureAwait(false);
                break;

            case RwsOperationType.SystemUpdate:
                if (status is not null)
                {
                    checks.Add(new RwsOperationCheck("ProgramNotRunning", !status.ProgramRunning,
                        status.ProgramRunning ? "RAPID 程序正在运行，禁止系统更新" : "未运行程序"));
                }

                await AddGrantCheckAsync(checks, RwsGrants.Admin, ct).ConfigureAwait(false);
                break;

            case RwsOperationType.UserAdmin:
                await AddGrantCheckAsync(checks, RwsGrants.Admin, ct).ConfigureAwait(false);
                break;
        }

        return RwsOperationValidationResult.From(operation, checks);
    }

    private static void AddManualModeCheck(List<RwsOperationCheck> checks, ControllerStatusSnapshot status) =>
        checks.Add(new RwsOperationCheck("ManualMode", status.IsManual,
            status.IsManual ? $"当前 {status.RawOperationMode}" : $"需要手动模式，当前 {status.RawOperationMode}"));

    private static void AddAutoModeCheck(List<RwsOperationCheck> checks, ControllerStatusSnapshot status) =>
        checks.Add(new RwsOperationCheck("AutoMode", status.IsAuto,
            status.IsAuto ? $"当前 {status.RawOperationMode}" : $"需要自动模式，当前 {status.RawOperationMode}"));

    private async Task AddMastershipCheckAsync(List<RwsOperationCheck> checks, MastershipDomain domain,
        string name, CancellationToken ct, bool warningWhenMissing = false)
    {
        try
        {
            var held = await IsMastershipHeldAsync(domain, ct).ConfigureAwait(false);
            checks.Add(new RwsOperationCheck(name, held, held ? "已持有控制权" : "未持有控制权",
                IsWarning: warningWhenMissing && !held));
        }
        catch (Exception ex)
        {
            checks.Add(new RwsOperationCheck(name, false,
                $"无法读取控制权状态：{RwsSecretRedactor.Redact(ex.Message)}", IsWarning: true));
        }
    }

    private async Task AddGrantCheckAsync(List<RwsOperationCheck> checks, string grant, CancellationToken ct)
    {
        try
        {
            var result = await CheckGrantAsync(grant, ct).ConfigureAwait(false);
            if (result.Error is not null)
            {
                checks.Add(new RwsOperationCheck($"Grant:{grant}", false,
                    $"无法读取 UAS 授权：{result.Error}", IsWarning: true));
                return;
            }

            checks.Add(new RwsOperationCheck($"Grant:{grant}", result.HasGrant,
                result.HasGrant ? $"已授权（来源 {result.Source}）" : $"缺少授权 {grant}"));
        }
        catch (Exception ex)
        {
            checks.Add(new RwsOperationCheck($"Grant:{grant}", false,
                $"无法读取 UAS 授权：{RwsSecretRedactor.Redact(ex.Message)}", IsWarning: true));
        }
    }

    private async Task AddProgramPointerCheckAsync(List<RwsOperationCheck> checks, CancellationToken ct)
    {
        try
        {
            var pointer = await GetProgramPointerAsync("T_ROB1", ct).ConfigureAwait(false);
            var hasPointer = !string.IsNullOrEmpty(pointer.ModuleName) || !string.IsNullOrEmpty(pointer.RoutineName);
            checks.Add(new RwsOperationCheck("ProgramPointer", hasPointer,
                hasPointer ? $"{pointer.ModuleName}/{pointer.RoutineName}" : "程序指针为空",
                IsWarning: !hasPointer));
        }
        catch (Exception ex)
        {
            checks.Add(new RwsOperationCheck("ProgramPointer", false,
                $"无法读取程序指针：{RwsSecretRedactor.Redact(ex.Message)}", IsWarning: true));
        }
    }
}
