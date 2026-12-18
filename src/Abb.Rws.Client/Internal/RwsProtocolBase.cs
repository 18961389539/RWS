using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Text;

namespace Abb.Rws.Client.Internal;

/// <summary>
/// RWS 1.0 / 2.0 统一请求管线：URL 拼接、认证头、Accept/Content-Type、超时、重试、
/// 最大响应体、错误解析、请求诊断事件。
/// </summary>
internal abstract class RwsProtocolBase : IRwsProtocol
{
    private readonly RwsCertificateValidator _certificateValidator;
    private readonly SemaphoreSlim _reconnectLock = new(1, 1);
    private int _reconnectInProgress;

    protected RwsProtocolBase(Uri baseUri, RwsClientOptions options)
    {
        BaseUri = baseUri;
        Options = options;
        _certificateValidator = new RwsCertificateValidator(options);
        _certificateValidator.CertificateChanged += info => CertificateChanged?.Invoke(info);

        Cookies = new CookieContainer();
        HttpMessageHandler inner;
        if (options.HttpMessageHandler is not null)
        {
            inner = new NonDisposingHandler(options.HttpMessageHandler);
        }
        else if (options.HttpMessageHandlerFactory is not null)
        {
            inner = new NonDisposingHandler(options.HttpMessageHandlerFactory());
        }
        else
        {
            var handler = new HttpClientHandler
            {
                CookieContainer = Cookies,
                UseCookies = true
            };

            if (options.Proxy is not null)
            {
                handler.Proxy = options.Proxy;
                handler.UseProxy = true;
            }
            else if (!string.IsNullOrEmpty(options.ProxyUrl))
            {
                handler.Proxy = new WebProxy(options.ProxyUrl, false, null, options.ProxyCredentials);
                handler.UseProxy = true;
            }

            handler.ServerCertificateCustomValidationCallback = ValidateServerCertificate;
            inner = handler;
        }

        Http = CreateHttpClient(inner, options);
        Http.BaseAddress = baseUri;
        Http.Timeout = options.EffectiveRequestTimeout;
        if (!string.IsNullOrEmpty(options.UserAgent))
        {
            Http.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", options.UserAgent);
        }
    }

    protected RwsClientOptions Options { get; }

    protected HttpClient Http { get; }

    protected abstract HttpClient CreateHttpClient(HttpMessageHandler inner, RwsClientOptions options);

    public abstract RwsProtocolVersion Version { get; }

    public Uri BaseUri { get; }

    public abstract string? ApiVersion { get; protected set; }

    public CookieContainer Cookies { get; }

    public RwsCertificateInfo? LastCertificate => _certificateValidator.LastCertificate;

    public event Action<RwsRequestInfo>? RequestCompleted;

    public event Action<RwsCertificateInfo>? CertificateChanged;

    public abstract string? CreateWebSocketAuthorization(Uri uri);

    // ── 请求准备（由子类定制） ────────────────────────────────────────────

    /// <summary>把资源路径转换为最终 URL 路径（如 RWS 1.0 追加 json=1）。</summary>
    protected virtual string PrepareResource(string resource, bool jsonResponse) => resource;

    /// <summary>为每个请求设置认证头与默认头。</summary>
    protected virtual void PrepareRequest(HttpRequestMessage request, string resource, string? accept)
    {
    }

    /// <summary>表单请求的 Content-Type。</summary>
    protected abstract string FormContentType { get; }

    /// <summary>字节上传的 Content-Type。</summary>
    protected abstract string BinaryContentType { get; }

    /// <summary>默认 Accept 头。</summary>
    protected abstract string DefaultAccept { get; }

    /// <summary>解析成功响应体。</summary>
    protected abstract RwsResult ParseBody(string body, HttpResponseMessage response, string resource);

    /// <summary>解析错误响应体中的控制器错误码和消息。</summary>
    protected abstract void ParseErrorBody(string body, out long? code, out string? message);

    // ── 公共 HTTP 操作 ────────────────────────────────────────────────────

    public Task<RwsResult> GetAsync(string resource, CancellationToken ct = default) =>
        GetAsync(resource, null, ct);

