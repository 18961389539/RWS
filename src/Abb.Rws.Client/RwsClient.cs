using System.Diagnostics;
using System.Globalization;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Text.RegularExpressions;
using Abb.Rws.Client.Internal;

namespace Abb.Rws.Client;

/// <summary>
/// 同时支持 RWS 1.0 (IRC5 / RobotWare 6) 和 RWS 2.0/2.1 (OmniCore / RobotWare 7) 的客户端。
/// 创建实例请使用 <see cref="ConnectAsync"/> 或 <see cref="ConnectWithDiagnosticsAsync"/>。
/// 默认处于只读模式，危险操作必须通过 <see cref="RwsClientOptions"/> 显式授权。
/// </summary>
public sealed partial class RwsClient : IDisposable, IAsyncDisposable
{
    private readonly IRwsProtocol _protocol;
    private readonly RwsClientOptions _options;
    private readonly bool _verifyCertificate;
    private int _connectionState = (int)RwsConnectionState.Disconnected;
    private int _disposed;
    private DateTimeOffset? _lastSuccessfulRequest;
    private Exception? _lastError;

    private RwsClient(IRwsProtocol protocol, RwsClientOptions options)
    {
        _protocol = protocol;
        _options = options;
        _verifyCertificate = options.VerifyCertificate;
        _protocol.RequestCompleted += OnRequestCompleted;
        _protocol.CertificateChanged += info => CertificateChanged?.Invoke(info);
    }

    /// <summary>用于测试的工厂方法，注入自定义协议实现。</summary>
    internal static RwsClient CreateForTesting(IRwsProtocol protocol, RwsClientOptions? options = null)
    {
        var opts = options ?? new RwsClientOptions();
        var client = new RwsClient(protocol, opts);
        client.SetConnectionState(RwsConnectionState.Connected, "测试注入");
        return client;
    }

    internal IRwsProtocol Protocol => _protocol;

    internal bool VerifyCertificate => _verifyCertificate;

    /// <summary>当前客户端使用的选项。</summary>
    public RwsClientOptions Options => _options;

    /// <summary>实际使用的协议版本。</summary>
    public RwsProtocolVersion Version => _protocol.Version;

    /// <summary>是否使用 RWS 2.x 传输与资源路径（2.0 与 2.1 共用）。</summary>
    public bool IsRws2Family => Version is RwsProtocolVersion.Rws2 or RwsProtocolVersion.Rws21;

    /// <summary>实际连接的控制器地址。</summary>
    public Uri BaseUri => _protocol.BaseUri;

    /// <summary>最近一次连接探测的全部尝试。</summary>
    public IReadOnlyList<RwsConnectionAttempt> LastConnectionAttempts { get; private set; } = [];

    /// <summary>最近一次成功请求的时间。</summary>
    public DateTimeOffset? LastSuccessfulRequest => _lastSuccessfulRequest;

    /// <summary>最近一次错误。</summary>
    public Exception? LastError => _lastError;

    /// <summary>当前连接状态。</summary>
    public RwsConnectionState ConnectionState => (RwsConnectionState)Volatile.Read(ref _connectionState);

    /// <summary>是否已连接。</summary>
    public bool IsConnected => ConnectionState == RwsConnectionState.Connected;

    /// <summary>控制器证书信息（连接建立或变更后可用）。</summary>
    public RwsCertificateInfo? LastCertificate => _protocol.LastCertificate;

    /// <summary>连接状态变化事件。</summary>
    public event EventHandler<RwsConnectionChangedEventArgs>? ConnectionChanged;

    /// <summary>服务器证书变更事件。</summary>
    public event Action<RwsCertificateInfo>? CertificateChanged;

    /// <summary>每次 HTTP 请求完成后触发（用于监控/诊断）。</summary>
    public event Action<RwsRequestInfo>? RequestCompleted;

    /// <summary>
    /// 连接控制器并自动探测 RWS 版本。
    /// </summary>
    public static async Task<RwsClient> ConnectAsync(RwsClientOptions options, CancellationToken ct = default)
    {
        var result = await ConnectWithDiagnosticsAsync(options, ct).ConfigureAwait(false);
        return result.Client;
    }

