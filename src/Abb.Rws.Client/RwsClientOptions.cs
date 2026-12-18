using System.Net;

namespace Abb.Rws.Client;

/// <summary>
/// 连接与运行选项。默认处于只读模式，危险操作必须显式授权。
/// </summary>
public sealed class RwsClientOptions
{
    /// <summary>控制器地址，可以是 IP、主机名，或完整 URL（如 https://192.168.4.10）。</summary>
    public string Host { get; set; } = "127.0.0.1";

    /// <summary>端口。为空时 RWS 1.0 用 80，RWS 2.0 用 443。</summary>
    public int? Port { get; set; }

    /// <summary>是否使用 HTTPS。为空时由协议版本决定。</summary>
    public bool? UseHttps { get; set; }

    /// <summary>RWS 用户名。</summary>
    public string Username { get; set; } = "Default User";

    /// <summary>RWS 密码。不会被写入日志或异常消息。</summary>
    public string Password { get; set; } = "robotics";

    /// <summary>协议版本。默认自动探测。</summary>
    public RwsProtocolVersion Version { get; set; } = RwsProtocolVersion.Auto;

    // ── TLS / 认证 ────────────────────────────────────────────────────────

    /// <summary>是否校验 TLS 证书。ABB 控制器默认使用自签名证书，因此默认关闭。</summary>
    public bool VerifyCertificate { get; set; }

