using System.Net;

namespace Abb.Rws.Client;

/// <summary>
/// RWS 调用异常基类，包含 HTTP 状态码、控制器返回码、请求上下文、原始响应及重试建议。
/// </summary>
public class RwsException : Exception
{
    public RwsException(string message, int httpStatusCode = 0, long? robotErrorCode = null,
        Exception? innerException = null)
        : base(message, innerException)
    {
        HttpStatusCode = httpStatusCode;
        RobotErrorCode = robotErrorCode;
    }

    /// <summary>HTTP 状态码，0 表示不是 HTTP 层错误。</summary>
    public int HttpStatusCode { get; internal set; }

    /// <summary>ABB 控制器错误码（响应中的 status/code）。</summary>
    public long? RobotErrorCode { get; internal set; }

    /// <summary>RWS 资源路径（如 rw/panel/ctrl-state）。</summary>
    public string? ResourcePath { get; internal set; }

    /// <summary>HTTP 方法。</summary>
    public string? HttpMethod { get; internal set; }

    /// <summary>控制器地址。</summary>
    public Uri? ControllerAddress { get; internal set; }

    /// <summary>控制器返回的原始响应体（已按最大长度截断）。</summary>
    public string? RawResponse { get; internal set; }

    /// <summary>是否可重试。</summary>
    public bool IsRetryable { get; internal set; }

    /// <summary>建议处理方式。</summary>
    public string? SuggestedAction { get; internal set; }

    /// <summary>错误分类。</summary>
    public RwsErrorCategory Category { get; internal set; } = RwsErrorCategory.Unknown;

    /// <summary>连接探测过程中的全部尝试（连接失败时填充）。</summary>
    public IReadOnlyList<RwsConnectionAttempt> Attempts { get; internal set; } = [];

    /// <summary>操作前检查项（操作被拒绝或安全检查失败时填充）。</summary>
    public IReadOnlyList<RwsOperationCheck> Checks { get; internal set; } = [];

    /// <summary>从 HTTP 状态码推断错误分类。</summary>
    public static RwsErrorCategory CategorizeStatus(int statusCode) => statusCode switch
    {
        401 => RwsErrorCategory.Authentication,
        403 => RwsErrorCategory.Authorization,
        400 or 404 or 405 or 406 or 409 or 415 or 422 => RwsErrorCategory.Unsupported,
        408 or 504 => RwsErrorCategory.Timeout,
        429 or 500 or 502 or 503 => RwsErrorCategory.Controller,
        _ => RwsErrorCategory.Unknown
    };

    /// <summary>从 HTTP 状态码创建合适的异常子类。</summary>
    internal static RwsException FromStatus(HttpStatusCode statusCode, string? message, long? robotCode,
        string? resource = null, string? method = null, Uri? address = null, string? rawBody = null)
    {
        var code = (int)statusCode;
        var category = CategorizeStatus(code);
        var isRetryable = code is 408 or 429 or 500 or 502 or 503 or 504;
        var text = message ?? code switch
        {
            401 => "RWS 认证失败：用户名或密码错误",
            403 => "RWS 权限不足：当前用户缺少所需授权",
            404 => "RWS 资源不存在或控制器不支持该接口",
            405 => "RWS 资源不支持该 HTTP 方法",
            406 => "RWS 内容协商失败：控制器不支持请求的版本或格式",
            408 => "RWS 请求超时",
            _ => $"RWS 请求失败：HTTP {code} {statusCode}"
        };

        var suggested = category switch
        {
            RwsErrorCategory.Authentication => "检查用户名、密码以及控制器 RWS 认证配置",
            RwsErrorCategory.Authorization => "检查 UAS 用户授权、控制权和远程控制权限",
            RwsErrorCategory.Timeout => "检查网络连通性，必要时增大请求超时后重试",
            RwsErrorCategory.Unsupported => "确认 RobotWare 版本是否支持该接口，或改用兼容的 RWS 版本",
            RwsErrorCategory.Controller => "读取控制器事件日志，排除报警后重试",
            _ => null
        };

        RwsException exception = category switch
        {
            RwsErrorCategory.Authentication => new RwsAuthenticationException(text, code, robotCode),
            RwsErrorCategory.Authorization => new RwsPermissionException(text, code, robotCode),
            RwsErrorCategory.Timeout => new RwsTimeoutException(text, code, robotCode),
            RwsErrorCategory.Unsupported => new RwsProtocolException(text, code, robotCode),
            _ => new RwsControllerException(text, code, robotCode)
        };
        exception.Category = category;
        exception.ResourcePath = resource;
        exception.HttpMethod = method;
        exception.ControllerAddress = address;
        exception.RawResponse = Truncate(rawBody, 4096);
        exception.IsRetryable = isRetryable;
        exception.SuggestedAction = suggested;
        return exception;
    }

