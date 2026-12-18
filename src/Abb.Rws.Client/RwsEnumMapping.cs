namespace Abb.Rws.Client;

/// <summary>
/// 把控制器返回的原始字符串映射为强类型枚举。原始字符串始终保留在模型里，映射不抛异常。
/// </summary>
public static class RwsEnumMapper
{
    public static ControllerOperationMode MapOperationMode(string? raw) =>
        raw?.Trim().ToUpperInvariant() switch
        {
            "AUTO" => ControllerOperationMode.Auto,
            "MANR" or "MANUAL" or "MAN" => ControllerOperationMode.Manual,
            "MANF" or "MANFULL" or "MANUALFULLSPEED" or "MANUAL FULL SPEED" => ControllerOperationMode.ManualFullSpeed,
            _ => ControllerOperationMode.Unknown
        };

    public static string ToRwsValue(ControllerOperationMode mode) => mode switch
    {
        ControllerOperationMode.Auto => "AUTO",
        ControllerOperationMode.Manual => "MANR",
        ControllerOperationMode.ManualFullSpeed => "MANF",
        _ => throw new ArgumentOutOfRangeException(nameof(mode), mode, "未知的操作模式")
    };

    public static ControllerState MapControllerState(string? rawState, string? rawExecution = null)
    {
        var state = (rawState ?? string.Empty).Trim().ToLowerInvariant().Replace(" ", string.Empty).Replace("-", string.Empty);
        var exec = (rawExecution ?? string.Empty).Trim().ToLowerInvariant();
        return state switch
        {
            "motoron" => exec is "running" ? ControllerState.Running : ControllerState.MotorOn,
            "motoroff" => ControllerState.MotorOff,
            "guardstop" => ControllerState.GuardStop,
            "emergencystop" or "estop" => ControllerState.EmergencyStop,
            "fault" or "error" or "init" or "initialization" => ControllerState.Fault,
            "running" => ControllerState.Running,
            "stopped" => ControllerState.Stopped,
            "connected" => ControllerState.Connected,
            "connecting" => ControllerState.Connecting,
            "disconnected" => ControllerState.Disconnected,
            _ => ControllerState.Unknown
        };
    }

    public static RwsSafetyState MapSafetyState(string? rawState, string? rawExecution = null)
    {
        var state = (rawState ?? string.Empty).Trim().ToLowerInvariant().Replace(" ", string.Empty).Replace("-", string.Empty);
        var exec = (rawExecution ?? string.Empty).Trim().ToLowerInvariant();
        return state switch
        {
            "guardstop" => RwsSafetyState.GuardStop,
            "emergencystop" or "estop" => RwsSafetyState.EmergencyStop,
            "protectivestop" or "protective" => RwsSafetyState.ProtectiveStop,
            "safestop" => RwsSafetyState.SafeStop,
            "fault" or "error" => RwsSafetyState.Fault,
            _ when exec is "stopped" && state is "motoroff" or "motoron" => RwsSafetyState.Normal,
            _ when state is "motoron" or "motoroff" or "running" or "stopped" => RwsSafetyState.Normal,
            _ => RwsSafetyState.Unknown
        };
    }

    public static RapidRunState MapRapidRunState(string? rawExecution)
    {
        var exec = (rawExecution ?? string.Empty).Trim().ToLowerInvariant();
        return exec switch
        {
            "running" or "started" or "executing" => RapidRunState.Running,
            "stopped" or "stop" or "ready" => RapidRunState.Stopped,
            "paused" or "hold" or "held" => RapidRunState.Paused,
            "stopping" or "stopreq" => RapidRunState.Stopping,
            _ => RapidRunState.Unknown
        };
    }

    public static BackupState MapBackupState(string? raw)
    {
        var text = (raw ?? string.Empty).Trim().ToLowerInvariant();
        if (text.Length == 0)
        {
            return BackupState.Unknown;
        }

        if (text.Contains("in progress", StringComparison.Ordinal) || text.Contains("inprogress", StringComparison.Ordinal) ||
            text.Contains("backup in progress", StringComparison.Ordinal))
        {
            return BackupState.InProgress;
        }

        if (text.Contains("restor", StringComparison.Ordinal))
        {
            return BackupState.Restoring;
        }

        if (text.Contains("restart", StringComparison.Ordinal))
        {
            return BackupState.Restarting;
        }

        if (text.Contains("fail", StringComparison.Ordinal) || text.Contains("error", StringComparison.Ordinal))
        {
            return BackupState.Failed;
        }

        if (text.Contains("ready", StringComparison.Ordinal))
        {
            return text.Contains("complete", StringComparison.Ordinal) || text.Contains("backup ready", StringComparison.Ordinal)
                ? BackupState.Completed
                : BackupState.Ready;
        }

        if (text.Contains("complete", StringComparison.Ordinal) || text.Contains("done", StringComparison.Ordinal))
        {
            return BackupState.Completed;
        }

        return BackupState.Unknown;
    }