    public Task<RwsResult> GetAsync(string resource, string? accept, CancellationToken ct = default) =>
        SendJsonAsync(new RwsRequestContext
        {
            Method = "GET",
            Resource = resource,
            Accept = accept,
            Idempotent = true
        }, ct);

    public async Task<RwsOptionsResult> OptionsAsync(string resource, CancellationToken ct = default)
    {
        using var response = await SendRawAsync(new RwsRequestContext
        {
            Method = "OPTIONS",
            Resource = resource,
            Accept = DefaultAccept,
            Idempotent = true
        }, ct).ConfigureAwait(false);
        var body = await ReadBodyAsync(response, Options.MaxResponseBytes, ct).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            ThrowHttpError(response, body, resource, "OPTIONS");
        }

        var allow = new List<string>();
        if (response.Content.Headers.TryGetValues("Allow", out var contentAllow))
        {
            allow.AddRange(contentAllow);
        }
        else if (response.Headers.TryGetValues("Allow", out var headerAllow))
        {
            allow.AddRange(headerAllow);
        }

        var methods = allow
            .SelectMany(value => value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        return new RwsOptionsResult(methods, body);
    }

    public Task<RwsResult> PostAsync(string resource, IReadOnlyDictionary<string, string>? form,
        CancellationToken ct = default) =>
        SendJsonAsync(new RwsRequestContext
        {
            Method = "POST",
            Resource = resource,
            Form = form,
            Idempotent = false
        }, ct);

    public Task<RwsResult> PostRawAsync(string resource, string body, CancellationToken ct = default) =>
        SendJsonAsync(new RwsRequestContext
        {
            Method = "POST",
            Resource = resource,
            RawBody = body,
            Idempotent = false
        }, ct);

    public Task<RwsResult> PutFormAsync(string resource, IReadOnlyDictionary<string, string> form,
        CancellationToken ct = default) =>
        SendJsonAsync(new RwsRequestContext
        {
            Method = "PUT",
            Resource = resource,
            Form = form,
            Idempotent = true
        }, ct);

    public async Task<RwsFileMetadata> HeadAsync(string resource, CancellationToken ct = default)
    {
        using var response = await SendRawAsync(new RwsRequestContext
        {
            Method = "HEAD",
            Resource = resource,
            Accept = "*/*",
            Idempotent = true
        }, ct).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            throw RwsException.FromStatus(response.StatusCode,
                $"读取文件元数据失败：HTTP {(int)response.StatusCode}", null,
                resource, "HEAD", BaseUri);
        }

