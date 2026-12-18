using System.Globalization;
using System.Runtime.CompilerServices;
using System.Threading.Channels;
using Abb.Rws.Client.Internal;

namespace Abb.Rws.Client;

/// <summary>IO 信号地址。</summary>
public sealed record SignalAddress(string Signal, string Network = "Local", string Device = "DRV_1")
{
    public string Key => $"{Network}/{Device}/{Signal}";

    public static SignalAddress Create(string signal, string network = "Local", string device = "DRV_1") =>
        new(signal, network, device);
}

/// <summary>统一 IO 信号描述符：方向、类型、工程单位、访问权限、安全属性与仿真状态。</summary>
public sealed record AbbSignalDescriptor(
    SignalAddress Address,
    string Name,
    AbbSignalKind Kind,
    SignalDirection Direction,
    string Value,
    double? NumericValue,
    string? EngineeringUnit,
    string? Network,
    string? Device,
    string? AddressText,
    bool CanWrite,
    bool IsSafetySignal,
    bool IsSimulated,
    double? Minimum,
    double? Maximum,
    IReadOnlyDictionary<string, string> RawValues);

/// <summary>信号写入请求。</summary>
public sealed record SignalWriteRequest(SignalAddress Address, string Value)
{
    public static SignalWriteRequest Digital(string signal, bool value, string network = "Local",
        string device = "DRV_1") =>
        new(new SignalAddress(signal, network, device), value ? "1" : "0");

    public static SignalWriteRequest Analog(string signal, double value, string network = "Local",
        string device = "DRV_1") =>
        new(new SignalAddress(signal, network, device), value.ToString("G", CultureInfo.InvariantCulture));

    public static SignalWriteRequest Group(string signal, int value, string network = "Local",
        string device = "DRV_1") =>
        new(new SignalAddress(signal, network, device), value.ToString(CultureInfo.InvariantCulture));
}

/// <summary>批量读取单个信号的结果。</summary>
public sealed record SignalReadResult(SignalAddress Address, bool Success, AbbSignal? Signal, string? Error);

/// <summary>批量写入单个信号的结果。</summary>
public sealed record SignalWriteResult(SignalAddress Address, bool Success, string? Value, string? Error);

/// <summary>信号变化边沿。</summary>
public enum SignalEdge
{
    None,
    Rising,
    Falling
}

/// <summary>信号变化事件。</summary>
public sealed record SignalChangeEvent(
    SignalAddress Address,
    string SignalName,
    string OldValue,
    string NewValue,
    DateTimeOffset Timestamp,
    SignalEdge Edge,
    bool IsResync = false,
    bool PossibleEventLoss = false,
    long Sequence = 0);

/// <summary>信号变化监控选项。</summary>
public sealed class SignalMonitorOptions
{
    /// <summary>去抖时间（0 表示不去抖）。</summary>
    public TimeSpan Debounce { get; set; } = TimeSpan.Zero;

    /// <summary>是否计算上升沿/下降沿。</summary>
    public bool DetectEdges { get; set; } = true;

    /// <summary>重连后是否重新读取当前值并补发同步事件。</summary>
    public bool ResyncOnReconnect { get; set; } = true;
}

/// <summary>IO 信号变化监控器：去抖、边沿检测、时间戳与重连后重新同步。</summary>
public sealed class SignalMonitor : IAsyncDisposable
{
    private readonly RwsClient _client;
    private readonly IReadOnlyList<SignalAddress> _addresses;
    private readonly SignalMonitorOptions _options;
    private readonly RwsSubscription _subscription;
    private readonly Channel<SignalChangeEvent> _events =
        Channel.CreateUnbounded<SignalChangeEvent>(new UnboundedChannelOptions { SingleWriter = false });
    private readonly CancellationTokenSource _cts = new();
    private readonly Task _pump;
    private readonly Dictionary<string, string> _lastValues = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, CancellationTokenSource> _pendingDebounce = new(StringComparer.OrdinalIgnoreCase);
    private readonly SemaphoreSlim _stateLock = new(1, 1);
    private long _sequence;
    private int _disposed;