    internal static string? Truncate(string? text, int max) =>
        text is null || text.Length <= max ? text : text[..max] + "…";

    public static RwsException Create(RwsErrorCategory category, string message, int httpStatusCode = 0,
        long? robotCode = null, Exception? inner = null, string? resource = null, string? method = null,
        Uri? address = null, string? rawBody = null, bool? isRetryable = null, string? suggestedAction = null)
    {
        RwsException exception = category switch
        {
            RwsErrorCategory.Authentication => new RwsAuthenticationException(message, httpStatusCode, robotCode, inner),
            RwsErrorCategory.Authorization => new RwsPermissionException(message, httpStatusCode, robotCode, inner),
            RwsErrorCategory.NetworkUnreachable => new RwsConnectionException(message, httpStatusCode, robotCode, inner),
            RwsErrorCategory.Timeout => new RwsTimeoutException(message, httpStatusCode, robotCode, inner),
            RwsErrorCategory.Certificate => new RwsConnectionException(message, httpStatusCode, robotCode, inner),
            RwsErrorCategory.Unsupported or RwsErrorCategory.Protocol =>
                new RwsProtocolException(message, httpStatusCode, robotCode, inner),
            RwsErrorCategory.Safety => new RwsSafetyException(message, httpStatusCode, robotCode, inner),
            RwsErrorCategory.OperationRejected => new RwsOperationRejectedException(message, httpStatusCode, robotCode, inner),
            _ => new RwsException(message, httpStatusCode, robotCode, inner)
        };

        exception.Category = category;
        exception.ResourcePath = resource;
        exception.HttpMethod = method;
        exception.ControllerAddress = address;
        exception.RawResponse = Truncate(rawBody, 4096);
        exception.IsRetryable = isRetryable ?? (httpStatusCode is 408 or 429 or 500 or 502 or 503 or 504);
        exception.SuggestedAction = suggestedAction;
        return exception;
    }
}

/// <summary>无法连接控制器、网络中断或证书错误。</summary>
public sealed class RwsConnectionException : RwsException
{
    public RwsConnectionException(string message, int httpStatusCode = 0, long? robotErrorCode = null,
        Exception? innerException = null) : base(message, httpStatusCode, robotErrorCode, innerException)
    {
    }

}

/// <summary>认证失败（用户名/密码错误、Digest 握手失败）。</summary>
public sealed class RwsAuthenticationException : RwsException
{
    public RwsAuthenticationException(string message, int httpStatusCode = 401, long? robotErrorCode = null,
        Exception? innerException = null) : base(message, httpStatusCode, robotErrorCode, innerException)
    {
    }
}

/// <summary>权限不足（缺少 UAS Grant、控制权或远程操作权限）。</summary>
public sealed class RwsPermissionException : RwsException
{
    public RwsPermissionException(string message, int httpStatusCode = 403, long? robotErrorCode = null,
        Exception? innerException = null) : base(message, httpStatusCode, robotErrorCode, innerException)
    {
    }
}

/// <summary>协议/内容解析或版本不兼容错误。</summary>
public sealed class RwsProtocolException : RwsException
{
    public RwsProtocolException(string message, int httpStatusCode = 0, long? robotErrorCode = null,
        Exception? innerException = null) : base(message, httpStatusCode, robotErrorCode, innerException)
    {
    }
}

/// <summary>控制器返回错误（报警、资源状态不允许等）。</summary>
public sealed class RwsControllerException : RwsException
{
    public RwsControllerException(string message, int httpStatusCode = 0, long? robotErrorCode = null,
        Exception? innerException = null) : base(message, httpStatusCode, robotErrorCode, innerException)
    {
    }
}

/// <summary>安全相关错误（安全停止、安全配置锁定等）。</summary>
public sealed class RwsSafetyException : RwsException
{
    public RwsSafetyException(string message, int httpStatusCode = 0, long? robotErrorCode = null,
        Exception? innerException = null) : base(message, httpStatusCode, robotErrorCode, innerException)
    {
    }
}

/// <summary>请求超时。</summary>
public sealed class RwsTimeoutException : RwsException
{
    public RwsTimeoutException(string message, int httpStatusCode = 0, long? robotErrorCode = null,
        Exception? innerException = null) : base(message, httpStatusCode, robotErrorCode, innerException)
    {
    }
}

/// <summary>操作被客户端拒绝（危险操作未授权、前置条件不满足）。</summary>
public sealed class RwsOperationRejectedException : RwsException
{
    public RwsOperationRejectedException(string message, int httpStatusCode = 0, long? robotErrorCode = null,
        Exception? innerException = null) : base(message, httpStatusCode, robotErrorCode, innerException)
    {
    }

    /// <summary>被拒绝的操作。</summary>
    public RwsOperationType Operation { get; internal set; }
}
