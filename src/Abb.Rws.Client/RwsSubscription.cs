using System.Net;
using System.Net.WebSockets;
using System.Text;
using System.Threading.Channels;
using Abb.Rws.Client.Internal;

namespace Abb.Rws.Client;

/// <summary>WebSocket 订阅内部连接信息。</summary>
internal sealed record SubscriptionConnection(
    string WsUrl,
    string? GroupPath,
    IReadOnlyList<RwsEvent> InitialEvents);

/// <summary>订阅队列溢出事件参数。</summary>
public sealed class SubscriptionOverflowEventArgs : EventArgs
{
    public SubscriptionOverflowEventArgs(SubscriptionOverflowMode mode, int capacity, long droppedCount,
        DateTimeOffset timestamp)
    {
        Mode = mode;
        Capacity = capacity;
        DroppedCount = droppedCount;
        Timestamp = timestamp;
    }

    public SubscriptionOverflowMode Mode { get; }

    public int Capacity { get; }

    public long DroppedCount { get; }

    public DateTimeOffset Timestamp { get; }
}

/// <summary>订阅重连事件参数。</summary>
public sealed class SubscriptionReconnectEventArgs : EventArgs
{
    public SubscriptionReconnectEventArgs(int attempt, int? maxAttempts, TimeSpan delay, string? reason,
        Exception? error, DateTimeOffset timestamp)
    {
        Attempt = attempt;
        MaxAttempts = maxAttempts;
        Delay = delay;
        Reason = reason;
        Error = error;
        Timestamp = timestamp;
    }

    public int Attempt { get; }

    public int? MaxAttempts { get; }

    public TimeSpan Delay { get; }

    public string? Reason { get; }

    public Exception? Error { get; }

    public DateTimeOffset Timestamp { get; }
}

/// <summary>
/// 活动的 RWS WebSocket 订阅。支持有界队列与溢出策略、断线重连、心跳健康状态、事件序列号与可靠释放。
/// 通过 <see cref="Events"/> 读取事件。
/// </summary>
public sealed class RwsSubscription : IAsyncDisposable
{
    private readonly IRwsProtocol _protocol;
    private readonly RwsClientOptions _options;
    private readonly Func<CancellationToken, Task<SubscriptionConnection>> _factory;
    private readonly bool _verifyCertificate;
    private readonly Channel<RwsEvent> _events;
    private readonly CancellationTokenSource _cts = new();
    private readonly Task _receiveTask;
    private readonly Task _heartbeatTask;
    private volatile ClientWebSocket? _socket;
    private volatile string? _groupPath;
    private int _disposed;
    private int _healthy = 1;
    private long _sequence;
    private int _reconnectCount;
    private long _overflowCount;
    private long _droppedCount;
    private long _lastHeartbeatTicks;
    private long _lastEventTicks;

    private RwsSubscription(IRwsProtocol protocol, RwsClientOptions options,
        Func<CancellationToken, Task<SubscriptionConnection>> factory, bool verifyCertificate,
        ClientWebSocket socket, SubscriptionConnection connection)
    {
        _protocol = protocol;
        _options = options;
        _factory = factory;
        _verifyCertificate = verifyCertificate;
        _socket = socket;
        _groupPath = connection.GroupPath;
        GroupId = int.TryParse(connection.GroupPath?.Split('/').LastOrDefault(), out var groupId) ? groupId : null;
        InitialEvents = connection.InitialEvents;
        _events = CreateChannel(options);
        _lastHeartbeatTicks = DateTimeOffset.UtcNow.Ticks;

        foreach (var initial in connection.InitialEvents)
        {
            var evt = Enrich(initial, isInitial: true, possibleLoss: false);
            if (!_events.Writer.TryWrite(evt))
            {
                ReportOverflow(dropped: true);
            }
        }

        _receiveTask = Task.Run(() => RunAsync(_cts.Token));
        _heartbeatTask = Task.Run(() => HeartbeatLoopAsync(_cts.Token));
    }

    /// <summary>订阅组编号，可用于运行时增删资源。</summary>
    public int? GroupId { get; }

    /// <summary>创建订阅时控制器返回的初始事件。</summary>
    public IReadOnlyList<RwsEvent> InitialEvents { get; }

    /// <summary>实时事件流（有界队列）。</summary>
    public ChannelReader<RwsEvent> Events => _events.Reader;

    /// <summary>WebSocket 是否仍处于打开状态。</summary>
    public bool IsConnected => _socket?.State == WebSocketState.Open;

    /// <summary>订阅是否健康：连接打开且心跳未超时。</summary>
    public bool IsHealthy => IsConnected && Volatile.Read(ref _healthy) == 1;

    /// <summary>最近一次收到事件的时间。</summary>
    public DateTimeOffset? LastEventTime =>
        Interlocked.Read(ref _lastEventTicks) is var ticks and > 0
            ? new DateTimeOffset(ticks, TimeSpan.Zero)
            : null;