    /// <summary>
    /// 连接控制器并返回结构化诊断信息（尝试过的地址、协议、状态码、错误分类）。
    /// </summary>
    public static async Task<RwsConnectionResult> ConnectWithDiagnosticsAsync(RwsClientOptions options,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(options);

        var (host, port, https) = NormalizeHost(options);
        var attempts = new List<RwsConnectionAttempt>();
        RwsException? authError = null;
        Exception? lastError = null;
        RwsErrorCategory lastCategory = RwsErrorCategory.Unknown;

        foreach (var (version, candidatePort, candidateHttps) in BuildCandidates(options, port, https))
        {
            IRwsProtocol? protocol = null;
            var scheme = candidateHttps ? "https" : "http";
            var baseUri = new Uri($"{scheme}://{host}:{candidatePort}/");
            var stopwatch = Stopwatch.StartNew();
            try
            {
                protocol = CreateProtocol(version, baseUri, options);
                using var probeCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                probeCts.CancelAfter(options.EffectiveConnectTimeout);
                await protocol.GetAsync("rw/system", probeCts.Token).ConfigureAwait(false);
                stopwatch.Stop();
                attempts.Add(new RwsConnectionAttempt(version, baseUri, true, 200, null,
                    RwsErrorCategory.None, stopwatch.Elapsed));

                var client = new RwsClient(protocol, options)
                {
                    LastConnectionAttempts = attempts.ToList()
                };
                client.SetConnectionState(RwsConnectionState.Connected, $"已连接 {baseUri}");
                return new RwsConnectionResult(client, attempts);
            }
            catch (Exception ex)
            {
                stopwatch.Stop();
                lastError = ex;
                var (category, statusCode, message) = ClassifyConnectError(ex, ct);
                lastCategory = category;
                attempts.Add(new RwsConnectionAttempt(version, baseUri, false, statusCode,
                    RwsSecretRedactor.Redact(message), category, stopwatch.Elapsed));

                if (category is RwsErrorCategory.Authentication or RwsErrorCategory.Authorization &&
                    authError is null)
                {
                    authError = ex as RwsException ?? RwsException.FromStatus(
                        statusCode is { } status ? (System.Net.HttpStatusCode)status
                            : System.Net.HttpStatusCode.Unauthorized, message, null, "rw/system", "GET", baseUri);
                }

                protocol?.Dispose();
            }
        }

        var summary = string.Join("；", attempts.Select(attempt =>
            $"{attempt.Endpoint} ({attempt.Version}) " +
            (attempt.Success ? "成功" : $"{attempt.Error} [{attempt.ErrorCategory}]")));

        if (authError is not null)
        {
            authError.Attempts = attempts.ToList();
            authError.RawResponse ??= null;
            throw authError;
        }

        var connectionError = new RwsConnectionException(
            $"无法连接 ABB 控制器 {host}。尝试: {summary}", 0, null, lastError)
        {
            Category = lastCategory == RwsErrorCategory.Unknown ? RwsErrorCategory.NetworkUnreachable : lastCategory,
            Attempts = attempts.ToList(),
            SuggestedAction = lastCategory switch
            {
                RwsErrorCategory.Certificate => "检查 VerifyCertificate、证书指纹白名单或自定义根证书",
                RwsErrorCategory.Timeout => "检查网络连通性或增大 ConnectTimeout",
                _ => "检查控制器电源、网络、IP/端口以及 RWS 服务是否启用"
            },
            IsRetryable = true
        };
        throw connectionError;
    }

    // ---------------------------------------------------------------------
    // 读取
    // ---------------------------------------------------------------------

    /// <summary>读取控制器状态，如 motoron / motoroff / guardstop。</summary>
    public async Task<string> GetControllerStateAsync(CancellationToken ct = default)
    {
        var resource = IsRws2Family ? "rw/panel/ctrl-state" : "rw/panel/ctrlstate";
        return (await _protocol.GetAsync(resource, ct).ConfigureAwait(false)).First().Require("ctrlstate");
    }

    /// <summary>读取操作模式，如 AUTO / MANR。</summary>
    public async Task<string> GetOperationModeAsync(CancellationToken ct = default)
    {
        return (await _protocol.GetAsync("rw/panel/opmode", ct).ConfigureAwait(false)).First().Require("opmode");
    }

    /// <summary>读取速度倍率 0-100。</summary>
    public async Task<double> GetSpeedRatioAsync(CancellationToken ct = default)
    {
        return ToDouble((await _protocol.GetAsync("rw/panel/speedratio", ct).ConfigureAwait(false)).First(),
            "speedratio");
    }

    /// <summary>读取 RAPID 执行状态。</summary>
    public async Task<RapidExecutionState> GetExecutionStateAsync(CancellationToken ct = default)
    {
        var item = (await _protocol.GetAsync("rw/rapid/execution", ct).ConfigureAwait(false)).First();
        return new RapidExecutionState(item.Require("ctrlexecstate"), item.Require("cycle"));
    }

    /// <summary>读取所有 RAPID 任务。</summary>
    public async Task<IReadOnlyList<AbbTask>> GetTasksAsync(CancellationToken ct = default)
    {
        var result = await _protocol.GetAsync("rw/rapid/tasks", ct).ConfigureAwait(false);
        return result.Items
            .Where(item => item.Value("name") is not null)
            .Select(ParseTask)
            .ToList();
    }

    /// <summary>读取当前关节目标（度）。</summary>
    public async Task<JointTarget> GetJointTargetAsync(string mechUnit = "ROB_1",
        CancellationToken ct = default)
    {
        var item = (await _protocol.GetAsync($"rw/motionsystem/mechunits/{Escape(mechUnit)}/jointtarget", ct)
            .ConfigureAwait(false)).First();
        return new JointTarget(
            Numbers(item, "rax_1", "rax_2", "rax_3", "rax_4", "rax_5", "rax_6"),
            Numbers(item, "eax_a", "eax_b", "eax_c", "eax_d", "eax_e", "eax_f"));
    }

    /// <summary>读取当前笛卡尔目标（mm / 四元数）。</summary>
    public async Task<RobTarget> GetRobTargetAsync(string mechUnit = "ROB_1", string tool = "tool0",
        string wobj = "wobj0", string coordinate = "Base", CancellationToken ct = default)
    {
        var query = RwsPathBuilder.BuildQuery(("tool", tool), ("wobj", wobj), ("coordinate", coordinate));
        var resource =
            $"rw/motionsystem/mechunits/{Escape(mechUnit)}/robtarget?{query}";
        var item = (await _protocol.GetAsync(resource, ct).ConfigureAwait(false)).First();
        var extKeys = IsRws2Family
            ? new[] { "eax_a", "eax_b", "eax_c", "eax_d", "eax_e", "eax_f" }
            : new[] { "eaxa", "eaxb", "eaxc", "eaxd", "eaxe", "eaxf" };
        return new RobTarget(
            Numbers(item, "x", "y", "z"),
            Numbers(item, "q1", "q2", "q3", "q4"),
            Numbers(item, "cf1", "cf4", "cf6", "cfx"),
            Numbers(item, extKeys));
    }

