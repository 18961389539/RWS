using System.Text.RegularExpressions;

namespace Abb.Rws.Client;

/// <summary>轻量日志接口，避免强依赖具体日志框架。</summary>
public interface IRwsLogger
{
    void Log(RwsLogLevel level, string message, Exception? exception = null);
}

/// <summary>日志级别。</summary>
public enum RwsLogLevel
{
    Trace,
    Debug,
    Information,
    Warning,
    Error
}

/// <summary>空日志实现。</summary>
public sealed class NullRwsLogger : IRwsLogger
{
    public static NullRwsLogger Instance { get; } = new();

    private NullRwsLogger()
    {
    }

    public void Log(RwsLogLevel level, string message, Exception? exception = null)
    {
    }
}

/// <summary>把日志委托给 Action 的简单实现。</summary>
public sealed class DelegateRwsLogger : IRwsLogger
{
    private readonly Action<RwsLogLevel, string, Exception?> _sink;

    public DelegateRwsLogger(Action<RwsLogLevel, string, Exception?> sink)
    {
        _sink = sink ?? throw new ArgumentNullException(nameof(sink));
    }

    public void Log(RwsLogLevel level, string message, Exception? exception = null) => _sink(level, message, exception);
}

/// <summary>负责对密码、Authorization、Cookie 等敏感信息脱敏。</summary>
public static partial class RwsSecretRedactor
{
    private static readonly string[] SensitiveKeys =
    [
        "password", "old-password", "new-password", "pwd", "authorization", "cookie", "set-cookie",
        "token", "secret", "pin", "passwd"
    ];

    [GeneratedRegex(@"(?i)(authorization\s*[:=]\s*)((?:basic|digest|bearer)\s+)?[^\s,;]+")]
    private static partial Regex AuthorizationRegex();

    [GeneratedRegex(@"(?i)\b(password|old-password|new-password|pwd|passwd|pin|token|secret)\b(\s*[=:]\s*)([^&\s,;]+)")]
    private static partial Regex KeyValueRegex();

    [GeneratedRegex(@"(?i)(basic|digest)\s+[A-Za-z0-9+/=]{8,}")]
    private static partial Regex SchemeTokenRegex();

    /// <summary>脱敏文本中的认证信息、密码和 Cookie。</summary>
    public static string Redact(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return string.Empty;
        }

        var result = AuthorizationRegex().Replace(text, "$1***");
        result = KeyValueRegex().Replace(result, "$1$2***");
        result = SchemeTokenRegex().Replace(result, "$1 ***");
        return result;
    }

    /// <summary>脱敏表单字段：密码类字段值替换为 ***。</summary>
    public static IReadOnlyDictionary<string, string> RedactForm(IReadOnlyDictionary<string, string>? form)
    {
        if (form is null)
        {
            return new Dictionary<string, string>();
        }

        return form.ToDictionary(
            pair => pair.Key,
            pair => IsSensitiveKey(pair.Key) ? "***" : pair.Value,
            StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>判断字段名是否为敏感字段。</summary>
    public static bool IsSensitiveKey(string key) =>
        SensitiveKeys.Any(sensitive => key.Contains(sensitive, StringComparison.OrdinalIgnoreCase));
}

/// <summary>自动脱敏的日志包装器。</summary>
public sealed class RedactingRwsLogger : IRwsLogger
{
    private readonly IRwsLogger _inner;

    public RedactingRwsLogger(IRwsLogger inner)
    {
        _inner = inner ?? throw new ArgumentNullException(nameof(inner));
    }

    public void Log(RwsLogLevel level, string message, Exception? exception = null) =>
        _inner.Log(level, RwsSecretRedactor.Redact(message), exception);
}

/// <summary>审计日志条目。</summary>
public sealed record RwsAuditEntry(
    DateTimeOffset Timestamp,
    string Category,
    string Action,
    string? Target,
    bool Success,
    string? Detail = null,
    string? User = null);
