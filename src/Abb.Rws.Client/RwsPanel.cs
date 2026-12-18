using System.Globalization;

namespace Abb.Rws.Client;

/// <summary>示教器面板状态快照。</summary>
public sealed record PanelStatus(
    string RawControllerState,
    ControllerState ControllerState,
    string RawOperationMode,
    ControllerOperationMode OperationMode,
    double SpeedRatio,
    string? EnableRequestState,
    string? CollisionDetectionState,
    string? OperationModeLockState,
    RwsSafetyState SafetyState,
    RwsConnectionState ConnectionState,
    IReadOnlyDictionary<string, string> RawValues);

/// <summary>面板命令的统一模型。</summary>
public sealed class PanelCommand
{
    private static readonly IReadOnlyDictionary<string, string> Empty =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

    public PanelCommand(string name, IReadOnlyDictionary<string, string>? parameters = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        Name = name;
        Parameters = parameters ?? Empty;
    }

    /// <summary>命令名称，如 motor-on / motor-off / speed-ratio / opmode / language。</summary>
    public string Name { get; }

    /// <summary>命令参数。</summary>
    public IReadOnlyDictionary<string, string> Parameters { get; }

    public string? GetParameter(string key) => Parameters.TryGetValue(key, out var value) ? value : null;

    public static PanelCommand MotorOn() => new("motor-on");

    public static PanelCommand MotorOff() => new("motor-off");

    public static PanelCommand SetSpeedRatio(double ratio) =>
        new("speed-ratio", new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["ratio"] = ratio.ToString(CultureInfo.InvariantCulture)
        });

    public static PanelCommand SetOperationMode(ControllerOperationMode mode) =>
        new("opmode", new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["mode"] = RwsEnumMapper.ToRwsValue(mode)
        });

    public static PanelCommand SetLanguage(PanelLanguage language)
    {
        var code = RwsEnumMapper.ToPanelLanguageCode(language)
                   ?? throw new ArgumentOutOfRangeException(nameof(language), language, "不支持的面板语言");
        return new PanelCommand("language", new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["code"] = code
        });
    }
}

/// <summary>面板命令执行结果：是否被接受、是否完成、是否被模式/安全限制。</summary>
public sealed record PanelCommandResult(
    bool Accepted,
    bool Completed,
    bool ModeRestricted,
    bool SafetyRestricted,
    PanelCommandState State,
    long? ControllerCode,
    string? Message,
    PanelStatus? PanelState,
    Exception? Error = null);

/// <summary>面板语言条目：枚举、RWS 语言代码、英文名、中文名。</summary>
public sealed record PanelLanguageInfo(PanelLanguage Language, string Code, string EnglishName, string ChineseName);

public sealed partial class RwsClient
{
    /// <summary>最近一次写入的面板语言（该资源无法读回）。</summary>
    public PanelLanguage? LastPanelLanguage { get; private set; }

    /// <summary>最近一次写入的面板语言代码。</summary>
    public string? LastPanelLanguageCode { get; private set; }

    /// <summary>支持的面板语言列表（中英文名称与 RWS 语言代码）。</summary>
    public static IReadOnlyList<PanelLanguageInfo> PanelLanguages { get; } =
    [
        new(PanelLanguage.English, "en", "English", "英语"),
        new(PanelLanguage.ChineseSimplified, "zh", "Chinese (Simplified)", "简体中文"),
        new(PanelLanguage.ChineseTraditional, "zh-tw", "Chinese (Traditional)", "繁体中文"),
        new(PanelLanguage.Japanese, "ja", "Japanese", "日语"),
        new(PanelLanguage.Korean, "ko", "Korean", "韩语"),
        new(PanelLanguage.German, "de", "German", "德语"),
        new(PanelLanguage.French, "fr", "French", "法语"),
        new(PanelLanguage.Spanish, "es", "Spanish", "西班牙语"),
        new(PanelLanguage.Italian, "it", "Italian", "意大利语"),
        new(PanelLanguage.Portuguese, "pt", "Portuguese", "葡萄牙语"),
        new(PanelLanguage.Russian, "ru", "Russian", "俄语")
    ];

