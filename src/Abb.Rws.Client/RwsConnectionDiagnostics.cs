namespace Abb.Rws.Client;

/// <summary>单次连接探测尝试的结构化结果。</summary>
public sealed record RwsConnectionAttempt(
    RwsProtocolVersion Version,
    Uri Endpoint,
    bool Success,
    int? StatusCode,
    string? Error,
    RwsErrorCategory ErrorCategory = RwsErrorCategory.None,
    TimeSpan? Duration = null)
{
    /// <summary>是否认证失败。</summary>
    public bool IsAuthenticationFailure => ErrorCategory == RwsErrorCategory.Authentication;

    /// <summary>是否网络不可达。</summary>
    public bool IsNetworkUnreachable => ErrorCategory == RwsErrorCategory.NetworkUnreachable;

    /// <summary>是否证书错误。</summary>
    public bool IsCertificateError => ErrorCategory == RwsErrorCategory.Certificate;

    /// <summary>是否控制器不支持该协议版本。</summary>
    public bool IsUnsupported => ErrorCategory == RwsErrorCategory.Unsupported;
}

/// <summary>连接结果（含诊断信息）。</summary>
public sealed record RwsConnectionResult(RwsClient Client, IReadOnlyList<RwsConnectionAttempt> Attempts);

/// <summary>连接状态变化事件参数。</summary>
public sealed class RwsConnectionChangedEventArgs : EventArgs
{
    public RwsConnectionChangedEventArgs(RwsConnectionState previous, RwsConnectionState current,
        string? reason = null, Exception? error = null)
    {
        Previous = previous;
        Current = current;
        Reason = reason;
        Error = error;
        Timestamp = DateTimeOffset.UtcNow;
    }

    public RwsConnectionState Previous { get; }

    public RwsConnectionState Current { get; }

    public string? Reason { get; }

    public Exception? Error { get; }

    public DateTimeOffset Timestamp { get; }
}

/// <summary>单次 HTTP 请求的执行信息。</summary>
public sealed record RwsRequestInfo(
    string Method,
    string Resource,
    int? StatusCode,
    TimeSpan Duration,
    bool Success,
    string? Error = null,
    RwsErrorCategory ErrorCategory = RwsErrorCategory.None,
    int Attempt = 1,
    Exception? Exception = null);

/// <summary>操作前检查项。</summary>
public sealed record RwsOperationCheck(string Name, bool Passed, string? Detail = null, bool IsWarning = false);

/// <summary>操作前检查结果。</summary>
public sealed record RwsOperationValidationResult(
    RwsOperationType Operation,
    bool Allowed,
    IReadOnlyList<RwsOperationCheck> Checks)
{
    public IReadOnlyList<RwsOperationCheck> FailedChecks =>
        Checks.Where(check => !check.Passed && !check.IsWarning).ToList();

    public static RwsOperationValidationResult From(RwsOperationType operation,
        IEnumerable<RwsOperationCheck> checks)
    {
        var list = checks.ToList();
        return new RwsOperationValidationResult(operation, list.All(c => c.Passed || c.IsWarning), list);
    }
}