    public static EventSeverity MapEventSeverity(int messageType) => messageType switch
    {
        1 => EventSeverity.Error,
        2 => EventSeverity.Warning,
        3 => EventSeverity.Info,
        _ => EventSeverity.Unknown
    };

    public static AbbSignalKind MapSignalKind(string? type, string? value = null)
    {
        var text = (type ?? string.Empty).Trim().ToLowerInvariant();
        if (text is "dion" or "doff" or "digital" or "di" or "do" || text.StartsWith("d", StringComparison.Ordinal) && text.Contains("igital"))
        {
            return AbbSignalKind.Digital;
        }

        if (text.Contains("analog") || text.StartsWith("ai", StringComparison.Ordinal) || text.StartsWith("ao", StringComparison.Ordinal))
        {
            return AbbSignalKind.Analog;
        }

        if (text.Contains("group") || text.StartsWith("gi", StringComparison.Ordinal) || text.StartsWith("go", StringComparison.Ordinal))
        {
            return AbbSignalKind.Group;
        }

        if (text.Contains("string"))
        {
            return AbbSignalKind.String;
        }

        if (!string.IsNullOrEmpty(value) &&
            double.TryParse(value, System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture, out _))
        {
            return AbbSignalKind.Digital;
        }

        return AbbSignalKind.Unknown;
    }

    public static SignalDirection MapSignalDirection(string? type)
    {
        var text = (type ?? string.Empty).Trim().ToLowerInvariant();
        if (text is "gi" or "go" or "group" or "gi_sig" or "go_sig")
        {
            return text.StartsWith("go", StringComparison.Ordinal) ? SignalDirection.Output : SignalDirection.Input;
        }

        if (text.StartsWith("do", StringComparison.Ordinal) || text.Contains("output", StringComparison.Ordinal))
        {
            return SignalDirection.Output;
        }

        if (text.StartsWith("di", StringComparison.Ordinal) || text.StartsWith("ai", StringComparison.Ordinal) ||
            text.StartsWith("gi", StringComparison.Ordinal) || text.Contains("input", StringComparison.Ordinal))
        {
            return SignalDirection.Input;
        }

        if (text.StartsWith("ao", StringComparison.Ordinal))
        {
            return SignalDirection.Output;
        }

        return SignalDirection.Unknown;
    }

    public static string? ToPanelLanguageCode(PanelLanguage language) => language switch
    {
        PanelLanguage.English => "en",
        PanelLanguage.ChineseSimplified => "zh",
        PanelLanguage.ChineseTraditional => "zh-tw",
        PanelLanguage.Japanese => "ja",
        PanelLanguage.Korean => "ko",
        PanelLanguage.German => "de",
        PanelLanguage.French => "fr",
        PanelLanguage.Spanish => "es",
        PanelLanguage.Italian => "it",
        PanelLanguage.Portuguese => "pt",
        PanelLanguage.Russian => "ru",
        _ => null
    };

    public static PanelLanguage FromPanelLanguageCode(string? code) =>
        (code ?? string.Empty).Trim().ToLowerInvariant() switch
        {
            "en" or "english" => PanelLanguage.English,
            "zh" or "cn" or "zh-cn" or "chinese" or "chinese-simplified" => PanelLanguage.ChineseSimplified,
            "zh-tw" or "zh-hk" or "chinese-traditional" => PanelLanguage.ChineseTraditional,
            "ja" or "japanese" => PanelLanguage.Japanese,
            "ko" or "korean" => PanelLanguage.Korean,
            "de" or "german" => PanelLanguage.German,
            "fr" or "french" => PanelLanguage.French,
            "es" or "spanish" => PanelLanguage.Spanish,
            "it" or "italian" => PanelLanguage.Italian,
            "pt" or "portuguese" => PanelLanguage.Portuguese,
            "ru" or "russian" => PanelLanguage.Russian,
            _ => PanelLanguage.Unknown
        };
}