    /// <summary>允许的服务器证书指纹白名单（SHA-1 或 SHA-256 十六进制，忽略冒号和大小写）。</summary>
    public ISet<string> TrustedCertificateThumbprints { get; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

    /// <summary>自定义根证书（用于校验自签名/私有 CA 证书）。</summary>
    public ISet<System.Security.Cryptography.X509Certificates.X509Certificate2> CustomRootCertificates { get; } =
        new HashSet<System.Security.Cryptography.X509Certificates.X509Certificate2>();

    /// <summary>是否检查服务器证书有效期。</summary>
    public bool CheckCertificateExpiration { get; set; } = true;

    /// <summary>是否允许在非 HTTPS 连接上发送 Basic 认证。默认禁止。</summary>
    public bool AllowBasicAuthOverHttp { get; set; }

    /// <summary>Digest 认证最大连续失败次数，超过后抛出 <see cref="RwsAuthenticationException"/>。</summary>
    public int MaxDigestAuthFailures { get; set; } = 5;

    /// <summary>Digest nonce 的本地有效期，过期后主动重新握手。</summary>
    public TimeSpan DigestNonceLifetime { get; set; } = TimeSpan.FromMinutes(5);

    // ── HTTP 管线 ─────────────────────────────────────────────────────────

    /// <summary>可选的 HTTP 消息处理器实例（用于测试或自定义传输）。</summary>
    public HttpMessageHandler? HttpMessageHandler { get; set; }

    /// <summary>可选的 HTTP 消息处理器工厂（每次创建协议时调用）。</summary>
    public Func<HttpMessageHandler>? HttpMessageHandlerFactory { get; set; }

    /// <summary>可选代理。</summary>
    public IWebProxy? Proxy { get; set; }

    /// <summary>可选代理地址，如 http://proxy:8080。</summary>
    public string? ProxyUrl { get; set; }

    /// <summary>代理凭据。</summary>
    public System.Net.ICredentials? ProxyCredentials { get; set; }

    /// <summary>自定义 User-Agent。</summary>
    public string? UserAgent { get; set; }

    /// <summary>日志接口。默认不记录；密码、Authorization 头始终脱敏。</summary>
    public IRwsLogger Logger { get; set; } = NullRwsLogger.Instance;

    /// <summary>最大响应体字节数。默认 64 MB。</summary>
    public long MaxResponseBytes { get; set; } = 64 * 1024 * 1024;

    /// <summary>是否启用瞬时错误重试（仅幂等请求：GET/HEAD/OPTIONS）。</summary>
    public bool EnableRetry { get; set; } = true;

    /// <summary>最大重试次数。</summary>
    public int MaxRetries { get; set; } = 2;

    /// <summary>重试基础退避时间（指数退避）。</summary>
    public TimeSpan RetryBaseDelay { get; set; } = TimeSpan.FromMilliseconds(200);

    /// <summary>连接探测超时。</summary>
    public TimeSpan ConnectTimeout { get; set; } = TimeSpan.FromSeconds(10);

    /// <summary>单次 HTTP 请求超时（兼容旧名称）。</summary>
    public TimeSpan Timeout { get; set; } = TimeSpan.FromSeconds(10);

    /// <summary>单次 HTTP 请求超时。优先于 <see cref="Timeout"/>。</summary>
    public TimeSpan RequestTimeout
    {
        get => Timeout;
        set => Timeout = value;
    }

    /// <summary>WebSocket 连接/关闭超时。</summary>
    public TimeSpan WebSocketTimeout { get; set; } = TimeSpan.FromSeconds(10);

    /// <summary>是否自动重连（HTTP 连接恢复 + WebSocket 订阅重连）。</summary>
    public bool AutoReconnect { get; set; } = true;

    /// <summary>WebSocket 重连最大重试次数（0 表示无限重试）。</summary>
    public int WebSocketMaxReconnectAttempts { get; set; } = 10;

    /// <summary>WebSocket 重连基础退避时间。</summary>
    public TimeSpan WebSocketReconnectBaseDelay { get; set; } = TimeSpan.FromSeconds(1);

    /// <summary>WebSocket 重连最大退避时间。</summary>
    public TimeSpan WebSocketReconnectMaxDelay { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>WebSocket 心跳超时：超过该时间未收到任何事件视为不健康。</summary>
    public TimeSpan WebSocketHeartbeatTimeout { get; set; } = TimeSpan.FromMinutes(2);

    /// <summary>订阅队列容量。</summary>
    public int SubscriptionBufferCapacity { get; set; } = 1024;

    /// <summary>订阅队列溢出策略。</summary>
    public SubscriptionOverflowMode SubscriptionOverflowMode { get; set; } = SubscriptionOverflowMode.DropOldest;

    // ── 操作安全 ──────────────────────────────────────────────────────────

    /// <summary>操作模式。默认只读。</summary>
    public RwsOperationMode OperationMode { get; set; } = RwsOperationMode.ReadOnly;

    /// <summary>是否允许机器人运动（Jog、Lead-through 写入等）。</summary>
    public bool AllowMotion { get; set; }

    /// <summary>是否允许控制器状态控制（电机上下电、切换操作模式等）。</summary>
    public bool AllowControllerControl { get; set; }

    /// <summary>是否允许 IO 写入。</summary>
    public bool AllowIoWrite { get; set; }

    /// <summary>是否允许 RAPID 变量/模块写入。</summary>
    public bool AllowRapidWrite { get; set; }

    /// <summary>是否允许启动/停止 RAPID 程序。</summary>
    public bool AllowRapidStartStop { get; set; }

    /// <summary>是否允许控制器重启/关闭。</summary>
    public bool AllowControllerRestart { get; set; }

    /// <summary>是否允许创建备份。</summary>
    public bool AllowBackup { get; set; }

    /// <summary>是否允许恢复备份。</summary>
    public bool AllowBackupRestore { get; set; }

    /// <summary>是否允许安全控制器操作（复位/验证/锁定/解锁）。</summary>
    public bool AllowSafetyOperations { get; set; }

    /// <summary>是否允许电机校准。</summary>
    public bool AllowCalibration { get; set; }

    /// <summary>是否允许系统软件更新。</summary>
    public bool AllowSystemUpdate { get; set; }

    /// <summary>是否允许 CFG 写入/加载。</summary>
    public bool AllowConfigWrite { get; set; }

    /// <summary>是否允许文件写入/删除/重命名。</summary>
    public bool AllowFileWrite { get; set; }

    /// <summary>是否允许用户/角色管理写入。</summary>
    public bool AllowUserAdmin { get; set; }

    /// <summary>是否允许在未显式配置时启用全部危险操作（仅建议在测试/仿真环境使用）。</summary>
    public bool AllowAllDangerousOperations
    {
        set
        {
            if (!value)
            {
                return;
            }

            OperationMode = RwsOperationMode.Control;
            AllowMotion = AllowControllerControl = AllowIoWrite = AllowRapidWrite = AllowRapidStartStop = true;
            AllowControllerRestart = AllowBackup = AllowBackupRestore = true;
            AllowSafetyOperations = AllowCalibration = AllowSystemUpdate = true;
            AllowConfigWrite = AllowFileWrite = AllowUserAdmin = true;
        }
    }

    /// <summary>是否在写操作前向控制器执行真实前置检查（模式、电机、安全、控制权等）。</summary>
    public bool EnforceOperationChecks { get; set; } = true;

    /// <summary>是否在运动前执行运动安全门检查。</summary>
    public bool EnforceMotionSafetyGate { get; set; } = true;

    /// <summary>运动执行模式。默认 Live。</summary>
    public MotionExecutionMode MotionExecutionMode { get; set; } = MotionExecutionMode.Live;

    /// <summary>关节轴允许范围（度），默认 [-360, 360]。</summary>
    public (double Min, double Max) JointAxisLimits { get; set; } = (-360, 360);

    /// <summary>外部轴允许范围（度），默认 [-10000, 10000]。</summary>
    public (double Min, double Max) ExternalAxisLimits { get; set; } = (-10000, 10000);

    /// <summary>四元数归一化容差。</summary>
    public double QuaternionTolerance { get; set; } = 1e-3;

    // ── 缓存与任务 ────────────────────────────────────────────────────────

    /// <summary>系统信息缓存时长。设为 <see cref="TimeSpan.Zero"/> 可禁用缓存。</summary>
    public TimeSpan SystemInfoCacheDuration { get; set; } = TimeSpan.FromMinutes(5);

    /// <summary>备份任务默认超时。</summary>
    public TimeSpan BackupTimeout { get; set; } = TimeSpan.FromMinutes(30);

    /// <summary>备份状态轮询间隔。</summary>
    public TimeSpan BackupPollInterval { get; set; } = TimeSpan.FromSeconds(2);

    /// <summary>校准操作审计记录回调。</summary>
    public Action<RwsAuditEntry>? AuditSink { get; set; }

    // ── 文件安全策略 ──────────────────────────────────────────────────────

    /// <summary>文件访问允许的根目录前缀（为空表示不限制根目录）。</summary>
    public ISet<string> AllowedFileRoots { get; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

    /// <summary>禁止访问的系统目录前缀。默认屏蔽系统目录与内部目录。</summary>
    public ISet<string> BlockedFilePaths { get; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "$SYSTEM",
        "$HOME/INTERNAL",
        "$HOME/SYSTEM"
    };

    /// <summary>允许上传/下载的文件扩展名（为空表示不限制）。</summary>
    public ISet<string> AllowedFileExtensions { get; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

    /// <summary>最大文件字节数（0 表示不限制）。</summary>
    public long MaxFileBytes { get; set; }

    /// <summary>删除/覆盖前是否需要显式确认参数。</summary>
    public bool RequireFileWriteConfirmation { get; set; }

    /// <summary>流式传输缓冲区大小。</summary>
    public int FileTransferBufferSize { get; set; } = 81920;

    // ── 兼容辅助 ──────────────────────────────────────────────────────────

    internal TimeSpan EffectiveRequestTimeout =>
        RequestTimeout > TimeSpan.Zero ? RequestTimeout : TimeSpan.FromSeconds(10);

    internal TimeSpan EffectiveConnectTimeout =>
        ConnectTimeout > TimeSpan.Zero ? ConnectTimeout : EffectiveRequestTimeout;

    internal int EffectiveSubscriptionCapacity => Math.Max(1, SubscriptionBufferCapacity);

    internal bool IsOperationAllowed(RwsOperationType operation)
    {
        if (operation == RwsOperationType.Read || OperationMode == RwsOperationMode.ReadOnly)
        {
            return operation == RwsOperationType.Read;
        }

        return operation switch
        {
            RwsOperationType.Motion => AllowMotion,
            RwsOperationType.ControllerControl => AllowControllerControl,
            RwsOperationType.IoWrite => AllowIoWrite,
            RwsOperationType.RapidWrite => AllowRapidWrite,
            RwsOperationType.RapidStart or RwsOperationType.RapidStop => AllowRapidStartStop,
            RwsOperationType.ControllerRestart => AllowControllerRestart,
            RwsOperationType.Backup => AllowBackup,
            RwsOperationType.Restore => AllowBackupRestore,
            RwsOperationType.SafetyOperation => AllowSafetyOperations,
            RwsOperationType.Calibration => AllowCalibration,
            RwsOperationType.SystemUpdate => AllowSystemUpdate,
            RwsOperationType.ConfigWrite => AllowConfigWrite,
            RwsOperationType.FileWrite => AllowFileWrite,
            RwsOperationType.UserAdmin => AllowUserAdmin,
            _ => false
        };
    }
}