    /// <summary>读取面板综合状态（控制器状态、模式、速度倍率、使能请求、碰撞检测、模式锁）。</summary>
    public async Task<PanelStatus> GetPanelStatusAsync(CancellationToken ct = default)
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
        }

        string? enableRequest = null;
        try
        {
            enableRequest = await GetEnableRequestStateAsync(ct).ConfigureAwait(false);
        }
        catch (RwsException)
        {
        }

        string? collision = null;
        try
        {
            collision = await GetCollisionDetectionStateAsync(ct).ConfigureAwait(false);
        }
        catch (RwsException)
        {
        }

        string? lockState = null;
        try
        {
            lockState = await GetOperationModeLockStateAsync(ct).ConfigureAwait(false);
        }
        catch (RwsException)
        {
        }

        var raw = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["ctrlstate"] = rawState,
            ["opmode"] = rawMode,
            ["speedratio"] = speed.ToString(CultureInfo.InvariantCulture),
            ["enreq"] = enableRequest ?? string.Empty,
            ["coldetstate"] = collision ?? string.Empty,
            ["lockstate"] = lockState ?? string.Empty
        };

        return new PanelStatus(
            rawState,
            RwsEnumMapper.MapControllerState(rawState),
            rawMode,
            RwsEnumMapper.MapOperationMode(rawMode),
            speed,
            enableRequest,
            collision,
            lockState,
            RwsEnumMapper.MapSafetyState(rawState),
            ConnectionState,
            raw);
    }

    /// <summary>检查面板命令是否允许执行（模式、权限、安全状态），不发送写指令。</summary>
    public async Task<PanelCommandResult> CheckPanelCommandAsync(PanelCommand command,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(command);

        var operation = command.Name switch
        {
            "motor-on" or "motor-off" or "opmode" => RwsOperationType.ControllerControl,
            "speed-ratio" => RwsOperationType.Motion,
            "language" => RwsOperationType.ConfigWrite,
            _ => (RwsOperationType?)null
        };

        if (operation is null)
        {
            return new PanelCommandResult(false, false, false, false, PanelCommandState.Rejected, null,
                $"未知面板命令：{command.Name}", await TryGetPanelStatusAsync(ct).ConfigureAwait(false));
        }

        if (!_options.IsOperationAllowed(operation.Value))
        {
            return new PanelCommandResult(false, false, false, false, PanelCommandState.Rejected, null,
                $"操作 {operation} 未授权", await TryGetPanelStatusAsync(ct).ConfigureAwait(false));
        }

        var validation = await ValidateOperationAsync(operation.Value, ct).ConfigureAwait(false);
        var status = await TryGetPanelStatusAsync(ct).ConfigureAwait(false);
        if (validation.Allowed)
        {
            return new PanelCommandResult(true, false, false, false, PanelCommandState.Accepted, null,
                "检查通过", status);
        }

        var failed = validation.FailedChecks;
        var safety = failed.Any(check => check.Name.Contains("Safety", StringComparison.OrdinalIgnoreCase));
        var mode = failed.Any(check => check.Name.Contains("Mode", StringComparison.OrdinalIgnoreCase));
        var state = safety
            ? PanelCommandState.SafetyRestricted
            : mode
                ? PanelCommandState.ModeRestricted
                : PanelCommandState.Rejected;
        var message = string.Join("；", failed.Select(check => $"{check.Name}({check.Detail})"));
        return new PanelCommandResult(false, false, mode, safety, state, null, message, status);
    }

    /// <summary>执行面板命令并返回统一结果（接受、完成、模式限制、安全限制、控制器返回码、面板状态）。</summary>
    public async Task<PanelCommandResult> ExecutePanelCommandAsync(PanelCommand command,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(command);

        var precheck = await CheckPanelCommandAsync(command, ct).ConfigureAwait(false);
        if (!precheck.Accepted)
        {
            return precheck;
        }

        try
        {
            switch (command.Name)
            {
                case "motor-on":
                    await SetControllerStateAsync(true, ct).ConfigureAwait(false);
                    break;
                case "motor-off":
                    await SetControllerStateAsync(false, ct).ConfigureAwait(false);
                    break;
                case "speed-ratio":
                {
                    var ratio = ParseDouble(command.GetParameter("ratio") ?? string.Empty, "ratio");
                    await SetSpeedRatioAsync(ratio, ct).ConfigureAwait(false);
                    break;
                }
                case "opmode":
                    await SetOperationModeAsync(command.GetParameter("mode") ?? string.Empty, ct)
                        .ConfigureAwait(false);
                    break;
                case "language":
                    await SetPanelLanguageAsync(command.GetParameter("code") ?? string.Empty, ct)
                        .ConfigureAwait(false);
                    break;
                default:
                    return new PanelCommandResult(false, false, false, false, PanelCommandState.Rejected, null,
                        $"未知面板命令：{command.Name}", await TryGetPanelStatusAsync(ct).ConfigureAwait(false));
            }

            var status = await TryGetPanelStatusAsync(ct).ConfigureAwait(false);
            RecordAudit("Panel", command.Name, BaseUri.ToString(), true);
            return new PanelCommandResult(true, true, false, false, PanelCommandState.Completed, null,
                "命令已执行", status);
        }
        catch (RwsOperationRejectedException ex)
        {
            var safety = ex.Checks.Any(check => check.Name.Contains("Safety", StringComparison.OrdinalIgnoreCase));
            var mode = ex.Checks.Any(check => check.Name.Contains("Mode", StringComparison.OrdinalIgnoreCase));
            var state = safety
                ? PanelCommandState.SafetyRestricted
                : mode
                    ? PanelCommandState.ModeRestricted
                    : PanelCommandState.Rejected;
            RecordAudit("Panel", command.Name, BaseUri.ToString(), false, ex.Message);
            return new PanelCommandResult(false, false, mode, safety, state, ex.RobotErrorCode, ex.Message,
                await TryGetPanelStatusAsync(ct).ConfigureAwait(false), ex);
        }
        catch (RwsException ex)
        {
            var message = RwsSecretRedactor.Redact(ex.Message);
            var lower = message.ToLowerInvariant();
            var safety = ex.Category == RwsErrorCategory.Safety ||
                         lower.Contains("safety", StringComparison.Ordinal) ||
                         lower.Contains("emergency", StringComparison.Ordinal) ||
                         lower.Contains("guard", StringComparison.Ordinal);
            var mode = ex.Category == RwsErrorCategory.Authorization ||
                       lower.Contains("mode", StringComparison.Ordinal) ||
                       lower.Contains("opmode", StringComparison.Ordinal);
            var state = safety
                ? PanelCommandState.SafetyRestricted
                : mode
                    ? PanelCommandState.ModeRestricted
                    : PanelCommandState.Rejected;
            RecordAudit("Panel", command.Name, BaseUri.ToString(), false, message);
            return new PanelCommandResult(true, false, mode, safety, state, ex.RobotErrorCode, message,
                await TryGetPanelStatusAsync(ct).ConfigureAwait(false), ex);
        }
    }

    private async Task<PanelStatus?> TryGetPanelStatusAsync(CancellationToken ct)
    {
        try
        {
            return await GetPanelStatusAsync(ct).ConfigureAwait(false);
        }
        catch (Exception)
        {
            return null;
        }
    }
}