    internal SignalMonitor(RwsClient client, IReadOnlyList<SignalAddress> addresses, SignalMonitorOptions options,
        RwsSubscription subscription)
    {
        _client = client;
        _addresses = addresses;
        _options = options;
        _subscription = subscription;
        _subscription.Reconnected += OnReconnected;
        _pump = Task.Run(() => PumpAsync(_cts.Token));
    }

    /// <summary>信号变化事件流。</summary>
    public ChannelReader<SignalChangeEvent> Events => _events.Reader;

    /// <summary>最近一次事件时间。</summary>
    public DateTimeOffset? LastEventTime { get; private set; }

    /// <summary>已产生的事件数量。</summary>
    public long EventCount { get; private set; }

    /// <summary>异步读取所有变化事件。</summary>
    public IAsyncEnumerable<SignalChangeEvent> ReadAllAsync(CancellationToken ct = default) =>
        _events.Reader.ReadAllAsync(ct);

    /// <summary>重新读取全部信号当前值，对变化项发出 IsResync 事件。</summary>
    public async Task ResyncAsync(CancellationToken ct = default)
    {
        var results = await _client.ReadSignalsAsync(_addresses, ct).ConfigureAwait(false);
        await _stateLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            foreach (var result in results)
            {
                if (!result.Success || result.Signal is null)
                {
                    continue;
                }

                var key = result.Address.Key;
                var newValue = result.Signal.LValue;
                _lastValues.TryGetValue(key, out var oldValue);
                _lastValues[key] = newValue;
                if (oldValue is not null && oldValue != newValue)
                {
                    Emit(new SignalChangeEvent(result.Address, result.Signal.Name, oldValue, newValue,
                        DateTimeOffset.UtcNow, ComputeEdge(oldValue, newValue), IsResync: true,
                        PossibleEventLoss: true, Sequence: Interlocked.Increment(ref _sequence)));
                }
            }
        }
        finally
        {
            _stateLock.Release();
        }
    }

    private void OnReconnected(object? sender, SubscriptionReconnectEventArgs e)
    {
        if (_options.ResyncOnReconnect)
        {
            _ = Task.Run(async () =>
            {
                try
                {
                    await ResyncAsync(_cts.Token).ConfigureAwait(false);
                }
                catch
                {
                    // 重新同步失败不中断监控
                }
            });
        }
    }

    private async Task PumpAsync(CancellationToken ct)
    {
        try
        {
            // 初始化当前值，避免把首次订阅的初始事件误判为变化
            var initial = await _client.ReadSignalsAsync(_addresses, ct).ConfigureAwait(false);
            foreach (var result in initial)
            {
                if (result.Success && result.Signal is not null)
                {
                    _lastValues[result.Address.Key] = result.Signal.LValue;
                }
            }

            await foreach (var raw in _subscription.Events.ReadAllAsync(ct).ConfigureAwait(false))
            {
                if (raw.IsInitialEvent)
                {
                    continue;
                }

                var newValue = raw.Value("lvalue") ?? raw.Value("value") ?? raw.Value("state");
                if (newValue is null)
                {
                    continue;
                }

                var name = raw.Value("name") ?? raw.Title ?? string.Empty;
                var address = MatchAddress(name, raw);
                if (address is null)
                {
                    continue;
                }

                var key = address.Key;
                string? oldValue;
                await _stateLock.WaitAsync(ct).ConfigureAwait(false);
                try
                {
                    _lastValues.TryGetValue(key, out oldValue);
                    if (oldValue == newValue)
                    {
                        continue;
                    }

                    _lastValues[key] = newValue;
                }
                finally
                {
                    _stateLock.Release();
                }

                var change = new SignalChangeEvent(
                    address,
                    string.IsNullOrEmpty(name) ? address.Signal : name,
                    oldValue ?? string.Empty,
                    newValue,
                    DateTimeOffset.UtcNow,
                    ComputeEdge(oldValue, newValue),
                    IsResync: false,
                    PossibleEventLoss: raw.PossibleEventLoss,
                    Sequence: Interlocked.Increment(ref _sequence));
                ScheduleEmit(change, ct);
            }
        }
        catch (OperationCanceledException)
        {
            _events.Writer.TryComplete();
        }
        catch (Exception ex)
        {
            _events.Writer.TryComplete(ex);
        }
    }

    private SignalAddress? MatchAddress(string name, RwsEvent raw)
    {
        if (!string.IsNullOrEmpty(name))
        {
            var byName = _addresses.FirstOrDefault(address =>
                address.Signal.Equals(name, StringComparison.OrdinalIgnoreCase));
            if (byName is not null)
            {
                return byName;
            }
        }

        var href = raw.Href ?? string.Empty;
        return _addresses.FirstOrDefault(address =>
            href.Contains(address.Signal, StringComparison.OrdinalIgnoreCase));
    }

    private void ScheduleEmit(SignalChangeEvent change, CancellationToken ct)
    {
        if (_options.Debounce <= TimeSpan.Zero)
        {
            Emit(change);
            return;
        }

        var key = change.Address.Key;
        CancellationTokenSource cts;
        lock (_pendingDebounce)
        {
            if (_pendingDebounce.TryGetValue(key, out var existing))
            {
                existing.Cancel();
                existing.Dispose();
            }

            cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            _pendingDebounce[key] = cts;
        }

        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(_options.Debounce, cts.Token).ConfigureAwait(false);
                lock (_pendingDebounce)
                {
                    if (_pendingDebounce.TryGetValue(key, out var current) && current == cts)
                    {
                        _pendingDebounce.Remove(key);
                        Emit(change);
                    }
                }
            }
            catch (OperationCanceledException)
            {
            }
            finally
            {
                cts.Dispose();
            }
        }, CancellationToken.None);
    }

    private void Emit(SignalChangeEvent change)
    {
        LastEventTime = change.Timestamp;
        EventCount++;
        _events.Writer.TryWrite(change);
    }

    private SignalEdge ComputeEdge(string? oldValue, string newValue)
    {
        if (!_options.DetectEdges)
        {
            return SignalEdge.None;
        }

        var oldBool = TryParseBool(oldValue);
        var newBool = TryParseBool(newValue);
        if (oldBool is null || newBool is null)
        {
            return SignalEdge.None;
        }

        if (!oldBool.Value && newBool.Value)
        {
            return SignalEdge.Rising;
        }

        return oldBool.Value && !newBool.Value ? SignalEdge.Falling : SignalEdge.None;
    }

    private static bool? TryParseBool(string? text) =>
        text?.Trim().ToLowerInvariant() switch
        {
            "1" or "true" or "on" or "high" => true,
            "0" or "false" or "off" or "low" => false,
            _ => null
        };

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 1)
        {
            return;
        }

        _cts.Cancel();
        _subscription.Reconnected -= OnReconnected;
        lock (_pendingDebounce)
        {
            foreach (var cts in _pendingDebounce.Values)
            {
                cts.Cancel();
                cts.Dispose();
            }

            _pendingDebounce.Clear();
        }

        try
        {
            await _pump.ConfigureAwait(false);
        }
        catch
        {
        }

        await _subscription.DisposeAsync().ConfigureAwait(false);
        _events.Writer.TryComplete();
        _stateLock.Dispose();
        _cts.Dispose();
    }
}

