using System.Globalization;
using System.Text.Json;

namespace Abb.Rws.Client;

/// <summary>DIPC 队列状态。</summary>
public enum DipcQueueState
{
    Unknown,
    Empty,
    HasMessages,
    Full
}

/// <summary>DIPC 消息类型常量。</summary>
public static class DipcMessageTypes
{
    public const int Message = 1;
    public const int Request = 2;
    public const int Response = 3;
}

/// <summary>DIPC 消息语义类型。</summary>
public enum DipcMessageKind
{
    Unknown,
    Message,
    Request,
    Response
}

/// <summary>DIPC 队列模型。</summary>
public sealed record DipcQueue(
    string Name,
    int? Capacity,
    int? MaxMessageLength,
    int? MessageCount,
    DateTimeOffset? CreatedAt,
    DipcQueueState State,
    IReadOnlyDictionary<string, string> RawValues)
{
    public bool IsEmpty => State == DipcQueueState.Empty;

    public bool IsFull => State == DipcQueueState.Full;
}

/// <summary>DIPC 消息模型：包含消息编号、关联编号、类型、发送时间与回复队列。</summary>
public sealed record DipcMessage(
    string QueueName,
    string Data,
    int Command,
    int UserDef,
    int MessageType,
    string? MessageId = null,
    string? CorrelationId = null,
    DateTimeOffset? SentAt = null,
    string? SourceQueue = null,
    string? ReplyTo = null,
    DipcMessageKind Kind = DipcMessageKind.Message,
    string? Payload = null);

/// <summary>读取单条 DIPC 消息的结果（区分立即返回、等待超时与空队列）。</summary>
public sealed record DipcReadResult(
    bool HasMessage,
    DipcMessage? Message,
    DipcQueueState QueueState,
    string? Status,
    string? Error = null);

/// <summary>DIPC 请求/响应结果。</summary>
public sealed record DipcRequestResult(
    bool HasResponse,
    DipcMessage? Response,
    string MessageId,
    string CorrelationId,
    string? Error = null);

/// <summary>DIPC 消息信封头（编码在 dipc-data 首行 JSON 中）。</summary>
public sealed record DipcEnvelopeHeader(
    string Id,
    string? CorrelationId,
    string Kind,
    DateTimeOffset SentAt,
    string? ReplyTo,
    string? SourceQueue);

/// <summary>DIPC 信封编解码：把消息编号、关联编号、类型、发送时间、回复目标与源队列编码进消息数据。</summary>
public static class DipcEnvelopeCodec
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true
    };

    public static string Serialize(DipcEnvelopeHeader header, string payload)
    {
        ArgumentNullException.ThrowIfNull(header);
        var json = JsonSerializer.Serialize(header, JsonOptions);
        return json + "\n" + (payload ?? string.Empty);
    }

    public static (DipcEnvelopeHeader? Header, string Payload) Parse(string? data)
    {
        if (string.IsNullOrEmpty(data) || !data.StartsWith('{'))
        {
            return (null, data ?? string.Empty);
        }

        var newline = data.IndexOf('\n');
        if (newline <= 0)
        {
            return (null, data);
        }

        try
        {
            var header = JsonSerializer.Deserialize<DipcEnvelopeHeader>(data[..newline], JsonOptions);
            if (header is not null && !string.IsNullOrEmpty(header.Id))
            {
                return (header, data[(newline + 1)..]);
            }
        }
        catch (JsonException)
        {
        }

        return (null, data);
    }

    internal static DipcMessageKind ParseKind(string? kind, int messageType) =>
        (kind ?? string.Empty).Trim().ToLowerInvariant() switch
        {
            "request" => DipcMessageKind.Request,
            "response" => DipcMessageKind.Response,
            "message" => DipcMessageKind.Message,
            _ => messageType switch
            {
                DipcMessageTypes.Request => DipcMessageKind.Request,
                DipcMessageTypes.Response => DipcMessageKind.Response,
                DipcMessageTypes.Message => DipcMessageKind.Message,
                _ => DipcMessageKind.Unknown
            }
        };

    internal static string KindToString(DipcMessageKind kind) => kind switch
    {
        DipcMessageKind.Request => "request",
        DipcMessageKind.Response => "response",
        DipcMessageKind.Message => "message",
        _ => "message"
    };
}

public sealed partial class RwsClient
{
    /// <summary>读取 DIPC 队列详情（容量、最大消息长度、消息数量、创建时间、是否为空/满）。</summary>
    public async Task<DipcQueue> GetIpcQueueAsync(string queueName, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(queueName);
        var result = await _protocol.GetAsync($"rw/dipc/{Escape(queueName)}", ct).ConfigureAwait(false);
        var item = result.Items.FirstOrDefault(entry =>
                       entry.Type is "dipc-queue" or "dipc-queue-li" ||
                       entry.Value("dipc-queue-name") is not null)
                   ?? result.First();
        return ParseDipcQueue(queueName, item.Values);
    }