    /// <summary>最近一次心跳（收到任意消息或连接成功）的时间。</summary>
    public DateTimeOffset? LastHeartbeatTime =>
        Interlocked.Read(ref _lastHeartbeatTicks) is var ticks and > 0
            ? new DateTimeOffset(ticks, TimeSpan.Zero)
            : null;

    /// <summary>已发生的重连次数。</summary>
    public int ReconnectCount => Volatile.Read(ref _reconnectCount);

    /// <summary>队列溢出事件次数。</summary>
    public long OverflowCount => Interlocked.Read(ref _overflowCount);

    /// <summary>因溢出被丢弃的事件数量。</summary>
    public long DroppedCount => Interlocked.Read(ref _droppedCount);

    /// <summary>最近分配的事件序列号。</summary>
    public long CurrentSequence => Interlocked.Read(ref _sequence);

    /// <summary>队列溢出事件。</summary>
    public event EventHandler<SubscriptionOverflowEventArgs>? Overflow;

    /// <summary>正在尝试重连事件。</summary>
    public event EventHandler<SubscriptionReconnectEventArgs>? Reconnecting;

    /// <summary>重连成功事件。</summary>
    public event EventHandler<SubscriptionReconnectEventArgs>? Reconnected;

    /// <summary>连接断开事件。</summary>
    public event EventHandler? Disconnected;

    /// <summary>收到事件时触发（包括初始事件与重连后的初始事件）。</summary>
    public event Action<RwsEvent>? EventReceived;

    internal static async Task<RwsSubscription> ConnectAsync(IRwsProtocol protocol, RwsClientOptions options,
        Func<CancellationToken, Task<SubscriptionConnection>> factory, bool verifyCertificate,
        CancellationToken ct)
    {
        var connection = await factory(ct).ConfigureAwait(false);
        ClientWebSocket socket;
        try
        {
            socket = await OpenSocketAsync(protocol, options, connection.WsUrl, verifyCertificate, ct)
                .ConfigureAwait(false);
        }
        catch
        {
            if (!string.IsNullOrEmpty(connection.GroupPath))
            {
                try
                {
                    await protocol.DeleteAsync(connection.GroupPath, CancellationToken.None).ConfigureAwait(false);
                }
                catch
                {
                    // 控制器可能已自行清理
                }
            }

            throw;
        }

        return new RwsSubscription(protocol, options, factory, verifyCertificate, socket, connection);
    }

    private static Channel<RwsEvent> CreateChannel(RwsClientOptions options)
    {
        var capacity = options.EffectiveSubscriptionCapacity;
        return Channel.CreateBounded<RwsEvent>(new BoundedChannelOptions(capacity)
        {
            SingleWriter = true,
            SingleReader = false,
            FullMode = BoundedChannelFullMode.Wait
        });
    }

    private static async Task<ClientWebSocket> OpenSocketAsync(IRwsProtocol protocol, RwsClientOptions options,
        string wsUrl, bool verifyCertificate, CancellationToken ct)
    {
        var socket = new ClientWebSocket();
        socket.Options.AddSubProtocol(protocol.Version is RwsProtocolVersion.Rws2 or RwsProtocolVersion.Rws21
            ? "rws_subscription"
            : "robapi2_subscription");
        socket.Options.KeepAliveInterval = TimeSpan.FromSeconds(30);

        var cookies = protocol.Cookies.GetAllCookies();
        var cookieHeader = string.Join("; ", cookies.Cast<Cookie>().Select(c => $"{c.Name}={c.Value}"));
        if (!string.IsNullOrEmpty(cookieHeader))
        {
            socket.Options.SetRequestHeader("Cookie", cookieHeader);
        }

        var authorization = protocol.CreateWebSocketAuthorization(new Uri(wsUrl));
        if (!string.IsNullOrEmpty(authorization))
        {
            socket.Options.SetRequestHeader("Authorization", authorization);
        }

        if (!verifyCertificate)
        {
            socket.Options.RemoteCertificateValidationCallback = static (_, _, _, _) => true;
        }

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        if (options.WebSocketTimeout > TimeSpan.Zero)
        {
            timeoutCts.CancelAfter(options.WebSocketTimeout);
        }

        try
        {
            await socket.ConnectAsync(new Uri(wsUrl), timeoutCts.Token).ConfigureAwait(false);
            return socket;
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }

    private async Task RunAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                await ReceiveOnceAsync(ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                if (!_options.AutoReconnect)
                {
                    _events.Writer.TryComplete(ex);
                    return;
                }

                Disconnected?.Invoke(this, EventArgs.Empty);
                if (!await ReconnectAsync(ex, ct).ConfigureAwait(false))
                {
                    return;
                }

                continue;
            }

            if (ct.IsCancellationRequested)
            {
                break;
            }

            if (!_options.AutoReconnect)
            {
                _events.Writer.TryComplete();
                return;
            }

            Disconnected?.Invoke(this, EventArgs.Empty);
            if (!await ReconnectAsync(null, ct).ConfigureAwait(false))
            {
                return;
            }
        }