public sealed partial class RwsClient
{
    /// <summary>读取信号统一描述符（值 + 配置推导出的方向/类型/单位/写权限/安全属性/仿真状态）。</summary>
    public async Task<AbbSignalDescriptor> GetSignalDescriptorAsync(SignalAddress address,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(address);
        var signal = await GetSignalAsync(address.Signal, address.Network, address.Device, ct).ConfigureAwait(false);
        IReadOnlyDictionary<string, string> config = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            config = await GetSignalConfigAsync(address.Signal, address.Network, address.Device, ct)
                .ConfigureAwait(false);
        }
        catch (RwsException)
        {
            // 配置资源不可用时退回到信号本身字段
        }

        var raw = new Dictionary<string, string>(signal.RawValues, StringComparer.OrdinalIgnoreCase);
        foreach (var pair in config)
        {
            raw[pair.Key] = pair.Value;
        }

        var typeText = config.GetValueOrDefault("type") ?? config.GetValueOrDefault("signaltype") ?? signal.Type;
        var directionText = config.GetValueOrDefault("type") ?? config.GetValueOrDefault("attribute") ??
                            signal.Type;
        var kind = RwsEnumMapper.MapSignalKind(typeText, signal.LValue);
        var direction = RwsEnumMapper.MapSignalDirection(directionText);