    /// <summary>读取所有 DIPC 队列详情。</summary>
    public async Task<IReadOnlyList<DipcQueue>> GetIpcQueuesDetailedAsync(CancellationToken ct = default)
    {
        var result = await _protocol.GetAsync("rw/dipc", ct).ConfigureAwait(false);
        return result.Items
            .Where(item => item.Type is "dipc-queue" or "dipc-queue-li" ||
                           item.Value("dipc-queue-name") is not null || item.Title is not null)
            .Select(item => ParseDipcQueue(
                item.Value("dipc-queue-name") ?? item.Value("name") ?? item.Title ?? string.Empty,
                item.Values))
            .Where(queue => queue.Name.Length > 0)
            .ToList();
    }

    /// <summary>
    /// 读取并消费队列中的消息（保留原始消息字段，同时解析信封头）。
    /// timeout 为空或 0 表示立即返回；大于 0 时在控制器端等待。
    /// </summary>
    public async Task<IReadOnlyList<DipcMessage>> ReadIpcMessagesDetailedAsync(string queueName,
        TimeSpan? timeout = null, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(queueName);
        var timeoutMs = timeout is { } t && t > TimeSpan.Zero
            ? (int)Math.Min(t.TotalMilliseconds, int.MaxValue)
            : 0;
        var messages = await ReadIpcMessagesAsync(queueName, timeoutMs, ct).ConfigureAwait(false);
        return messages.Select(message => ToDipcMessage(queueName, message.QueueName, message.Data,
            message.Command, message.UserDef, message.MessageType)).ToList();
    }

    /// <summary>
    /// 读取单条消息：区分“立即/等待后返回消息”、“队列为空”、“等待超时”和错误。
    /// 支持 CancellationToken 取消。
    /// </summary>
    public async Task<DipcReadResult> ReadIpcMessageAsync(string queueName, TimeSpan? timeout = null,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(queueName);
        try
        {
            var messages = await ReadIpcMessagesDetailedAsync(queueName, timeout, ct).ConfigureAwait(false);
            DipcQueueState state;
            try
            {
                state = (await GetIpcQueueAsync(queueName, ct).ConfigureAwait(false)).State;
            }
            catch (RwsException)
            {
                state = messages.Count > 0 ? DipcQueueState.HasMessages : DipcQueueState.Empty;
            }

            if (messages.Count == 0)
            {
                var timedOut = timeout is { } t && t > TimeSpan.Zero;
                return new DipcReadResult(false, null, state, timedOut ? "等待超时" : "队列为空");
            }

            return new DipcReadResult(true, messages[0], state, "收到消息");
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (RwsException ex)
        {
            return new DipcReadResult(false, null, DipcQueueState.Unknown, "读取失败",
                RwsSecretRedactor.Redact(ex.Message));
        }
    }

    /// <summary>发送请求消息并等待响应（带关联编号、超时与取消）。需要 RapidWrite 授权。</summary>
    public async Task<DipcRequestResult> SendIpcRequestAsync(string targetQueue, string sourceQueue,
        string data, string replyToQueue, string? correlationId = null, int command = 111, int userDef = 0,
        TimeSpan? timeout = null, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(targetQueue);
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceQueue);
        ArgumentException.ThrowIfNullOrWhiteSpace(replyToQueue);
        await EnsureOperationReadyAsync(RwsOperationType.RapidWrite, ct).ConfigureAwait(false);

        var messageId = Guid.NewGuid().ToString("N");
        var correlation = string.IsNullOrEmpty(correlationId) ? Guid.NewGuid().ToString("N") : correlationId!;
        var header = new DipcEnvelopeHeader(messageId, correlation, "request", DateTimeOffset.UtcNow,
            replyToQueue, sourceQueue);
        var encoded = DipcEnvelopeCodec.Serialize(header, data);
        await SendIpcMessageAsync(targetQueue, encoded, sourceQueue, command, userDef,
            DipcMessageTypes.Request, ct).ConfigureAwait(false);

        var effectiveTimeout = timeout is { } t && t > TimeSpan.Zero ? t : TimeSpan.FromSeconds(10);
        var deadline = DateTimeOffset.UtcNow + effectiveTimeout;
        while (DateTimeOffset.UtcNow < deadline)
        {
            ct.ThrowIfCancellationRequested();
            var remaining = deadline - DateTimeOffset.UtcNow;
            if (remaining <= TimeSpan.Zero)
            {
                break;
            }

            var read = await ReadIpcMessageAsync(replyToQueue, remaining, ct).ConfigureAwait(false);
            if (!read.HasMessage || read.Message is null)
            {
                if (!string.IsNullOrEmpty(read.Error))
                {
                    return new DipcRequestResult(false, null, messageId, correlation, read.Error);
                }

                continue;
            }

            var message = read.Message;
            if (string.Equals(message.CorrelationId, correlation, StringComparison.Ordinal) ||
                message.Kind == DipcMessageKind.Response)
            {
                return new DipcRequestResult(true, message, messageId, correlation);
            }
        }

        return new DipcRequestResult(false, null, messageId, correlation,
            $"等待响应超时（{effectiveTimeout}）");
    }