    /// <summary>读取单个 IO 信号。</summary>
    public async Task<AbbSignal> GetSignalAsync(string signal, string network = "Local", string device = "DRV_1",
        CancellationToken ct = default)
    {
        var resource =
            $"rw/iosystem/signals/{RwsPathBuilder.SignalPath(network, device, signal)}";
        var item = (await _protocol.GetAsync(resource, ct).ConfigureAwait(false)).First();
        return ParseSignal(item);
    }

    /// <summary>读取 IO 信号列表（默认最多 100 条）。</summary>
    public async Task<IReadOnlyList<AbbSignal>> GetSignalsAsync(int limit = 100,
        CancellationToken ct = default)
    {
        var result = await _protocol.GetAsync($"rw/iosystem/signals?limit={limit}", ct).ConfigureAwait(false);
        return result.Items.Select(ParseSignal).ToList();
    }

    /// <summary>读取数字量输入/输出。</summary>
    public async Task<int> GetDigitalIoAsync(string signal, string network = "Local", string device = "DRV_1",
        CancellationToken ct = default)
    {
        var value = (await GetSignalAsync(signal, network, device, ct).ConfigureAwait(false)).LValue;
        return (int)ParseDouble(value, signal);
    }

    /// <summary>读取模拟量输入/输出。</summary>
    public async Task<double> GetAnalogIoAsync(string signal, string network = "Local", string device = "DRV_1",
        CancellationToken ct = default)
    {
        var value = (await GetSignalAsync(signal, network, device, ct).ConfigureAwait(false)).LValue;
        return ParseDouble(value, signal);
    }

    /// <summary>搜索 RAPID 持久变量。</summary>
    public async Task<IReadOnlyList<RapidSymbol>> GetRapidSymbolsAsync(string task = "T_ROB1",
        bool persistentOnly = true, CancellationToken ct = default)
    {
        var form = new Dictionary<string, string>
        {
            ["view"] = "block",
            ["vartyp"] = "any",
            ["blockurl"] = $"RAPID/{task}",
            ["symtyp"] = persistentOnly ? "per" : "any",
            ["recursive"] = "true",
            ["skipshared"] = "FALSE",
            ["onlyused"] = "FALSE",
            ["stack"] = "0",
            ["posl"] = "0",
            ["posc"] = "0"
        };

        var resource = IsRws2Family
            ? "rw/rapid/symbols/search"
            : "rw/rapid/symbols?action=search-symbols";
        var result = await _protocol.PostAsync(resource, form, ct).ConfigureAwait(false);

        return result.Items.Select(item => new RapidSymbol(
            item.Value("symburl") ?? item.Title ?? string.Empty,
            item.Value("name") ?? string.Empty,
            item.Value("dattyp") ?? string.Empty,
            ParseInt(item.Value("ndim")),
            item.Value("typurl"))).ToList();
    }

    /// <summary>
    /// 读取 RAPID 变量原始字符串。symbol 可以是 "Module1/var"，也可以是完整 "RAPID/T_ROB1/Module1/var"。
    /// </summary>
    public async Task<string> GetRapidVariableAsync(string symbol, string task = "T_ROB1",
        CancellationToken ct = default)
    {
        var symbolUrl = NormalizeSymbolUrl(symbol, task);
        var resource = IsRws2Family
            ? $"rw/rapid/symbol/{symbolUrl}/data"
            : $"rw/rapid/symbol/data/{symbolUrl}";
        return (await _protocol.GetAsync(resource, ct).ConfigureAwait(false)).First().Require("value");
    }

    /// <summary>读取 RAPID num 变量。</summary>
    public async Task<double> GetRapidVariableNumAsync(string symbol, string task = "T_ROB1",
        CancellationToken ct = default)
    {
        return ParseDouble(await GetRapidVariableAsync(symbol, task, ct).ConfigureAwait(false), symbol);
    }

    /// <summary>读取 RAPID num 数组变量。</summary>
    public async Task<double[]> GetRapidVariableNumArrayAsync(string symbol, string task = "T_ROB1",
        CancellationToken ct = default)
    {
        return ParseRapidArray(await GetRapidVariableAsync(symbol, task, ct).ConfigureAwait(false), symbol);
    }

    /// <summary>读取 RAPID jointtarget 变量。</summary>
    public async Task<JointTarget> GetRapidVariableJointTargetAsync(string symbol, string task = "T_ROB1",
        CancellationToken ct = default)
    {
        return ParseJointTarget(await GetRapidVariableAsync(symbol, task, ct).ConfigureAwait(false), symbol);
    }

    /// <summary>读取 RAPID jointtarget 数组变量。</summary>
    public async Task<IReadOnlyList<JointTarget>> GetRapidVariableJointTargetArrayAsync(string symbol,
        string task = "T_ROB1", CancellationToken ct = default)
    {
        return ParseJointTargetArray(await GetRapidVariableAsync(symbol, task, ct).ConfigureAwait(false), symbol);
    }

    /// <summary>读取 RAPID robtarget 变量。</summary>
    public async Task<RobTarget> GetRapidVariableRobTargetAsync(string symbol, string task = "T_ROB1",
        CancellationToken ct = default)
    {
        return ParseRobTarget(await GetRapidVariableAsync(symbol, task, ct).ConfigureAwait(false), symbol);
    }

    /// <summary>读取 RAMDISK 路径。</summary>
    public async Task<string> GetRamdiskPathAsync(CancellationToken ct = default)
    {
        var item = (await _protocol.GetAsync("ctrl/$RAMDISK", ct).ConfigureAwait(false)).First();
        return item.Value("value") ?? item.Value("_value")
            ?? throw new RwsException("RWS 响应缺少 RAMDISK 路径");
    }

    /// <summary>读取事件日志。</summary>
    public Task<IReadOnlyList<AbbEventLogEntry>> GetEventLogAsync(int domain = 0, int limit = 50,
        CancellationToken ct = default)
    {
        return GetEventLogAsync(domain, limit, 1, "fifo", "en", ct);
    }