        double? numeric = double.TryParse(signal.LValue, NumberStyles.Float, CultureInfo.InvariantCulture,
            out var parsed) ? parsed : null;
        var writeAccess = config.GetValueOrDefault("writeaccess") ?? config.GetValueOrDefault("access") ??
                          config.GetValueOrDefault("rwaccess") ?? signal.WriteAccess;
        bool canWrite;
        if (!string.IsNullOrEmpty(writeAccess))
        {
            var lower = writeAccess.ToLowerInvariant();
            canWrite = lower.Contains("write", StringComparison.Ordinal) ||
                       lower.Contains("rw", StringComparison.Ordinal) ||
                       lower == "true" || lower == "1";
        }
        else
        {
            canWrite = direction == SignalDirection.Output;
        }

        var safetyText = string.Join(' ', new[]
        {
            config.GetValueOrDefault("safety") ?? string.Empty,
            config.GetValueOrDefault("category") ?? string.Empty,
            config.GetValueOrDefault("signalcategory") ?? string.Empty,
            address.Signal
        });
        var isSafety = safetyText.Contains("safety", StringComparison.OrdinalIgnoreCase) ||
                       address.Signal.StartsWith("SAFE", StringComparison.OrdinalIgnoreCase) ||
                       address.Signal.StartsWith("ES_", StringComparison.OrdinalIgnoreCase) ||
                       address.Signal.StartsWith("GS_", StringComparison.OrdinalIgnoreCase) ||
                       address.Signal.StartsWith("AS_", StringComparison.OrdinalIgnoreCase);

        var lstate = config.GetValueOrDefault("lstate") ?? signal.LState ?? string.Empty;
        var isSimulated = lstate.Contains("simulat", StringComparison.OrdinalIgnoreCase) ||
                          config.GetValueOrDefault("simulated")?.Equals("true", StringComparison.OrdinalIgnoreCase) == true;

        var unit = config.GetValueOrDefault("unit") ?? config.GetValueOrDefault("engunit") ?? signal.RawValues.GetValueOrDefault("unit");
        var addressText = config.GetValueOrDefault("address") ?? config.GetValueOrDefault("addr") ??
                          config.GetValueOrDefault("signaladdress") ?? config.GetValueOrDefault("device-address");
        var minimum = TryParseDouble(config.GetValueOrDefault("min") ?? config.GetValueOrDefault("minval") ??
                                     config.GetValueOrDefault("minimum") ?? config.GetValueOrDefault("lowerlimit"));
        var maximum = TryParseDouble(config.GetValueOrDefault("max") ?? config.GetValueOrDefault("maxval") ??
                                     config.GetValueOrDefault("maximum") ?? config.GetValueOrDefault("upperlimit"));

