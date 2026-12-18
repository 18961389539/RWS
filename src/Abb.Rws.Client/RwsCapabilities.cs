namespace Abb.Rws.Client;

/// <summary>RWS 能力在某协议版本上的支持程度。</summary>
public enum RwsCapabilitySupport
{
    Unsupported = 0,
    Partial = 1,
    Supported = 2,
    Unverified = 3
}

/// <summary>单个 RWS 能力的兼容性、权限与安全元数据。</summary>
public sealed record RwsCapabilityInfo(
    string Capability,
    RwsCapabilitySupport Rws10,
    RwsCapabilitySupport Rws20,
    RwsCapabilitySupport Rws21,
    bool ReadOnly,
    bool RequiresMastership,
    bool RequiresUasGrant,
    string? RequiredGrant,
    string RobotWareVersions,
    bool VerifiedOnRealController,
    string? Notes = null);

/// <summary>
/// RWS 1.0 / 2.0 / 2.1 协议兼容性矩阵。每个接口都可查询支持版本、只读属性、控制权、UAS 授权与验证状态。
/// </summary>
public static class RwsCompatibilityMatrix
{
    /// <summary>兼容性矩阵条目。</summary>
    public static IReadOnlyList<RwsCapabilityInfo> Capabilities { get; } =
    [
        new("SystemInfo", RwsCapabilitySupport.Supported, RwsCapabilitySupport.Supported, RwsCapabilitySupport.Unverified,
            ReadOnly: true, RequiresMastership: false, RequiresUasGrant: false, null,
            "RW6 / RW7", VerifiedOnRealController: true, "已在 CRB 15000 / RW 7.21.502 验证 RWS 2.0"),
        new("RapidRead", RwsCapabilitySupport.Supported, RwsCapabilitySupport.Supported, RwsCapabilitySupport.Unverified,
            ReadOnly: true, RequiresMastership: false, RequiresUasGrant: false, null,
            "RW6 / RW7", VerifiedOnRealController: true),
        new("RapidWrite", RwsCapabilitySupport.Supported, RwsCapabilitySupport.Supported, RwsCapabilitySupport.Unverified,
            ReadOnly: false, RequiresMastership: true, RequiresUasGrant: true, RwsGrants.EditRapid,
            "RW6 / RW7", VerifiedOnRealController: false),
        new("RapidStartStop", RwsCapabilitySupport.Supported, RwsCapabilitySupport.Supported, RwsCapabilitySupport.Unverified,
            ReadOnly: false, RequiresMastership: false, RequiresUasGrant: true, RwsGrants.RemoteStartStopInAuto,
            "RW6 / RW7", VerifiedOnRealController: false),
        new("IoRead", RwsCapabilitySupport.Supported, RwsCapabilitySupport.Supported, RwsCapabilitySupport.Unverified,
            ReadOnly: true, RequiresMastership: false, RequiresUasGrant: false, null,
            "RW6 / RW7", VerifiedOnRealController: true),
        new("IoWrite", RwsCapabilitySupport.Supported, RwsCapabilitySupport.Supported, RwsCapabilitySupport.Unverified,
            ReadOnly: false, RequiresMastership: true, RequiresUasGrant: true, RwsGrants.RemoteModifyInAuto,
            "RW6 / RW7", VerifiedOnRealController: false),
        new("EventLog", RwsCapabilitySupport.Supported, RwsCapabilitySupport.Partial, RwsCapabilitySupport.Partial,
            ReadOnly: true, RequiresMastership: false, RequiresUasGrant: false, null,
            "RW6 / RW7 / RW8", VerifiedOnRealController: true, "LIFO 排序需 RWS 2.1"),
        new("WebSocket", RwsCapabilitySupport.Supported, RwsCapabilitySupport.Supported, RwsCapabilitySupport.Unverified,
            ReadOnly: true, RequiresMastership: false, RequiresUasGrant: false, null,
            "RW6 / RW7", VerifiedOnRealController: true),
        new("CfgRead", RwsCapabilitySupport.Supported, RwsCapabilitySupport.Supported, RwsCapabilitySupport.Unverified,
            ReadOnly: true, RequiresMastership: false, RequiresUasGrant: false, null,
            "RW6 / RW7", VerifiedOnRealController: true),
        new("CfgWrite", RwsCapabilitySupport.Supported, RwsCapabilitySupport.Supported, RwsCapabilitySupport.Unverified,
            ReadOnly: false, RequiresMastership: true, RequiresUasGrant: true, RwsGrants.EditConfiguration,
            "RW6 / RW7", VerifiedOnRealController: false),
        new("SafetyManagement", RwsCapabilitySupport.Partial, RwsCapabilitySupport.Partial, RwsCapabilitySupport.Partial,
            ReadOnly: false, RequiresMastership: false, RequiresUasGrant: true, RwsGrants.AccessSafety,
            "RW7 安全控制器", VerifiedOnRealController: false, "极高风险，需高权限客户端"),
        new("MotionSystem", RwsCapabilitySupport.Supported, RwsCapabilitySupport.Supported, RwsCapabilitySupport.Unverified,
            ReadOnly: true, RequiresMastership: false, RequiresUasGrant: false, null,
            "RW6 / RW7", VerifiedOnRealController: true),
        new("MotionJog", RwsCapabilitySupport.Partial, RwsCapabilitySupport.Supported, RwsCapabilitySupport.Unverified,
            ReadOnly: false, RequiresMastership: true, RequiresUasGrant: true, RwsGrants.RemoteModifyInManual,
            "RW7", VerifiedOnRealController: false, "仅手动模式且按住使能键时允许"),
        new("FileService", RwsCapabilitySupport.Supported, RwsCapabilitySupport.Supported, RwsCapabilitySupport.Unverified,
            ReadOnly: false, RequiresMastership: true, RequiresUasGrant: true, RwsGrants.FileAccess,
            "RW6 / RW7", VerifiedOnRealController: true),
        new("Devices", RwsCapabilitySupport.Supported, RwsCapabilitySupport.Supported, RwsCapabilitySupport.Unverified,
            ReadOnly: true, RequiresMastership: false, RequiresUasGrant: false, null,
            "RW6 / RW7", VerifiedOnRealController: true),
        new("Dipc", RwsCapabilitySupport.Partial, RwsCapabilitySupport.Supported, RwsCapabilitySupport.Unverified,
            ReadOnly: false, RequiresMastership: false, RequiresUasGrant: true, null,
            "RW7", VerifiedOnRealController: true),
        new("UasAdmin", RwsCapabilitySupport.Partial, RwsCapabilitySupport.Supported, RwsCapabilitySupport.Unverified,
            ReadOnly: false, RequiresMastership: false, RequiresUasGrant: true, RwsGrants.Admin,
            "RW7", VerifiedOnRealController: false, "需要 UAS 管理员权限"),
        new("Backup", RwsCapabilitySupport.Supported, RwsCapabilitySupport.Supported, RwsCapabilitySupport.Unverified,
            ReadOnly: false, RequiresMastership: false, RequiresUasGrant: true, RwsGrants.Backup,
            "RW6 / RW7", VerifiedOnRealController: false, "恢复会重启控制器"),
        new("Panel", RwsCapabilitySupport.Supported, RwsCapabilitySupport.Supported, RwsCapabilitySupport.Unverified,
            ReadOnly: false, RequiresMastership: true, RequiresUasGrant: false, null,
            "RW6 / RW7", VerifiedOnRealController: true),
        new("ControllerRestart", RwsCapabilitySupport.Supported, RwsCapabilitySupport.Supported, RwsCapabilitySupport.Unverified,
            ReadOnly: false, RequiresMastership: false, RequiresUasGrant: true, RwsGrants.Admin,
            "RW6 / RW7", VerifiedOnRealController: false, "重启前必须确认没有程序运行"),
        new("SystemUpdate", RwsCapabilitySupport.Partial, RwsCapabilitySupport.Partial, RwsCapabilitySupport.Partial,
            ReadOnly: false, RequiresMastership: false, RequiresUasGrant: true, RwsGrants.Admin,
            "RW7", VerifiedOnRealController: false, "极高风险，需高权限客户端")
    ];