    /// <summary>发送响应消息（带关联编号与回复目标）。需要 RapidWrite 授权。</summary>
    public async Task SendIpcResponseAsync(string targetQueue, string sourceQueue, string data,
        string correlationId, string? requestMessageId = null, int command = 111, int userDef = 0,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(targetQueue);
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceQueue);
        ArgumentException.ThrowIfNullOrWhiteSpace(correlationId);
        await EnsureOperationReadyAsync(RwsOperationType.RapidWrite, ct).ConfigureAwait(false);

        var header = new DipcEnvelopeHeader(
            Guid.NewGuid().ToString("N"),
            correlationId,
            "response",
            DateTimeOffset.UtcNow,
            sourceQueue,
            sourceQueue);
        var encoded = DipcEnvelopeCodec.Serialize(header, data);
        await SendIpcMessageAsync(targetQueue, encoded, sourceQueue, command, userDef,
            DipcMessageTypes.Response, ct).ConfigureAwait(false);
    }

    private static DipcQueue ParseDipcQueue(string fallbackName, IReadOnlyDictionary<string, string> values)
    {
        var raw = new Dictionary<string, string>(values, StringComparer.OrdinalIgnoreCase);
        var name = raw.GetValueOrDefault("dipc-queue-name") ?? raw.GetValueOrDefault("name") ?? fallbackName;
        var capacity = ParseNullableInt(raw.GetValueOrDefault("dipc-queue-size") ??
                                       raw.GetValueOrDefault("queue-size") ??
                                       raw.GetValueOrDefault("capacity"));
        var maxMessage = ParseNullableInt(raw.GetValueOrDefault("dipc-max-msg-size") ??
                                          raw.GetValueOrDefault("max-msg-size") ??
                                          raw.GetValueOrDefault("max-message-length"));
        var count = ParseNullableInt(raw.GetValueOrDefault("dipc-queue-count") ??
                                     raw.GetValueOrDefault("queue-count") ??
                                     raw.GetValueOrDefault("number-of-messages") ??
                                     raw.GetValueOrDefault("message-count"));
        var created = ParseNullableTimestamp(raw.GetValueOrDefault("dipc-queue-created") ??
                                             raw.GetValueOrDefault("created-at") ??
                                             raw.GetValueOrDefault("created"));
        var stateText = raw.GetValueOrDefault("state") ?? raw.GetValueOrDefault("queue-state");
        DipcQueueState state;
        if (!string.IsNullOrEmpty(stateText))
        {
            state = stateText.Contains("full", StringComparison.OrdinalIgnoreCase)
                ? DipcQueueState.Full
                : stateText.Contains("empty", StringComparison.OrdinalIgnoreCase)
                    ? DipcQueueState.Empty
                    : DipcQueueState.HasMessages;
        }
        else if (count is { } messageCount)
        {
            state = messageCount <= 0
                ? DipcQueueState.Empty
                : capacity is { } cap && messageCount >= cap
                    ? DipcQueueState.Full
                    : DipcQueueState.HasMessages;
        }
        else
        {
            state = DipcQueueState.Unknown;
        }

        return new DipcQueue(name, capacity, maxMessage, count, created, state, raw);
    }

    private static DipcMessage ToDipcMessage(string fallbackQueue, string queueName, string data,
        string command, string userDef, string messageType)
    {
        var (header, payload) = DipcEnvelopeCodec.Parse(data);
        var commandValue = int.TryParse(command, NumberStyles.Integer, CultureInfo.InvariantCulture,
            out var cmd) ? cmd : 0;
        var userDefValue = int.TryParse(userDef, NumberStyles.Integer, CultureInfo.InvariantCulture,
            out var user) ? user : 0;
        var typeValue = int.TryParse(messageType, NumberStyles.Integer, CultureInfo.InvariantCulture,
            out var type) ? type : 0;
        var kind = DipcEnvelopeCodec.ParseKind(header?.Kind, typeValue);
        return new DipcMessage(
            string.IsNullOrEmpty(queueName) ? fallbackQueue : queueName,
            data,
            commandValue,
            userDefValue,
            typeValue,
            header?.Id,
            header?.CorrelationId,
            header?.SentAt,
            header?.SourceQueue,
            header?.ReplyTo,
            kind,
            payload);
    }

    private static DateTimeOffset? ParseNullableTimestamp(string? text) => ParseTimestamp(text);
}
