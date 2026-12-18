namespace Abb.Rws.Client;

/// <summary>
/// RWS 协议版本。RobotWare 6 (IRC5) 使用 RWS 1.0，RobotWare 7 (OmniCore) 使用 RWS 2.0 / 2.1。
/// </summary>
public enum RwsProtocolVersion
{
    /// <summary>自动探测，依次尝试 RWS 2.0 (HTTPS 443) 和 RWS 1.0 (HTTP 80)。</summary>
    Auto = 0,

    /// <summary>RWS 1.0：IRC5 / RobotWare 6，HTTP Digest，JSON。</summary>
    Rws1 = 1,

    /// <summary>RWS 2.0：OmniCore / RobotWare 7，HTTPS Basic，XHTML。</summary>
    Rws2 = 2,

    /// <summary>RWS 2.1：在 RWS 2.0 传输层上使用 v=2.1 内容协商（如 LIFO 事件日志）。</summary>
    Rws21 = 3
}

/// <summary>
/// 控制权域。RWS 2.0 的 Edit 同时覆盖 RWS 1.0 的 cfg 和 rapid。
/// </summary>
public enum MastershipDomain
{
    /// <summary>RAPID / 配置写权限。RWS 1.0 下会同时申请 cfg 和 rapid。</summary>
    Edit,

    /// <summary>运动控制权限。</summary>
    Motion,

    /// <summary>全部域。</summary>
    All
}

/// <summary>
/// 操作模式。默认 <see cref="ReadOnly"/>，危险操作必须显式切换到 <see cref="Control"/> 并逐项授权。
/// </summary>
public enum RwsOperationMode
{
    /// <summary>只读模式：禁止运动、IO 写入、RAPID 启停、控制器重启、备份恢复、安全操作等。</summary>
    ReadOnly = 0,

    /// <summary>控制模式：允许执行已通过 <see cref="RwsClientOptions"/> 显式授权的操作。</summary>
    Control = 1
}

/// <summary>控制器操作模式（强类型）。</summary>
public enum ControllerOperationMode
{
    Unknown = 0,
    Auto,
    Manual,
    ManualFullSpeed
}

/// <summary>控制器电机/运行状态（强类型）。</summary>
public enum ControllerState
{
    Unknown = 0,
    Disconnected,
    Connecting,
    Connected,
    MotorOff,
    MotorOn,
    Running,
    Stopped,
    GuardStop,
    EmergencyStop,
    Fault
}

/// <summary>控制器连接状态。</summary>
public enum RwsConnectionState
{
    Disconnected = 0,
    Connecting,
    Connected,
    Fault
}

/// <summary>备份任务状态。</summary>
public enum BackupState
{
    Unknown = 0,
    Ready,
    InProgress,
    Completed,
    Failed,
    Restoring,
    Restarting
}

/// <summary>安全状态（强类型）。</summary>
public enum RwsSafetyState
{
    Unknown = 0,
    Normal,
    GuardStop,
    EmergencyStop,
    ProtectiveStop,
    SafeStop,
    Fault
}

/// <summary>RAPID 运行状态（强类型）。</summary>
public enum RapidRunState
{
    Unknown = 0,
    Stopped,
    Running,
    Paused,
    Stopping
}

/// <summary>事件日志严重等级。</summary>
public enum EventSeverity
{
    Unknown = 0,
    Info,
    Warning,
    Error
}

/// <summary>运动执行模式。Simulation 只做校验和预览，不发送真实运动指令。</summary>
public enum MotionExecutionMode
{
    Live = 0,
    Simulation = 1
}

/// <summary>操作类型，用于危险操作授权和操作前检查。</summary>
public enum RwsOperationType
{
    Read = 0,
    Motion,
    ControllerControl,
    IoWrite,
    RapidWrite,
    RapidStart,
    RapidStop,
    ControllerRestart,
    Backup,
    Restore,
    SafetyOperation,
    Calibration,
    SystemUpdate,
    ConfigWrite,
    FileWrite,
    UserAdmin
}

/// <summary>IO 信号方向。</summary>
public enum SignalDirection
{
    Unknown = 0,
    Input,
    Output,
    InputOutput
}

/// <summary>IO 信号类型。</summary>
public enum AbbSignalKind
{
    Unknown = 0,
    Digital,
    Analog,
    Group,
    String
}

/// <summary>示教器面板命令状态。</summary>
public enum PanelCommandState
{
    Unknown = 0,
    Accepted,
    Completed,
    Rejected,
    ModeRestricted,
    SafetyRestricted
}

/// <summary>示教器面板语言（常见 RobotWare 语言）。</summary>
public enum PanelLanguage
{
    Unknown = 0,
    English,
    ChineseSimplified,
    ChineseTraditional,
    Japanese,
    Korean,
    German,
    French,
    Spanish,
    Italian,
    Portuguese,
    Russian
}

/// <summary>WebSocket 订阅队列溢出策略。</summary>
public enum SubscriptionOverflowMode
{
    /// <summary>丢弃最旧的事件。</summary>
    DropOldest = 0,

    /// <summary>丢弃最新的事件。</summary>
    DropNewest = 1,

    /// <summary>阻塞写入直到消费者读取（可能阻塞接收循环）。</summary>
    Wait = 2,

    /// <summary>队列溢出时断开订阅并触发溢出事件。</summary>
    Disconnect = 3
}

/// <summary>错误分类，用于诊断与重试判断。</summary>
public enum RwsErrorCategory
{
    None = 0,
    Authentication,
    Authorization,
    NetworkUnreachable,
    Timeout,
    Certificate,
    Unsupported,
    Protocol,
    Controller,
    Safety,
    OperationRejected,
    Unknown
}