        return new RwsFileMetadata(
            response.Content.Headers.ContentLength,
            response.Content.Headers.ContentType?.ToString(),
            response.Content.Headers.LastModified,
            response.Headers.ETag?.Tag);
    }

    public Task<byte[]> GetBytesAsync(string resource, CancellationToken ct = default) =>
        GetBytesAsync(resource, "*/*", ct);

    public async Task<byte[]> GetBytesAsync(string resource, string? accept, CancellationToken ct = default)
    {
        var response = await SendRawAsync(new RwsRequestContext
        {
            Method = "GET",
            Resource = resource,
            Accept = accept,
            Idempotent = true
        }, ct).ConfigureAwait(false);
        using (response)
        {
            if (!response.IsSuccessStatusCode)
            {
                var errorBody = await ReadBodyAsync(response, Options.MaxResponseBytes, ct).ConfigureAwait(false);
                ThrowHttpError(response, errorBody, resource, "GET");
            }

            var max = Options.MaxResponseBytes;
            if (max > 0 && response.Content.Headers.ContentLength is { } length && length > max)
            {
                throw RwsException.Create(RwsErrorCategory.Protocol,
                    $"响应体 {length} 字节超过最大限制 {max} 字节", resource: resource, method: "GET",
                    address: BaseUri, isRetryable: false);
            }

            var bytes = await ReadBytesAsync(response, max, ct).ConfigureAwait(false);
            return bytes;
        }
    }

    public async Task PutBytesAsync(string resource, byte[] data, CancellationToken ct = default)
    {
        var response = await SendRawAsync(new RwsRequestContext
        {
            Method = "PUT",
            Resource = resource,
            Bytes = data,
            ContentType = BinaryContentType,
            ContentLength = data.Length,
            Idempotent = false
        }, ct).ConfigureAwait(false);
        using (response)
        {
            if (!response.IsSuccessStatusCode)
            {
                var errorBody = await ReadBodyAsync(response, Options.MaxResponseBytes, ct).ConfigureAwait(false);
                ThrowHttpError(response, errorBody, resource, "PUT");
            }
        }
    }

    public async Task DeleteAsync(string resource, CancellationToken ct = default)
    {
        var response = await SendRawAsync(new RwsRequestContext
        {
            Method = "DELETE",
            Resource = resource,
            Idempotent = false
        }, ct).ConfigureAwait(false);
        using (response)
        {
            if (!response.IsSuccessStatusCode)
            {
                var errorBody = await ReadBodyAsync(response, Options.MaxResponseBytes, ct).ConfigureAwait(false);
                ThrowHttpError(response, errorBody, resource, "DELETE");
            }
        }
    }

    public async Task<RwsTransferResult> DownloadToStreamAsync(string resource, Stream destination,
        RwsTransferOptions options, CancellationToken ct = default)
    {
        var resumeOffset = options.ResumeOffset;
        if (resumeOffset is null && options.AllowResume && destination.CanSeek && destination.Length > 0)
        {
            resumeOffset = destination.Length;
        }

        var range = resumeOffset is > 0 ? $"bytes={resumeOffset.Value}-" : null;
        var response = await SendRawAsync(new RwsRequestContext
        {
            Method = "GET",
            Resource = resource,
            Accept = options.Accept ?? "*/*",
            Idempotent = true,
            Range = range,
            Timeout = options.Timeout
        }, ct).ConfigureAwait(false);

        using (response)
        {
            if (response.StatusCode == HttpStatusCode.RequestedRangeNotSatisfiable && resumeOffset is > 0)
            {
                return new RwsTransferResult(resumeOffset.Value, resumeOffset.Value, true,
                    response.Headers.ETag?.Tag, null);
            }

            if (!response.IsSuccessStatusCode)
            {
                var errorBody = await ReadBodyAsync(response, Options.MaxResponseBytes, ct).ConfigureAwait(false);
                ThrowHttpError(response, errorBody, resource, "GET");
            }

            var resumed = response.StatusCode == HttpStatusCode.PartialContent && resumeOffset is > 0;
            if (resumeOffset is > 0 && !resumed && destination.CanSeek)
            {
                destination.SetLength(0);
                destination.Position = 0;
            }

            var total = response.Content.Headers.ContentRange?.Length
                        ?? response.Content.Headers.ContentLength;
            var maxBytes = options.MaxBytes > 0 ? options.MaxBytes : Options.MaxFileBytes;
            if (maxBytes > 0 && total is { } totalLength && totalLength > maxBytes)
            {
                throw RwsException.Create(RwsErrorCategory.Protocol,
                    $"文件大小 {totalLength} 字节超过限制 {maxBytes} 字节", resource: resource, method: "GET",
                    address: BaseUri, isRetryable: false);
            }

            await using var source = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            var bufferSize = Math.Max(4096, options.BufferSize > 0 ? options.BufferSize : Options.FileTransferBufferSize);
            var buffer = new byte[bufferSize];
            long transferred = 0;
            using var sha = options.ExpectedSha256 is null ? null : System.Security.Cryptography.SHA256.Create();
            int read;
            while ((read = await source.ReadAsync(buffer.AsMemory(0, buffer.Length), ct).ConfigureAwait(false)) > 0)
            {
                transferred += read;
                if (maxBytes > 0 && transferred > maxBytes)
                {
                    throw RwsException.Create(RwsErrorCategory.Protocol,
                        $"下载内容超过限制 {maxBytes} 字节", resource: resource, method: "GET",
                        address: BaseUri, isRetryable: false);
                }

                await destination.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
                sha?.TransformBlock(buffer, 0, read, null, 0);
                options.Progress?.Report(new FileTransferProgress(transferred + (resumed ? resumeOffset!.Value : 0), total));
            }

            await destination.FlushAsync(ct).ConfigureAwait(false);
            string? hash = null;
            if (sha is not null)
            {
                sha.TransformFinalBlock([], 0, 0);
                hash = Convert.ToHexString(sha.Hash!).ToLowerInvariant();
                var expected = options.ExpectedSha256!.Replace(":", string.Empty).Trim().ToLowerInvariant();
                if (!string.Equals(hash, expected, StringComparison.OrdinalIgnoreCase))
                {
                    throw RwsException.Create(RwsErrorCategory.Protocol,
                        $"文件哈希校验失败：期望 {expected}，实际 {hash}", resource: resource, method: "GET",
                        address: BaseUri, isRetryable: false);
                }
            }

            return new RwsTransferResult(transferred + (resumed ? resumeOffset!.Value : 0), total, resumed,
                response.Headers.ETag?.Tag, hash);
        }
    }

    public async Task<RwsTransferResult> UploadFromStreamAsync(string resource, Stream source,
        RwsTransferOptions options, CancellationToken ct = default)
    {
        long? length = source.CanSeek ? source.Length - source.Position : null;
        var maxBytes = options.MaxBytes > 0 ? options.MaxBytes : Options.MaxFileBytes;
        if (maxBytes > 0 && length is { } known && known > maxBytes)
        {
            throw RwsException.Create(RwsErrorCategory.Protocol,
                $"上传文件大小 {known} 字节超过限制 {maxBytes} 字节", resource: resource, method: "PUT",
                address: BaseUri, isRetryable: false);
        }

        var response = await SendRawAsync(new RwsRequestContext
        {
            Method = "PUT",
            Resource = resource,
            Stream = source,
            ContentType = BinaryContentType,
            ContentLength = length,
            Idempotent = false,
            Timeout = options.Timeout
        }, ct).ConfigureAwait(false);

        using (response)
        {
            if (!response.IsSuccessStatusCode)
            {
                var errorBody = await ReadBodyAsync(response, Options.MaxResponseBytes, ct).ConfigureAwait(false);
                ThrowHttpError(response, errorBody, resource, "PUT");
            }
        }

        return new RwsTransferResult(length ?? 0, length, false, response.Headers.ETag?.Tag, null);
    }

    // ── 核心发送与重试 ────────────────────────────────────────────────────

    private async Task<RwsResult> SendJsonAsync(RwsRequestContext context, CancellationToken ct)
    {
        var response = await SendRawAsync(context, ct).ConfigureAwait(false);
        using (response)
        {
            var body = await ReadBodyAsync(response, Options.MaxResponseBytes, ct).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                ThrowHttpError(response, body, context.Resource, context.Method);
            }

            var result = ParseBody(body, response, context.Resource);
            result.StatusCode = (int)response.StatusCode;
            result.Location = response.Headers.Location?.ToString();
            result.ETag = response.Headers.ETag?.Tag;
            result.ContentType = response.Content.Headers.ContentType?.ToString();
            result.ApiVersion = ApiVersion;
            result.Headers = CollectHeaders(response);
            if (string.IsNullOrEmpty(result.RawBody))
            {
                result.RawBody = body;
            }

            return result;
        }
    }

    private async Task<HttpResponseMessage> SendRawAsync(RwsRequestContext context, CancellationToken ct)
    {
        var attempt = 0;
        var maxAttempts = Options.EnableRetry && context.Idempotent ? Math.Max(1, Options.MaxRetries + 1) : 1;
        Exception? lastException = null;

        while (true)
        {
            attempt++;
            var stopwatch = Stopwatch.StartNew();
            try
            {
                using var request = BuildRequest(context);
                PrepareRequest(request, context.Resource, context.Accept ?? DefaultAccept);
                ApplyHeaders(request, context);

                using var timeoutCts = context.Timeout is { } timeout && timeout > TimeSpan.Zero
                    ? CancellationTokenSource.CreateLinkedTokenSource(ct)
                    : null;
                timeoutCts?.CancelAfter(context.Timeout ?? Options.EffectiveRequestTimeout);
                var effectiveCt = timeoutCts?.Token ?? ct;

                var response = await Http.SendAsync(request,
                    context.Stream is not null || context.Method == "HEAD"
                        ? HttpCompletionOption.ResponseHeadersRead
                        : HttpCompletionOption.ResponseContentRead,
                    effectiveCt).ConfigureAwait(false);

                stopwatch.Stop();
                RequestCompleted?.Invoke(new RwsRequestInfo(context.Method, context.Resource,
                    (int)response.StatusCode, stopwatch.Elapsed, response.IsSuccessStatusCode,
                    response.IsSuccessStatusCode ? null : $"HTTP {(int)response.StatusCode}",
                    response.IsSuccessStatusCode ? RwsErrorCategory.None : RwsException.CategorizeStatus((int)response.StatusCode),
                    attempt));

                if (response.IsSuccessStatusCode)
                {
                    return response;
                }

                // 5xx / 429 且允许重试：读取错误体后按需重试
                if (attempt < maxAttempts && IsTransientStatus(response.StatusCode))
                {
                    response.Dispose();
                    await DelayAsync(attempt, ct).ConfigureAwait(false);
                    continue;
                }

                return response;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                stopwatch.Stop();
                RequestCompleted?.Invoke(new RwsRequestInfo(context.Method, context.Resource, null,
                    stopwatch.Elapsed, false, "请求已取消", RwsErrorCategory.Timeout, attempt));
                throw;
            }
            catch (Exception ex) when (ex is OperationCanceledException or HttpRequestException or IOException)
            {
                stopwatch.Stop();
                var category = ClassifyException(ex, ct);
                lastException = ex;
                RequestCompleted?.Invoke(new RwsRequestInfo(context.Method, context.Resource, null,
                    stopwatch.Elapsed, false, RwsSecretRedactor.Redact(ex.Message), category, attempt, ex));

                if (category == RwsErrorCategory.NetworkUnreachable && Options.AutoReconnect &&
                    await TryRecoverConnectionAsync(ct).ConfigureAwait(false))
                {
                    if (attempt < maxAttempts || context.Idempotent)
                    {
                        if (attempt >= maxAttempts && context.Idempotent)
                        {
                            maxAttempts = attempt + 1;
                        }

                        continue;
                    }
                }

                if (attempt < maxAttempts && IsTransientCategory(category))
                {
                    await DelayAsync(attempt, ct).ConfigureAwait(false);
                    continue;
                }

                throw CreateTransportException(ex, category, context);
            }
        }
    }

    private HttpRequestMessage BuildRequest(RwsRequestContext context)
    {
        var jsonResponse = context.Method is "GET" or "POST" &&
                           context.Bytes is null && context.Stream is null;
        var resource = PrepareResource(context.Resource, jsonResponse);
        var request = new HttpRequestMessage(new HttpMethod(context.Method), resource);
        if (context.Form is not null)
        {
            var content = new FormUrlEncodedContent(context.Form);
            content.Headers.ContentType = MediaTypeHeaderValue.Parse(FormContentType);
            request.Content = content;
        }
        else if (context.RawBody is not null)
        {
            var content = new StringContent(context.RawBody, Encoding.UTF8, "application/x-www-form-urlencoded");
            content.Headers.ContentType = MediaTypeHeaderValue.Parse(FormContentType);
            request.Content = content;
        }
        else if (context.Bytes is not null)
        {
            var content = new ByteArrayContent(context.Bytes);
            content.Headers.ContentType = MediaTypeHeaderValue.Parse(context.ContentType ?? BinaryContentType);
            request.Content = content;
        }
        else if (context.Stream is not null)
        {
            var content = new StreamContent(context.Stream);
            content.Headers.ContentType = MediaTypeHeaderValue.Parse(context.ContentType ?? BinaryContentType);
            if (context.ContentLength is { } len)
            {
                content.Headers.ContentLength = len;
            }

            request.Content = content;
        }

        return request;
    }

    private void ApplyHeaders(HttpRequestMessage request, RwsRequestContext context)
    {
        var accept = context.Accept ?? DefaultAccept;
        if (!string.IsNullOrEmpty(accept))
        {
            request.Headers.TryAddWithoutValidation("Accept", accept);
        }

        if (!string.IsNullOrEmpty(context.Range))
        {
            request.Headers.TryAddWithoutValidation("Range", context.Range);
        }
    }

    protected async Task<string> ReadBodyAsync(HttpResponseMessage response, long maxBytes, CancellationToken ct)
    {
        if (maxBytes > 0 && response.Content.Headers.ContentLength is { } length && length > maxBytes)
        {
            throw RwsException.Create(RwsErrorCategory.Protocol,
                $"响应体 {length} 字节超过最大限制 {maxBytes} 字节", (int)response.StatusCode,
                resource: response.RequestMessage?.RequestUri?.PathAndQuery, method: response.RequestMessage?.Method.Method,
                address: BaseUri, isRetryable: false);
        }

        await using var stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        using var memory = new MemoryStream();
        var buffer = new byte[8192];
        int read;
        while ((read = await stream.ReadAsync(buffer.AsMemory(0, buffer.Length), ct).ConfigureAwait(false)) > 0)
        {
            if (maxBytes > 0 && memory.Length + read > maxBytes)
            {
                throw RwsException.Create(RwsErrorCategory.Protocol,
                    $"响应体超过最大限制 {maxBytes} 字节", (int)response.StatusCode,
                    resource: response.RequestMessage?.RequestUri?.PathAndQuery, method: response.RequestMessage?.Method.Method,
                    address: BaseUri, isRetryable: false);
            }

            memory.Write(buffer, 0, read);
        }

        return Encoding.UTF8.GetString(memory.ToArray());
    }

    private static async Task<byte[]> ReadBytesAsync(HttpResponseMessage response, long maxBytes, CancellationToken ct)
    {
        await using var stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        using var memory = new MemoryStream();
        var buffer = new byte[8192];
        int read;
        while ((read = await stream.ReadAsync(buffer.AsMemory(0, buffer.Length), ct).ConfigureAwait(false)) > 0)
        {
            if (maxBytes > 0 && memory.Length + read > maxBytes)
            {
                throw RwsException.Create(RwsErrorCategory.Protocol,
                    $"响应体超过最大限制 {maxBytes} 字节", (int)response.StatusCode, isRetryable: false);
            }

            memory.Write(buffer, 0, read);
        }

        return memory.ToArray();
    }

    private void ThrowHttpError(HttpResponseMessage response, string body, string resource, string method)
    {
        long? code = null;
        string? message = null;
        try
        {
            ParseErrorBody(body, out code, out message);
        }
        catch
        {
            // 保留 HTTP 状态错误
        }

        if ((int)response.StatusCode == 401)
        {
            message ??= "RWS 认证失败：用户名或密码错误";
        }
        else if ((int)response.StatusCode == 403)
        {
            message ??= "RWS 权限不足：当前用户缺少所需授权或控制权";
        }

        var exception = RwsException.FromStatus(response.StatusCode, message, code, resource, method,
            BaseUri, body);
        if (response.Headers.ETag is not null)
        {
            exception.Data["ETag"] = response.Headers.ETag.Tag;
        }

        throw exception;
    }

    private RwsException CreateTransportException(Exception ex, RwsErrorCategory category, RwsRequestContext context)
    {
        if (ex is RwsException rws)
        {
            return rws;
        }

        var message = category switch
        {
            RwsErrorCategory.Timeout => $"RWS 请求超时：{context.Method} {context.Resource}",
            RwsErrorCategory.Certificate => $"TLS 证书校验失败：{RwsSecretRedactor.Redact(ex.Message)}",
            _ => $"无法连接 ABB 控制器 {BaseUri}：{RwsSecretRedactor.Redact(ex.Message)}"
        };

        var suggested = category switch
        {
            RwsErrorCategory.Timeout => "检查网络连通性或增大 RequestTimeout / ConnectTimeout",
            RwsErrorCategory.Certificate => "检查证书指纹白名单、自定义根证书或 VerifyCertificate 设置",
            _ => "检查控制器电源、网络连接、IP 地址和端口"
        };

        var exception = RwsException.Create(category, message, 0, null, ex, context.Resource, context.Method,
            BaseUri, null, isRetryable: true, suggestedAction: suggested);
        return exception;
    }

    private static RwsErrorCategory ClassifyException(Exception ex, CancellationToken ct)
    {
        if (ex is RwsException rws)
        {
            return rws.Category;
        }

        if (ex is OperationCanceledException)
        {
            return ct.IsCancellationRequested ? RwsErrorCategory.Timeout : RwsErrorCategory.Timeout;
        }

        if (ex is AuthenticationException || ex.InnerException is AuthenticationException ||
            ex.Message.Contains("SSL", StringComparison.OrdinalIgnoreCase) ||
            ex.Message.Contains("certificate", StringComparison.OrdinalIgnoreCase))
        {
            return RwsErrorCategory.Certificate;
        }

        if (ex is SocketException || ex.InnerException is SocketException ||
            ex is HttpRequestException { HttpRequestError: HttpRequestError.ConnectionError })
        {
            return RwsErrorCategory.NetworkUnreachable;
        }

        if (ex is HttpRequestException http && http.StatusCode is { } status)
        {
            return RwsException.CategorizeStatus((int)status);
        }

        return RwsErrorCategory.NetworkUnreachable;
    }

    private static bool IsTransientStatus(HttpStatusCode statusCode) =>
        (int)statusCode is 408 or 429 or 500 or 502 or 503 or 504;

    private static bool IsTransientCategory(RwsErrorCategory category) =>
        category is RwsErrorCategory.NetworkUnreachable or RwsErrorCategory.Timeout or RwsErrorCategory.Controller;

    private async Task DelayAsync(int attempt, CancellationToken ct)
    {
        var baseDelay = Options.RetryBaseDelay > TimeSpan.Zero ? Options.RetryBaseDelay : TimeSpan.FromMilliseconds(100);
        var delay = TimeSpan.FromMilliseconds(baseDelay.TotalMilliseconds * Math.Pow(2, Math.Max(0, attempt - 1)));
        if (delay > TimeSpan.FromSeconds(10))
        {
            delay = TimeSpan.FromSeconds(10);
        }

        await Task.Delay(delay, ct).ConfigureAwait(false);
    }

    private async Task<bool> TryRecoverConnectionAsync(CancellationToken ct)
    {
        if (Interlocked.Exchange(ref _reconnectInProgress, 1) == 1)
        {
            return false;
        }

        await _reconnectLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var delay = Options.RetryBaseDelay > TimeSpan.Zero ? Options.RetryBaseDelay : TimeSpan.FromMilliseconds(200);
            await Task.Delay(delay, ct).ConfigureAwait(false);

            using var probe = new HttpRequestMessage(HttpMethod.Get, PrepareResource("rw/system", true));
            PrepareRequest(probe, "rw/system", DefaultAccept);
            probe.Headers.TryAddWithoutValidation("Accept", DefaultAccept);
            using var response = await Http.SendAsync(probe, HttpCompletionOption.ResponseHeadersRead, ct)
                .ConfigureAwait(false);
            return response.IsSuccessStatusCode || (int)response.StatusCode is 401 or 403;
        }
        catch
        {
            return false;
        }
        finally
        {
            Interlocked.Exchange(ref _reconnectInProgress, 0);
            _reconnectLock.Release();
        }
    }

    private bool ValidateServerCertificate(object sender, System.Security.Cryptography.X509Certificates.X509Certificate? certificate,
        System.Security.Cryptography.X509Certificates.X509Chain? chain, SslPolicyErrors errors)
    {
        var cert2 = certificate as System.Security.Cryptography.X509Certificates.X509Certificate2;
        if (cert2 is null && certificate is not null)
        {
            cert2 = new System.Security.Cryptography.X509Certificates.X509Certificate2(certificate);
        }

        return _certificateValidator.Validate(cert2, chain, errors);
    }

    private static IReadOnlyDictionary<string, string> CollectHeaders(HttpResponseMessage response)
    {
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var header in response.Headers)
        {
            headers[header.Key] = string.Join(", ", header.Value);
        }

        foreach (var header in response.Content.Headers)
        {
            headers[header.Key] = string.Join(", ", header.Value);
        }

        return headers;
    }

    protected static string CombineUri(Uri baseUri, string resource) =>
        baseUri.ToString().TrimEnd('/') + "/" + resource.TrimStart('/');

    public virtual void Dispose()
    {
        Http.Dispose();
        _reconnectLock.Dispose();
    }

    /// <summary>包装用户提供的 handler，Dispose 时不释放用户资源。</summary>
    private sealed class NonDisposingHandler : DelegatingHandler
    {
        public NonDisposingHandler(HttpMessageHandler inner) : base(inner)
        {
        }

        protected override void Dispose(bool disposing)
        {
            // 不释放用户提供的 handler
        }
    }
}