        return new AbbSignalDescriptor(
            address,
            string.IsNullOrEmpty(signal.Name) ? address.Signal : signal.Name,
            kind,
            direction,
            signal.LValue,
            numeric,
            unit,
            address.Network,
            address.Device,
            addressText,
            canWrite,
            isSafety,
            isSimulated,
            minimum,
            maximum,
            raw);
    }

    /// <summary>按地址读取信号统一描述符。</summary>
    public Task<AbbSignalDescriptor> GetSignalDescriptorAsync(string signal, string network = "Local",
        string device = "DRV_1", CancellationToken ct = default) =>
        GetSignalDescriptorAsync(new SignalAddress(signal, network, device), ct);

    /// <summary>泛型读取信号值（bool / int / uint / long / double / string）。</summary>
    public async Task<T> GetSignalValueAsync<T>(SignalAddress address, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(address);
        var signal = await GetSignalAsync(address.Signal, address.Network, address.Device, ct).ConfigureAwait(false);
        return ConvertSignalValue<T>(signal.LValue, address.Signal);
    }

    /// <summary>泛型读取信号值。</summary>
    public Task<T> GetSignalValueAsync<T>(string signal, string network = "Local", string device = "DRV_1",
        CancellationToken ct = default) =>
        GetSignalValueAsync<T>(new SignalAddress(signal, network, device), ct);

    /// <summary>
    /// 泛型写入信号值。写入前检查：操作授权、控制器状态、Edit 控制权、信号存在、写权限、
    /// 安全信号保护、数值范围。
    /// </summary>
    public async Task SetSignalValueAsync<T>(SignalAddress address, T value, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(address);
        var raw = FormatSignalValue(value);
        await WriteSignalValueCoreAsync(address, raw, validateOperation: true, ct).ConfigureAwait(false);
    }

    /// <summary>泛型写入信号值。</summary>
    public Task SetSignalValueAsync<T>(string signal, T value, string network = "Local",
        string device = "DRV_1", CancellationToken ct = default) =>
        SetSignalValueAsync(new SignalAddress(signal, network, device), value, ct);

    /// <summary>批量读取信号；单个信号失败不会中断其他信号。</summary>
    public async Task<IReadOnlyList<SignalReadResult>> ReadSignalsAsync(IEnumerable<SignalAddress> addresses,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(addresses);
        var results = new List<SignalReadResult>();
        foreach (var address in addresses)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                var signal = await GetSignalAsync(address.Signal, address.Network, address.Device, ct)
                    .ConfigureAwait(false);
                results.Add(new SignalReadResult(address, true, signal, null));
            }
            catch (Exception ex)
            {
                results.Add(new SignalReadResult(address, false, null, RwsSecretRedactor.Redact(ex.Message)));
            }
        }

        return results;
    }

    /// <summary>批量写入信号：执行一次操作前检查，逐项返回结果。</summary>
    public async Task<IReadOnlyList<SignalWriteResult>> WriteSignalsAsync(
        IEnumerable<SignalWriteRequest> requests, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(requests);
        await EnsureOperationReadyAsync(RwsOperationType.IoWrite, ct).ConfigureAwait(false);
        var results = new List<SignalWriteResult>();
        foreach (var request in requests)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                await WriteSignalValueCoreAsync(request.Address, request.Value, validateOperation: false, ct)
                    .ConfigureAwait(false);
                results.Add(new SignalWriteResult(request.Address, true, request.Value, null));
            }
            catch (Exception ex)
            {
                results.Add(new SignalWriteResult(request.Address, false, request.Value,
                    RwsSecretRedactor.Redact(ex.Message)));
            }
        }

        return results;
    }

    /// <summary>
    /// 监控一组 IO 信号变化：基于 WebSocket 订阅，支持去抖、边沿检测、时间戳与重连后重新同步。
    /// </summary>
    public async Task<SignalMonitor> MonitorSignalsAsync(IEnumerable<SignalAddress> addresses,
        SignalMonitorOptions? options = null, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(addresses);
        options ??= new SignalMonitorOptions();
        var list = addresses.Distinct().ToList();
        if (list.Count == 0)
        {
            throw new ArgumentException("至少需要一个信号地址", nameof(addresses));
        }

        var resources = list
            .Select((address, index) => RwsSubscriptionResource.Signal(address.Signal, address.Network,
                address.Device, index % 3))
            .ToList();
        var subscription = await SubscribeAsync(resources, ct).ConfigureAwait(false);
        return new SignalMonitor(this, list, options, subscription);
    }

    private async Task WriteSignalValueCoreAsync(SignalAddress address, string rawValue, bool validateOperation,
        CancellationToken ct)
    {
        if (validateOperation)
        {
            await EnsureOperationReadyAsync(RwsOperationType.IoWrite, ct).ConfigureAwait(false);
        }

        var descriptor = await GetSignalDescriptorAsync(address, ct).ConfigureAwait(false);
        if (descriptor.IsSafetySignal)
        {
            throw RejectSignal($"信号 {address.Signal} 属于安全信号，禁止通过普通 IO 接口直接写入");
        }

        if (!descriptor.CanWrite)
        {
            throw RejectSignal($"信号 {address.Signal} 不可写（方向 {descriptor.Direction}）");
        }

        if (double.TryParse(rawValue, NumberStyles.Float, CultureInfo.InvariantCulture, out var numeric))
        {
            if (descriptor.Minimum is { } min && numeric < min)
            {
                throw RejectSignal($"信号 {address.Signal} 值 {numeric} 小于下限 {min}");
            }

            if (descriptor.Maximum is { } max && numeric > max)
            {
                throw RejectSignal($"信号 {address.Signal} 值 {numeric} 大于上限 {max}");
            }
        }

        var signalPath = RwsPathBuilder.SignalPath(address.Network, address.Device, address.Signal);
        var resource = IsRws2Family
            ? $"rw/iosystem/signals/{signalPath}/set-value"
            : $"rw/iosystem/signals/{signalPath}?action=set";
        var form = new Dictionary<string, string> { ["lvalue"] = rawValue };
        if (descriptor.Kind == AbbSignalKind.Analog)
        {
            form["mode"] = "value";
        }

        await _protocol.PostAsync(resource, form, ct).ConfigureAwait(false);
        RecordAudit("Io", "SetSignal", address.Key, true, rawValue);
    }

    private RwsOperationRejectedException RejectSignal(string message)
    {
        var check = new RwsOperationCheck("SignalWrite", false, message);
        var exception = new RwsOperationRejectedException(message)
        {
            Operation = RwsOperationType.IoWrite,
            Category = RwsErrorCategory.OperationRejected,
            IsRetryable = false,
            ControllerAddress = BaseUri
        };
        exception.Checks = [check];
        return exception;
    }

    private static string FormatSignalValue<T>(T value)
    {
        return value switch
        {
            bool b => b ? "1" : "0",
            string s => s,
            double d => d.ToString("G", CultureInfo.InvariantCulture),
            float f => f.ToString("G", CultureInfo.InvariantCulture),
            decimal m => m.ToString(CultureInfo.InvariantCulture),
            int i => i.ToString(CultureInfo.InvariantCulture),
            long l => l.ToString(CultureInfo.InvariantCulture),
            uint ui => ui.ToString(CultureInfo.InvariantCulture),
            short sh => sh.ToString(CultureInfo.InvariantCulture),
            byte by => by.ToString(CultureInfo.InvariantCulture),
            null => throw new ArgumentNullException(nameof(value), "信号值不能为 null"),
            _ => throw new NotSupportedException($"不支持的信号值类型：{typeof(T).Name}")
        };
    }

    private static T ConvertSignalValue<T>(string raw, string signalName)
    {
        var target = typeof(T);
        var text = raw.Trim();
        if (target == typeof(string))
        {
            return (T)(object)raw;
        }

        if (target == typeof(bool))
        {
            var parsed = text.ToLowerInvariant() switch
            {
                "1" or "true" or "on" or "high" => true,
                "0" or "false" or "off" or "low" => false,
                _ => throw new FormatException($"信号 {signalName} 的值 '{raw}' 无法转换为 bool")
            };
            return (T)(object)parsed;
        }

        if (target == typeof(int))
        {
            return (T)(object)int.Parse(text, CultureInfo.InvariantCulture);
        }

        if (target == typeof(uint))
        {
            return (T)(object)uint.Parse(text, CultureInfo.InvariantCulture);
        }

        if (target == typeof(long))
        {
            return (T)(object)long.Parse(text, CultureInfo.InvariantCulture);
        }

        if (target == typeof(double))
        {
            return (T)(object)double.Parse(text, CultureInfo.InvariantCulture);
        }

        if (target == typeof(float))
        {
            return (T)(object)float.Parse(text, CultureInfo.InvariantCulture);
        }

        if (target == typeof(decimal))
        {
            return (T)(object)decimal.Parse(text, CultureInfo.InvariantCulture);
        }

        throw new NotSupportedException($"不支持的信号值类型：{target.Name}");
    }

    private static double? TryParseDouble(string? text) =>
        double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) ? value : null;
}