    /// <summary>读取事件日志。start 为 1 基页码；order=lifo 需要 RWS 2.1。</summary>
    public async Task<IReadOnlyList<AbbEventLogEntry>> GetEventLogAsync(int domain, int limit, int start,
        string order, string lang, CancellationToken ct = default)
    {
        if (start < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(start), "事件日志页码从 1 开始");
        }

        var query = $"?lang={Uri.EscapeDataString(lang)}&limit={limit}&start={start}" +
                    $"&order={Uri.EscapeDataString(order)}";
        var resource = IsRws2Family
            ? $"rw/elog/{domain}{query}"
            : $"rw/elog/{domain}/{query}";

        // RWS 2.0 不支持 LIFO 排序，控制器要求改用 v=2.1。
        var result = order.Equals("lifo", StringComparison.OrdinalIgnoreCase) &&
                     IsRws2Family
            ? await _protocol.GetAsync(resource, "application/xhtml+xml;v=2.1", ct).ConfigureAwait(false)
            : await _protocol.GetAsync(resource, ct).ConfigureAwait(false);
        return result.Items.Select(item => ParseEventLog(item, domain)).ToList();
    }

    /// <summary>读取控制权状态。</summary>
    public async Task<string> GetMastershipStateAsync(MastershipDomain domain = MastershipDomain.Edit,
        CancellationToken ct = default)
    {
        if (domain == MastershipDomain.All)
        {
            throw new ArgumentException("查询状态请指定 Edit 或 Motion", nameof(domain));
        }

        var path = IsRws2Family
            ? (domain == MastershipDomain.Motion ? "motion" : "edit")
            : (domain == MastershipDomain.Motion ? "motion" : "rapid");
        var item = (await _protocol.GetAsync($"rw/mastership/{path}", ct).ConfigureAwait(false)).First();
        return item.Value("mastership") ?? item.Title ?? string.Empty;
    }

    /// <summary>列出控制器文件。</summary>
    public async Task<IReadOnlyList<AbbFileInfo>> ListFilesAsync(string path = "$HOME",
        CancellationToken ct = default)
    {
        var normalized = RwsFilePolicy.Validate(path, _options, FileAccessKind.List);
        var result = await _protocol.GetAsync("fileservice/" + EscapePath(normalized), ct).ConfigureAwait(false);
        return result.Items.Select(item => new AbbFileInfo(
            item.Title ?? string.Empty,
            (item.Type ?? string.Empty).Contains("dir", StringComparison.OrdinalIgnoreCase),
            ParseNullableLong(item.Value("fs-size")))).ToList();
    }

    /// <summary>下载控制器文件（受文件安全策略与审计保护）。</summary>
    public async Task<byte[]> DownloadFileAsync(string path, CancellationToken ct = default)
    {
        using var buffer = new MemoryStream();
        await DownloadFileToStreamAsync(path, buffer, null, ct).ConfigureAwait(false);
        return buffer.ToArray();
    }

    // ---------------------------------------------------------------------
    // 写入
    // ---------------------------------------------------------------------

    /// <summary>申请控制权。写操作前必须调用。</summary>
    public async Task RequestMastershipAsync(MastershipDomain domain = MastershipDomain.Edit,
        CancellationToken ct = default)
    {
        foreach (var resource in MastershipResources(domain, request: true))
        {
            await _protocol.PostAsync(resource, null, ct).ConfigureAwait(false);
        }
    }

    /// <summary>释放控制权。</summary>
    public async Task ReleaseMastershipAsync(MastershipDomain domain = MastershipDomain.Edit,
        CancellationToken ct = default)
    {
        foreach (var resource in MastershipResources(domain, request: false))
        {
            await _protocol.PostAsync(resource, null, ct).ConfigureAwait(false);
        }
    }

    /// <summary>申请控制权并在释放时自动归还（异常安全）。</summary>
    public async Task<MastershipLease> AcquireMastershipAsync(MastershipDomain domain = MastershipDomain.Edit,
        CancellationToken ct = default)
    {
        await RequestMastershipAsync(domain, ct).ConfigureAwait(false);
        return new MastershipLease(this, domain);
    }

    /// <summary>设置速度倍率 0-100。需要 ControllerControl 授权。</summary>
    public async Task SetSpeedRatioAsync(double ratio, CancellationToken ct = default)
    {
        if (!double.IsFinite(ratio) || ratio < 0 || ratio > 100)
        {
            throw new ArgumentOutOfRangeException(nameof(ratio), "速度倍率必须在 0-100 之间");
        }

        await EnsureOperationReadyAsync(RwsOperationType.ControllerControl, ct).ConfigureAwait(false);
        var form = new Dictionary<string, string>
        {
            ["speed-ratio"] = ratio.ToString(CultureInfo.InvariantCulture)
        };
        await _protocol.PostAsync("rw/panel/speedratio?action=setspeedratio", form, ct).ConfigureAwait(false);
    }

    /// <summary>写数字量输出。需要 Edit 控制权。network/device 传空时按信号名直接写。</summary>
    public async Task SetDigitalIoAsync(string signal, bool value, string? network = "Local", string? device = "DRV_1",
        CancellationToken ct = default)
    {
        await EnsureOperationReadyAsync(RwsOperationType.IoWrite, ct).ConfigureAwait(false);
        var signalPath = RwsPathBuilder.SignalPath(network, device, signal);
        var resource = IsRws2Family
            ? $"rw/iosystem/signals/{signalPath}/set-value"
            : $"rw/iosystem/signals/{signalPath}?action=set";
        var form = new Dictionary<string, string> { ["lvalue"] = value ? "1" : "0" };
        await _protocol.PostAsync(resource, form, ct).ConfigureAwait(false);
    }

    /// <summary>写模拟量输出。需要 Edit 控制权。network/device 传空时按信号名直接写。</summary>
    public async Task SetAnalogIoAsync(string signal, double value, string? network = "Local", string? device = "DRV_1",
        CancellationToken ct = default)
    {
        await EnsureOperationReadyAsync(RwsOperationType.IoWrite, ct).ConfigureAwait(false);
        var signalPath = RwsPathBuilder.SignalPath(network, device, signal);
        var resource = IsRws2Family
            ? $"rw/iosystem/signals/{signalPath}/set-value"
            : $"rw/iosystem/signals/{signalPath}?action=set";
        var form = new Dictionary<string, string>
        {
            ["mode"] = "value",
            ["lvalue"] = value.ToString(CultureInfo.InvariantCulture)
        };
        await _protocol.PostAsync(resource, form, ct).ConfigureAwait(false);
    }

    /// <summary>写 RAPID 变量。需要 Edit 控制权。</summary>
    public async Task SetRapidVariableAsync(string symbol, string value, string task = "T_ROB1",
        CancellationToken ct = default)
    {
        await EnsureOperationReadyAsync(RwsOperationType.RapidWrite, ct).ConfigureAwait(false);
        var symbolUrl = NormalizeSymbolUrl(symbol, task);
        var resource = IsRws2Family
            ? $"rw/rapid/symbol/{symbolUrl}/data?action=set"
            : $"rw/rapid/symbol/data/{symbolUrl}?action=set";
        var form = new Dictionary<string, string> { ["value"] = value };
        await _protocol.PostAsync(resource, form, ct).ConfigureAwait(false);
    }

    /// <summary>启动 RAPID 程序。</summary>
    public async Task StartAsync(string cycle = "asis", CancellationToken ct = default)
    {
        await EnsureOperationReadyAsync(RwsOperationType.RapidStart, ct).ConfigureAwait(false);
        var form = new Dictionary<string, string>
        {
            ["regain"] = "continue",
            ["execmode"] = "continue",
            ["cycle"] = cycle,
            ["condition"] = "none",
            ["stopatbp"] = "disabled",
            ["alltaskbytsp"] = "true"
        };
        var resource = IsRws2Family
            ? "rw/rapid/execution/start"
            : "rw/rapid/execution?action=start";
        await _protocol.PostAsync(resource, form, ct).ConfigureAwait(false);
    }

    /// <summary>停止 RAPID 程序。</summary>
    public async Task StopAsync(CancellationToken ct = default)
    {
        await EnsureOperationReadyAsync(RwsOperationType.RapidStop, ct).ConfigureAwait(false);
        var form = new Dictionary<string, string> { ["stopmode"] = "stop" };
        var resource = IsRws2Family
            ? "rw/rapid/execution/stop"
            : "rw/rapid/execution?action=stop";
        await _protocol.PostAsync(resource, form, ct).ConfigureAwait(false);
    }

    /// <summary>重置程序指针到 main。</summary>
    public async Task ResetProgramPointerAsync(CancellationToken ct = default)
    {
        await EnsureOperationReadyAsync(RwsOperationType.RapidWrite, ct).ConfigureAwait(false);
        var resource = IsRws2Family
            ? "rw/rapid/execution/resetpp"
            : "rw/rapid/execution?action=resetpp";
        await _protocol.PostAsync(resource, null, ct).ConfigureAwait(false);
    }

    /// <summary>上传文件到控制器。需要 Edit 控制权，并遵循文件安全策略。</summary>
    public Task UploadFileAsync(string path, byte[] content, CancellationToken ct = default) =>
        UploadFileAsync(path, content, new FileTransferOptions(), ct);

    /// <summary>上传文件到控制器（可显式确认覆盖）。</summary>
    public Task UploadFileAsync(string path, byte[] content, bool confirmOverwrite,
        CancellationToken ct = default) =>
        UploadFileAsync(path, content, new FileTransferOptions { ConfirmOverwrite = confirmOverwrite }, ct);

    /// <summary>上传文件到控制器（带传输选项）。</summary>
    public async Task UploadFileAsync(string path, byte[] content, FileTransferOptions options,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(content);
        ArgumentNullException.ThrowIfNull(options);
        var normalized = RwsFilePolicy.Validate(path, _options, FileAccessKind.Write);
        await EnsureOverwriteConfirmedAsync(normalized, options.ConfirmOverwrite, ct).ConfigureAwait(false);
        await EnsureOperationReadyAsync(RwsOperationType.FileWrite, ct).ConfigureAwait(false);
        if (options.MaxBytes is { } max && content.LongLength > max)
        {
            throw RwsFilePolicy.Reject($"文件大小超过限制 {max} 字节：{normalized}");
        }

        await _protocol.PutBytesAsync("fileservice/" + EscapePath(normalized), content, ct).ConfigureAwait(false);
        RecordAudit("File", "Upload", normalized, true, $"{content.LongLength} bytes");
    }

    /// <summary>删除控制器文件。需要 Edit 控制权，并遵循文件安全策略。</summary>
    public Task DeleteFileAsync(string path, CancellationToken ct = default) =>
        DeleteFileAsync(path, confirmed: false, ct);

    // ---------------------------------------------------------------------
    // 操作授权与状态
    // ---------------------------------------------------------------------

    /// <summary>检查危险操作是否已在选项中授权；未授权直接抛出。</summary>
    public void EnsureOperationAllowed(RwsOperationType operation)
    {
        if (_options.IsOperationAllowed(operation))
        {
            return;
        }

        var reason = operation == RwsOperationType.Read
            ? "操作未被允许"
            : $"操作 {operation} 未授权：OperationMode={_options.OperationMode}，请显式启用对应的 Allow* 选项";
        var check = new RwsOperationCheck("OperationAuthorization", false, reason);
        var exception = new RwsOperationRejectedException(reason)
        {
            Operation = operation,
            Category = RwsErrorCategory.OperationRejected,
            IsRetryable = false,
            SuggestedAction = "确认现场安全后，在 RwsClientOptions 中设置 OperationMode=Control 并启用对应 Allow* 开关",
            ControllerAddress = BaseUri
        };
        exception.Checks = [check];
        RecordAudit("Operation", operation.ToString(), BaseUri.ToString(), false, reason);
        throw exception;
    }

    /// <summary>检查授权，并在启用时执行控制器前置检查。</summary>
    internal async Task EnsureOperationReadyAsync(RwsOperationType operation, CancellationToken ct = default)
    {
        EnsureOperationAllowed(operation);
        if (!_options.EnforceOperationChecks || operation == RwsOperationType.Read)
        {
            return;
        }

        var validation = await ValidateOperationAsync(operation, ct).ConfigureAwait(false);
        if (validation.Allowed)
        {
            return;
        }

        var failed = validation.FailedChecks;
        var reason = $"操作 {operation} 前置检查未通过：" +
                     string.Join("；", failed.Select(check => $"{check.Name}({check.Detail})"));
        RecordAudit("Operation", operation.ToString(), BaseUri.ToString(), false, reason);
        var exception = new RwsOperationRejectedException(reason)
        {
            Operation = operation,
            Category = RwsErrorCategory.OperationRejected,
            IsRetryable = false,
            SuggestedAction = "根据失败检查项调整控制器模式、电机、安全状态、控制权或 UAS 授权",
            ControllerAddress = BaseUri
        };
        exception.Checks = failed;
        throw exception;
    }

    internal void RecordAudit(string category, string action, string? target, bool success, string? detail = null)
    {
        var entry = new RwsAuditEntry(DateTimeOffset.UtcNow, category, action, target, success, detail);
        try
        {
            _options.AuditSink?.Invoke(entry);
        }
        catch
        {
            // 审计回调异常不影响主流程
        }

        _options.Logger.Log(success ? RwsLogLevel.Information : RwsLogLevel.Warning,
            $"[Audit] {category}/{action} target={target} success={success} {RwsSecretRedactor.Redact(detail)}");
    }

    private void OnRequestCompleted(RwsRequestInfo info)
    {
        RequestCompleted?.Invoke(info);
        _options.Logger.Log(info.Success ? RwsLogLevel.Debug : RwsLogLevel.Warning,
            $"{info.Method} {RwsSecretRedactor.Redact(info.Resource)} -> " +
            $"{(info.StatusCode?.ToString(CultureInfo.InvariantCulture) ?? "ERR")} {info.Duration.TotalMilliseconds:F0}ms " +
            $"{RwsSecretRedactor.Redact(info.Error)}");

        if (info.Success)
        {
            _lastSuccessfulRequest = DateTimeOffset.UtcNow;
            _lastError = null;
            if (ConnectionState != RwsConnectionState.Connected)
            {
                SetConnectionState(RwsConnectionState.Connected, "请求成功");
            }

            return;
        }

        if (info.Exception is not null)
        {
            _lastError = info.Exception;
        }
        else if (!string.IsNullOrEmpty(info.Error))
        {
            _lastError = new RwsException(info.Error);
        }

        if (info.ErrorCategory is RwsErrorCategory.NetworkUnreachable or RwsErrorCategory.Timeout or
            RwsErrorCategory.Certificate)
        {
            SetConnectionState(RwsConnectionState.Disconnected, info.Error ?? "连接中断", info.Exception);
        }
    }

    private void SetConnectionState(RwsConnectionState state, string? reason = null, Exception? error = null)
    {
        var previous = (RwsConnectionState)Interlocked.Exchange(ref _connectionState, (int)state);
        if (previous == state)
        {
            return;
        }

        ConnectionChanged?.Invoke(this, new RwsConnectionChangedEventArgs(previous, state, reason, error));
    }

    // ---------------------------------------------------------------------
    // 内部实现
    // ---------------------------------------------------------------------

    private IEnumerable<string> MastershipResources(MastershipDomain domain, bool request)
    {
        var action = request ? "request" : "release";
        if (IsRws2Family)
        {
            yield return domain switch
            {
                MastershipDomain.Motion => $"rw/mastership/motion/{action}",
                MastershipDomain.All => $"rw/mastership/{action}",
                _ => $"rw/mastership/edit/{action}"
            };
        }
        else
        {
            switch (domain)
            {
                case MastershipDomain.Motion:
                    yield return $"rw/mastership/motion?action={action}";
                    break;
                case MastershipDomain.All:
                    yield return $"rw/mastership?action={action}";
                    break;
                default:
                    yield return $"rw/mastership/cfg?action={action}";
                    yield return $"rw/mastership/rapid?action={action}";
                    break;
            }
        }
    }

    private static AbbTask ParseTask(RwsItem item) => new(
        item.Require("name"),
        item.Value("type") ?? string.Empty,
        item.Value("taskstate") ?? string.Empty,
        item.Value("excstate") ?? string.Empty,
        IsTrue(item.Value("active")) || string.Equals(item.Value("active"), "On", StringComparison.OrdinalIgnoreCase),
        IsTrue(item.Value("motiontask")));

    private static AbbSignal ParseSignal(RwsItem item)
    {
        var signal = new AbbSignal(
            item.Value("name") ?? item.Title ?? string.Empty,
            item.Value("type") ?? string.Empty,
            item.Value("lvalue") ?? string.Empty,
            item.Value("lstate"),
            item.Value("access-level"),
            item.Value("write-access"));
        signal.RawValues = new Dictionary<string, string>(item.Values, StringComparer.OrdinalIgnoreCase);
        return signal;
    }

    private static AbbEventLogEntry ParseEventLog(RwsItem item, int domain = 0, long? fallbackSequence = null)
    {
        var sequence = 0L;
        if (!string.IsNullOrEmpty(item.Title))
        {
            var lastSegment = item.Title.Split('/', StringSplitOptions.RemoveEmptyEntries).LastOrDefault();
            _ = long.TryParse(lastSegment, NumberStyles.Integer, CultureInfo.InvariantCulture, out sequence);
        }

        if (sequence == 0 && fallbackSequence is not null)
        {
            sequence = fallbackSequence.Value;
        }

        var raw = new Dictionary<string, string>(item.Values, StringComparer.OrdinalIgnoreCase);
        var messageType = ParseInt(item.Value("msgtype"));
        var entry = new AbbEventLogEntry(
            sequence,
            messageType,
            ParseLong(item.Value("code")),
            item.Value("tstamp") ?? string.Empty,
            item.Value("title") ?? string.Empty,
            item.Value("desc") ?? string.Empty,
            item.Value("conseqs") ?? string.Empty,
            item.Value("causes") ?? string.Empty,
            item.Value("actions") ?? string.Empty);
        entry.Timestamp = ParseTimestamp(item.Value("tstamp"));
        entry.Severity = MapSeverity(messageType);
        entry.Domain = domain;
        entry.RawValues = raw;
        entry.IsAcknowledged = IsTrue(item.Value("ack")) || IsTrue(item.Value("acknowledged"));
        return entry;
    }

    internal static EventSeverity MapSeverity(int messageType) => messageType switch
    {
        1 => EventSeverity.Error,
        2 => EventSeverity.Warning,
        3 => EventSeverity.Info,
        _ => EventSeverity.Unknown
    };

    internal static DateTimeOffset? ParseTimestamp(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        // ABB 常见格式：2024-01-31 T12:34:56.789+01:00 或 2024-01-31 12:34:56
        var normalized = text.Trim().Replace(" T", " ", StringComparison.Ordinal);
        if (DateTimeOffset.TryParse(normalized, CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var offset))
        {
            return offset;
        }

        if (DateTime.TryParse(normalized, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal,
                out var dateTime))
        {
            return new DateTimeOffset(DateTime.SpecifyKind(dateTime, DateTimeKind.Utc));
        }

        return null;
    }

    private static string NormalizeSymbolUrl(string symbol, string task) =>
        RwsPathBuilder.NormalizeSymbolUrl(symbol, task);

    private static double ToDouble(RwsItem item, params string[] keys)
    {
        foreach (var key in keys)
        {
            if (item.Value(key) is { } text)
            {
                return ParseDouble(text, key);
            }
        }

        throw new RwsException($"RWS 响应缺少数值字段 '{string.Join("/", keys)}'");
    }

    internal static double ParseDouble(string text, string field) =>
        double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value)
            ? value
            : throw new RwsException($"无法把字段 '{field}' 的值 '{text}' 解析为数字");

    private static double[] Numbers(RwsItem item, params string[] keys) =>
        keys.Select(key => ToDouble(item, key)).ToArray();

    internal static double[] ParseRapidArray(string text, string symbol)
    {
        var trimmed = text.Trim();
        if (!trimmed.StartsWith('[') || !trimmed.EndsWith(']'))
        {
            throw new RwsException($"变量 '{symbol}' 的值不是数组：{text}");
        }

        var inner = trimmed[1..^1].Trim();
        if (inner.Length == 0)
        {
            return [];
        }

        return inner.Split(',')
            .Select(part => ParseDouble(part.Trim(), symbol))
            .ToArray();
    }

    internal static JointTarget ParseJointTarget(string text, string symbol)
    {
        var match = Regex.Match(text, @"^\s*\[\s*\[([^\]]*)\]\s*,\s*\[([^\]]*)\]\s*\]\s*$");
        if (!match.Success)
        {
            throw new RwsException($"变量 '{symbol}' 的值不是 jointtarget：{text}");
        }

        return new JointTarget(ParseNumberList(match.Groups[1].Value, symbol),
            ParseNumberList(match.Groups[2].Value, symbol));
    }

    private static IReadOnlyList<JointTarget> ParseJointTargetArray(string text, string symbol)
    {
        var matches = Regex.Matches(text, @"\[\[([^\]]*)\],\[([^\]]*)\]\]");
        if (matches.Count == 0)
        {
            throw new RwsException($"变量 '{symbol}' 的值不是 jointtarget 数组：{text}");
        }

        return matches.Cast<Match>().Select(match => new JointTarget(
            ParseNumberList(match.Groups[1].Value, symbol),
            ParseNumberList(match.Groups[2].Value, symbol))).ToList();
    }

    internal static RobTarget ParseRobTarget(string text, string symbol)
    {
        var match = Regex.Match(text,
            @"^\s*\[\s*\[([^\]]*)\]\s*,\s*\[([^\]]*)\]\s*,\s*\[([^\]]*)\]\s*,\s*\[([^\]]*)\]\s*\]\s*$");
        if (!match.Success)
        {
            throw new RwsException($"变量 '{symbol}' 的值不是 robtarget：{text}");
        }

        return new RobTarget(
            ParseNumberList(match.Groups[1].Value, symbol),
            ParseNumberList(match.Groups[2].Value, symbol),
            ParseNumberList(match.Groups[3].Value, symbol),
            ParseNumberList(match.Groups[4].Value, symbol));
    }

    private static double[] ParseNumberList(string text, string symbol)
    {
        var trimmed = text.Trim();
        if (trimmed.Length == 0)
        {
            return [];
        }

        return trimmed.Split(',')
            .Select(part => ParseDouble(part.Trim(), symbol))
            .ToArray();
    }

    internal static int ParseInt(string? text) =>
        int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) ? value : 0;

    internal static long ParseLong(string? text) =>
        long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) ? value : 0;

    private static long? ParseNullableLong(string? text) =>
        long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) ? value : null;

    internal static bool IsTrue(string? text) =>
        string.Equals(text, "true", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(text, "on", StringComparison.OrdinalIgnoreCase) ||
        text == "1";

    internal static string Escape(string value) => RwsPathBuilder.Escape(value);

    internal static string EscapePath(string path) => RwsPathBuilder.EscapePath(path);

    private static (string Host, int? Port, bool? Https) NormalizeHost(RwsClientOptions options)
    {
        if (Uri.TryCreate(options.Host, UriKind.Absolute, out var uri) &&
            (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps))
        {
            return (uri.Host, uri.IsDefaultPort ? options.Port : uri.Port, uri.Scheme == Uri.UriSchemeHttps);
        }

        return (options.Host, options.Port, options.UseHttps);
    }

    private static IRwsProtocol CreateProtocol(RwsProtocolVersion version, Uri baseUri, RwsClientOptions options) =>
        version == RwsProtocolVersion.Rws1
            ? new Rws1Protocol(baseUri, options)
            : new Rws2Protocol(baseUri, options);

    private static (RwsErrorCategory Category, int? StatusCode, string Message) ClassifyConnectError(Exception ex,
        CancellationToken ct)
    {
        switch (ex)
        {
            case RwsException rws:
            {
                var category = rws.Category != RwsErrorCategory.Unknown
                    ? rws.Category
                    : RwsException.CategorizeStatus(rws.HttpStatusCode);
                return (category, rws.HttpStatusCode > 0 ? rws.HttpStatusCode : null, rws.Message);
            }
            case OperationCanceledException when !ct.IsCancellationRequested:
                return (RwsErrorCategory.Timeout, null, "连接超时");
            case AuthenticationException:
                return (RwsErrorCategory.Certificate, null, ex.Message);
            case HttpRequestException http:
            {
                if (http.InnerException is AuthenticationException ||
                    ex.Message.Contains("SSL", StringComparison.OrdinalIgnoreCase) ||
                    ex.Message.Contains("certificate", StringComparison.OrdinalIgnoreCase))
                {
                    return (RwsErrorCategory.Certificate, null, ex.Message);
                }

                if (http.InnerException is SocketException || http.HttpRequestError == HttpRequestError.ConnectionError)
                {
                    return (RwsErrorCategory.NetworkUnreachable, null, ex.Message);
                }

                return (RwsErrorCategory.NetworkUnreachable, null, ex.Message);
            }
            default:
                return (RwsErrorCategory.NetworkUnreachable, null, ex.Message);
        }
    }

    private static List<(RwsProtocolVersion Version, int Port, bool Https)> BuildCandidates(
        RwsClientOptions options, int? port, bool? https)
    {
        var candidates = new List<(RwsProtocolVersion, int, bool)>();
        switch (options.Version)
        {
            case RwsProtocolVersion.Rws2:
            {
                var useHttps = https ?? true;
                candidates.Add((RwsProtocolVersion.Rws2, port ?? (useHttps ? 443 : 80), useHttps));
                break;
            }
            case RwsProtocolVersion.Rws21:
            {
                var useHttps = https ?? true;
                candidates.Add((RwsProtocolVersion.Rws21, port ?? (useHttps ? 443 : 80), useHttps));
                break;
            }
            case RwsProtocolVersion.Rws1:
            {
                var useHttps = https ?? false;
                candidates.Add((RwsProtocolVersion.Rws1, port ?? (useHttps ? 443 : 80), useHttps));
                break;
            }
            default:
                if (https == true)
                {
                    candidates.Add((RwsProtocolVersion.Rws2, port ?? 443, true));
                    candidates.Add((RwsProtocolVersion.Rws1, port ?? 443, true));
                }
                else if (https == false)
                {
                    candidates.Add((RwsProtocolVersion.Rws1, port ?? 80, false));
                }
                else
                {
                    candidates.Add((RwsProtocolVersion.Rws2, port ?? 443, true));
                    candidates.Add((RwsProtocolVersion.Rws1, port ?? 80, false));
                    candidates.Add((RwsProtocolVersion.Rws1, port ?? 443, true));
                }

                break;
        }

        return candidates;
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 1)
        {
            return;
        }

        _protocol.RequestCompleted -= OnRequestCompleted;
        SetConnectionState(RwsConnectionState.Disconnected, "客户端已释放");
        _protocol.Dispose();
    }

    public ValueTask DisposeAsync()
    {
        Dispose();
        return ValueTask.CompletedTask;
    }
}

/// <summary>控制权租约：Dispose 时自动释放控制权，即使发生异常也能归还。</summary>
public sealed class MastershipLease : IAsyncDisposable, IDisposable
{
    private readonly RwsClient _client;
    private readonly MastershipDomain _domain;
    private int _disposed;

    internal MastershipLease(RwsClient client, MastershipDomain domain)
    {
        _client = client;
        _domain = domain;
    }

    /// <summary>租约对应的控制权域。</summary>
    public MastershipDomain Domain => _domain;

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 1)
        {
            return;
        }

        try
        {
            await _client.ReleaseMastershipAsync(_domain, CancellationToken.None).ConfigureAwait(false);
        }
        catch
        {
            // 释放阶段网络异常不覆盖业务异常
        }
    }

    public void Dispose() => DisposeAsync().AsTask().GetAwaiter().GetResult();
}