    /// <summary>按能力名称查询条目（忽略大小写）。</summary>
    public static RwsCapabilityInfo? Find(string capability) =>
        Capabilities.FirstOrDefault(item =>
            string.Equals(item.Capability, capability, StringComparison.OrdinalIgnoreCase));

    /// <summary>查询某能力在指定协议版本上的支持程度。</summary>
    public static RwsCapabilitySupport GetSupport(string capability, RwsProtocolVersion version)
    {
        var info = Find(capability) ?? throw new ArgumentException($"未知能力 '{capability}'", nameof(capability));
        return version switch
        {
            RwsProtocolVersion.Rws1 => info.Rws10,
            RwsProtocolVersion.Rws2 => info.Rws20,
            RwsProtocolVersion.Rws21 => info.Rws21,
            _ => info.Rws21
        };
    }

    /// <summary>判断某能力在指定协议版本上是否可用（Supported 或 Unverified 视为可用）。</summary>
    public static bool IsSupported(string capability, RwsProtocolVersion version) =>
        GetSupport(capability, version) is RwsCapabilitySupport.Supported or RwsCapabilitySupport.Unverified;
}

/// <summary>常用 UAS 授权名称。不同 RobotWare 版本可能略有差异，可通过 <see cref="RwsClient.CheckGrantAsync"/> 查询。</summary>
public static class RwsGrants
{
    public const string RemoteStartStopInAuto = "UAS_REMOTE_START_STOP_IN_AUTO";
    public const string RemoteStartStopInManual = "UAS_REMOTE_START_STOP_IN_MANUAL";
    public const string RemoteModifyInAuto = "UAS_REMOTE_MODIFY_IN_AUTO";
    public const string RemoteModifyInManual = "UAS_REMOTE_MODIFY_IN_MANUAL";
    public const string EditRapid = "UAS_EDIT_RAPID";
    public const string EditConfiguration = "UAS_EDIT_CONFIGURATION";
    public const string AccessSafety = "UAS_ACCESS_SAFETY";
    public const string Backup = "UAS_BACKUP";
    public const string FileAccess = "UAS_FILE_ACCESS";
    public const string Calibration = "UAS_CALIBRATION";
    public const string Admin = "UAS_ADMIN";
}

/// <summary>UAS 授权检查结果。</summary>
public sealed record GrantCheckResult(
    string GrantName,
    bool HasGrant,
    string? UserName,
    IReadOnlyList<string> Roles,
    IReadOnlyList<string> UserGrants,
    string? Source,
    string? MissingGrant,
    string? Error = null);