        _events.Writer.TryComplete();
    }

    private async Task ReceiveOnceAsync(CancellationToken ct)
    {
        var socket = _socket ?? throw new WebSocketException("WebSocket 尚未连接");
        var buffer = new byte[16 * 1024];
        while (!ct.IsCancellationRequested && socket.State == WebSocketState.Open)
        {
            using var stream = new MemoryStream();
            WebSocketReceiveResult result;
            do
            {
                result = await socket.ReceiveAsync(new ArraySegment<byte>(buffer), ct).ConfigureAwait(false);
                if (result.MessageType == WebSocketMessageType.Close)
                {
                    return;
                }

                stream.Write(buffer, 0, result.Count);
            } while (!result.EndOfMessage);

            MarkHeartbeat();
            if (result.MessageType != WebSocketMessageType.Text)
            {
                continue;
            }

            var text = Encoding.UTF8.GetString(stream.ToArray());
            var parsed = RwsXhtmlParser.Parse(text);
            foreach (var item in parsed.Items)
            {
                var evt = Enrich(RwsClient.ToEvent(item), isInitial: false, possibleLoss: false);
                EventReceived?.Invoke(evt);
                await PublishAsync(evt, ct).ConfigureAwait(false);
            }
        }
    }

    private async Task<bool> ReconnectAsync(Exception? cause, CancellationToken ct)
    {
        var configured = _options.WebSocketMaxReconnectAttempts;
        var maxAttempts = configured <= 0 ? int.MaxValue : configured;
        var baseDelay = _options.WebSocketReconnectBaseDelay > TimeSpan.Zero
            ? _options.WebSocketReconnectBaseDelay
            : TimeSpan.FromSeconds(1);
        var maxDelay = _options.WebSocketReconnectMaxDelay > TimeSpan.Zero
            ? _options.WebSocketReconnectMaxDelay
            : TimeSpan.FromSeconds(30);
        var lastError = cause;

        for (var attempt = 1; attempt <= maxAttempts; attempt++)
        {
            if (ct.IsCancellationRequested)
            {
                return false;
            }

            var delay = TimeSpan.FromMilliseconds(
                Math.Min(baseDelay.TotalMilliseconds * Math.Pow(2, attempt - 1), maxDelay.TotalMilliseconds));
            Reconnecting?.Invoke(this, new SubscriptionReconnectEventArgs(attempt,
                maxAttempts == int.MaxValue ? null : maxAttempts, delay,
                RwsSecretRedactor.Redact(lastError?.Message), lastError, DateTimeOffset.UtcNow));

            try
            {
                await Task.Delay(delay, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return false;
            }

            try
            {
                var next = await _factory(ct).ConfigureAwait(false);
                var socket = await OpenSocketAsync(_protocol, _options, next.WsUrl, _verifyCertificate, ct)
                    .ConfigureAwait(false);

                var oldSocket = _socket;
                _socket = socket;
                try
                {
                    oldSocket?.Abort();
                    oldSocket?.Dispose();
                }
                catch
                {
                }

                var oldGroup = _groupPath;
                _groupPath = next.GroupPath;
                if (!string.IsNullOrEmpty(oldGroup) &&
                    !string.Equals(oldGroup, next.GroupPath, StringComparison.OrdinalIgnoreCase))
                {
                    try
                    {
                        await _protocol.DeleteAsync(oldGroup!, CancellationToken.None).ConfigureAwait(false);
                    }
                    catch
                    {
                        // 旧订阅组可能已失效
                    }
                }

                Interlocked.Increment(ref _reconnectCount);
                MarkHeartbeat();

                // 重连后重新读取当前状态（订阅初始事件），并标记可能发生过事件丢失
                foreach (var initial in next.InitialEvents)
                {
                    var resync = Enrich(initial, isInitial: true, possibleLoss: true);
                    EventReceived?.Invoke(resync);
                    await PublishAsync(resync, ct).ConfigureAwait(false);
                }

                Reconnected?.Invoke(this, new SubscriptionReconnectEventArgs(attempt,
                    maxAttempts == int.MaxValue ? null : maxAttempts, TimeSpan.Zero, null, null,
                    DateTimeOffset.UtcNow));
                return true;
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                lastError = ex;
            }
        }

        _events.Writer.TryComplete(new RwsConnectionException(
            $"WebSocket 订阅重连失败（已尝试 {(maxAttempts == int.MaxValue ? "无限" : maxAttempts.ToString())} 次）",
            0, null, lastError));
        return false;
    }

    private RwsEvent Enrich(RwsEvent evt, bool isInitial, bool possibleLoss)
    {
        evt.Sequence = Interlocked.Increment(ref _sequence);
        evt.ReceivedAt = DateTimeOffset.UtcNow;
        evt.ControllerTime = RwsClient.ParseTimestamp(evt.Value("tstamp") ?? evt.Value("timestamp"));
        evt.IsInitialEvent = isInitial;
        evt.PossibleEventLoss = possibleLoss;
        return evt;
    }

    private void MarkHeartbeat()
    {
        var now = DateTimeOffset.UtcNow;
        Interlocked.Exchange(ref _lastHeartbeatTicks, now.Ticks);
        Interlocked.Exchange(ref _lastEventTicks, now.Ticks);
        Volatile.Write(ref _healthy, 1);
    }

    private async Task PublishAsync(RwsEvent evt, CancellationToken ct)
    {
        switch (_options.SubscriptionOverflowMode)
        {
            case SubscriptionOverflowMode.Wait:
                await _events.Writer.WriteAsync(evt, ct).ConfigureAwait(false);
                break;

            case SubscriptionOverflowMode.DropNewest:
                if (!_events.Writer.TryWrite(evt))
                {
                    ReportOverflow(dropped: true);
                }

                break;

            case SubscriptionOverflowMode.DropOldest:
                if (!_events.Writer.TryWrite(evt))
                {
                    _events.Reader.TryRead(out _);
                    if (!_events.Writer.TryWrite(evt))
                    {
                        ReportOverflow(dropped: true);
                    }
                    else
                    {
                        ReportOverflow(dropped: false);
                    }
                }

                break;

            case SubscriptionOverflowMode.Disconnect:
                if (!_events.Writer.TryWrite(evt))
                {
                    ReportOverflow(dropped: false);
                    var socket = _socket;
                    try
                    {
                        socket?.Abort();
                    }
                    catch
                    {
                    }
                }

                break;
        }
    }

    private void ReportOverflow(bool dropped)
    {
        Interlocked.Increment(ref _overflowCount);
        if (dropped)
        {
            Interlocked.Increment(ref _droppedCount);
        }

        Overflow?.Invoke(this, new SubscriptionOverflowEventArgs(_options.SubscriptionOverflowMode,
            _options.EffectiveSubscriptionCapacity, DroppedCount, DateTimeOffset.UtcNow));
    }

    private async Task HeartbeatLoopAsync(CancellationToken ct)
    {
        var timeout = _options.WebSocketHeartbeatTimeout > TimeSpan.Zero
            ? _options.WebSocketHeartbeatTimeout
            : TimeSpan.FromMinutes(2);
        var interval = TimeSpan.FromMilliseconds(
            Math.Clamp(timeout.TotalMilliseconds / 4, 1000, 15000));
        while (!ct.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(interval, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }

            var last = new DateTimeOffset(Interlocked.Read(ref _lastHeartbeatTicks), TimeSpan.Zero);
            if (DateTimeOffset.UtcNow - last > timeout)
            {
                Volatile.Write(ref _healthy, 0);
            }
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 1)
        {
            return;
        }

        _cts.Cancel();
        var socket = _socket;
        if (socket is not null)
        {
            try
            {
                if (socket.State is WebSocketState.Open or WebSocketState.CloseReceived)
                {
                    var timeout = _options.WebSocketTimeout > TimeSpan.Zero
                        ? _options.WebSocketTimeout
                        : TimeSpan.FromSeconds(5);
                    using var closeCts = new CancellationTokenSource(timeout);
                    await socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, string.Empty,
                        closeCts.Token).ConfigureAwait(false);
                }
            }
            catch
            {
                // 忽略关闭阶段的网络异常
            }

            try
            {
                socket.Abort();
            }
            catch
            {
            }

            socket.Dispose();
        }

        await WaitTaskAsync(_receiveTask, TimeSpan.FromSeconds(5)).ConfigureAwait(false);
        await WaitTaskAsync(_heartbeatTask, TimeSpan.FromSeconds(2)).ConfigureAwait(false);
        _events.Writer.TryComplete();

        var group = _groupPath;
        if (!string.IsNullOrEmpty(group))
        {
            try
            {
                using var deleteCts = new CancellationTokenSource(TimeSpan.FromSeconds(3));
                await _protocol.DeleteAsync(group!, deleteCts.Token).ConfigureAwait(false);
            }
            catch
            {
                // 控制器可能已经清理订阅组
            }
        }

        _cts.Dispose();
    }

    private static async Task WaitTaskAsync(Task task, TimeSpan timeout)
    {
        try
        {
            await Task.WhenAny(task, Task.Delay(timeout)).ConfigureAwait(false);
        }
        catch
        {
            // 任务内部已处理异常
        }
    }
}
