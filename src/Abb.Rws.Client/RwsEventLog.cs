using System.Runtime.CompilerServices;
using System.Threading.Channels;

namespace Abb.Rws.Client;

/// <summary>事件日志查询条件。</summary>
public sealed class EventLogQuery
{
    /// <summary>日志域编号，默认 0。</summary>
    public int Domain { get; set; }

    /// <summary>每页条数，默认 50。</summary>
    public int PageSize { get; set; } = 50;

    /// <summary>起始页码（1 基），默认 1。</summary>
    public int StartPage { get; set; } = 1;

    /// <summary>排序方式：fifo 或 lifo（lifo 需要 RWS 2.1）。</summary>
    public string Order { get; set; } = "fifo";

    /// <summary>语言，默认 en。</summary>
    public string Language { get; set; } = "en";

    /// <summary>起始时间（含）。</summary>
    public DateTimeOffset? From { get; set; }

    /// <summary>结束时间（含）。</summary>
    public DateTimeOffset? To { get; set; }

    /// <summary>严重等级。</summary>
    public EventSeverity? Severity { get; set; }

    /// <summary>错误代码。</summary>
    public long? Code { get; set; }

    /// <summary>任务名称（在原始字段、标题和描述中匹配）。</summary>
    public string? TaskName { get; set; }

    /// <summary>关键字（在标题、描述、后果、原因、处理方式与原始字段中匹配）。</summary>
    public string? Keyword { get; set; }

    /// <summary>只返回最新 N 条（过滤后）。</summary>
    public int? LatestCount { get; set; }
}

/// <summary>实时报警/状态监控事件类型。</summary>
public enum RwsMonitorEventKind
{
    Unknown = 0,
    EventLog,
    AlarmRaised,
    AlarmCleared,
    MotorStateChanged,
    SafetyStateChanged,
    ProgramStopped
}

/// <summary>实时监控事件。</summary>
public sealed record RwsMonitorEvent(
    RwsMonitorEventKind Kind,
    DateTimeOffset Timestamp,
    string? Title,
    string? Description,
    long? Code,
    EventSeverity Severity,
    int? Domain,
    string? RawType,
    IReadOnlyDictionary<string, string> Values,
    bool IsInitialEvent = false,
    bool PossibleEventLoss = false);

/// <summary>实时报警监控选项。</summary>
public sealed class EventLogMonitorOptions
{
    /// <summary>事件日志域，默认 0。</summary>
    public int Domain { get; set; }

    /// <summary>是否订阅事件日志。</summary>
    public bool IncludeEventLog { get; set; } = true;

    /// <summary>是否监控电机状态变化。</summary>
    public bool IncludeMotorState { get; set; } = true;

    /// <summary>是否监控安全状态变化。</summary>
    public bool IncludeSafetyState { get; set; } = true;

    /// <summary>是否监控程序停止原因。</summary>
    public bool IncludeProgramState { get; set; } = true;
}

public sealed partial class RwsClient
{
    /// <summary>
    /// 游标分页读取事件日志：自动读取下一页，返回 IAsyncEnumerable，避免上层处理页码。
    /// </summary>
    public async IAsyncEnumerable<AbbEventLogEntry> ReadEventLogAsync(int domain = 0, int pageSize = 50,
        string order = "fifo", string lang = "en",
        [EnumeratorCancellation] CancellationToken ct = default)
    {
        if (pageSize < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(pageSize), "每页条数必须大于 0");
        }

        var page = 1;
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            var entries = await GetEventLogAsync(domain, pageSize, page, order, lang, ct).ConfigureAwait(false);
            if (entries.Count == 0)
            {
                yield break;
            }

            foreach (var entry in entries)
            {
                yield return entry;
            }

            if (entries.Count < pageSize)
            {
                yield break;
            }

            page++;
        }
    }

    /// <summary>
    /// 按条件查询事件日志：支持时间范围、严重等级、错误代码、日志域、任务名称、关键字、语言和最新 N 条。
    /// </summary>
    public async Task<IReadOnlyList<AbbEventLogEntry>> QueryEventLogAsync(EventLogQuery query,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        var pageSize = Math.Clamp(query.PageSize, 1, 1000);
        var order = query.Order.Equals("lifo", StringComparison.OrdinalIgnoreCase) ? "lifo" : "fifo";
        var page = Math.Max(1, query.StartPage);
        var matched = new List<AbbEventLogEntry>();
        const int maxPages = 2000;

        for (var fetched = 0; fetched < maxPages; fetched++)
        {
            ct.ThrowIfCancellationRequested();
            var entries = await GetEventLogAsync(query.Domain, pageSize, page, order, query.Language, ct)
                .ConfigureAwait(false);
            if (entries.Count == 0)
            {
                break;
            }

            foreach (var entry in entries)
            {
                if (MatchesEventLogFilter(entry, query))
                {
                    matched.Add(entry);
                    if (order == "lifo" && query.LatestCount is { } latestLifo && matched.Count >= latestLifo)
                    {
                        return matched;
                    }
                }
            }

            if (entries.Count < pageSize)
            {
                break;
            }

            page++;
        }

        if (query.LatestCount is { } latest)
        {
            return matched.Count <= latest ? matched : matched.Skip(matched.Count - latest).ToList();
        }

        return matched;
    }

    internal static bool MatchesEventLogFilter(AbbEventLogEntry entry, EventLogQuery query)
    {
        if (query.Domain != 0 && entry.Domain != 0 && entry.Domain != query.Domain)
        {
            return false;
        }

        if (query.Severity is { } severity && entry.Severity != severity)
        {
            return false;
        }

        if (query.Code is { } code && entry.Code != code)
        {
            return false;
        }

        if (query.From is { } from && (entry.Timestamp is null || entry.Timestamp < from))
        {
            return false;
        }

        if (query.To is { } to && (entry.Timestamp is null || entry.Timestamp > to))
        {
            return false;
        }

        if (!string.IsNullOrEmpty(query.TaskName))
        {
            var taskMatch =
                entry.RawValues.Any(pair =>
                    pair.Key.Contains("task", StringComparison.OrdinalIgnoreCase) &&
                    pair.Value.Contains(query.TaskName, StringComparison.OrdinalIgnoreCase)) ||
                Contains(entry.Title, query.TaskName) ||
                Contains(entry.Description, query.TaskName);
            if (!taskMatch)
            {
                return false;
            }
        }

        if (!string.IsNullOrEmpty(query.Keyword))
        {
            var keyword = query.Keyword;
            var matched = Contains(entry.Title, keyword) ||
                          Contains(entry.Description, keyword) ||
                          Contains(entry.Consequences, keyword) ||
                          Contains(entry.Causes, keyword) ||
                          Contains(entry.Actions, keyword) ||
                          entry.RawValues.Values.Any(value => Contains(value, keyword));
            if (!matched)
            {
                return false;
            }
        }

        return true;
    }

    private static bool Contains(string? text, string value) =>
        !string.IsNullOrEmpty(text) && text.Contains(value, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// 订阅实时报警与状态变化：新报警、报警恢复、电机状态变化、安全状态变化、程序停止原因。
    /// </summary>
    public async Task<EventLogMonitor> SubscribeEventLogAsync(EventLogMonitorOptions? options = null,
        CancellationToken ct = default)
    {
        options ??= new EventLogMonitorOptions();
        var resources = new List<RwsSubscriptionResource>();
        if (options.IncludeEventLog)
        {
            resources.Add(new RwsSubscriptionResource($"/rw/elog/{options.Domain}", 0));
        }

        if (options.IncludeMotorState || options.IncludeSafetyState)
        {
            resources.Add(new RwsSubscriptionResource(
                IsRws2Family ? "/rw/panel/ctrl-state" : "/rw/panel/ctrlstate", 1));
        }

        if (options.IncludeProgramState)
        {
            resources.Add(new RwsSubscriptionResource("/rw/rapid/execution", 2));
        }

        if (resources.Count == 0)
        {
            throw new ArgumentException("至少需要启用一项监控内容", nameof(options));
        }

        var subscription = await SubscribeAsync(resources, ct).ConfigureAwait(false);
        return new EventLogMonitor(subscription, options);
    }
}

/// <summary>
/// 实时报警/状态监控器。通过 <see cref="Events"/> 或 <see cref="ReadAllAsync"/> 读取解析后的事件。
/// </summary>
public sealed class EventLogMonitor : IAsyncDisposable
{
    private readonly RwsSubscription _subscription;
    private readonly Channel<RwsMonitorEvent> _events =
        Channel.CreateUnbounded<RwsMonitorEvent>(new UnboundedChannelOptions { SingleWriter = true });
    private readonly CancellationTokenSource _cts = new();
    private readonly Task _pump;
    private int _disposed;
    private string? _lastControllerState;
    private string? _lastExecutionState;

    internal EventLogMonitor(RwsSubscription subscription, EventLogMonitorOptions options)
    {
        _subscription = subscription;
        Options = options;
        _pump = Task.Run(() => PumpAsync(_cts.Token));
    }

    public EventLogMonitorOptions Options { get; }

    /// <summary>解析后的实时事件流。</summary>
    public ChannelReader<RwsMonitorEvent> Events => _events.Reader;

    /// <summary>最近一条事件时间。</summary>
    public DateTimeOffset? LastEventTime { get; private set; }

    /// <summary>已接收事件总数。</summary>
    public long EventCount { get; private set; }

    /// <summary>异步读取所有事件。</summary>
    public IAsyncEnumerable<RwsMonitorEvent> ReadAllAsync(CancellationToken ct = default) =>
        _events.Reader.ReadAllAsync(ct);

    private async Task PumpAsync(CancellationToken ct)
    {
        try
        {
            var initial = true;
            await foreach (var raw in _subscription.Events.ReadAllAsync(ct).ConfigureAwait(false))
            {
                var mapped = Map(raw, initial);
                foreach (var item in mapped)
                {
                    LastEventTime = item.Timestamp;
                    EventCount++;
                    await _events.Writer.WriteAsync(item, ct).ConfigureAwait(false);
                }

                if (initial && _subscription.InitialEvents.Count == 0)
                {
                    initial = false;
                }
                else if (initial && raw == _subscription.InitialEvents[^1])
                {
                    initial = false;
                }
            }

            _events.Writer.TryComplete();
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

    private IEnumerable<RwsMonitorEvent> Map(RwsEvent raw, bool isInitial)
    {
        var values = raw.Values;
        var now = DateTimeOffset.UtcNow;
        var rawType = raw.Type ?? string.Empty;

        if (rawType.Contains("elog", StringComparison.OrdinalIgnoreCase) ||
            values.ContainsKey("msgtype") || values.ContainsKey("tstamp"))
        {
            var messageType = RwsClient.ParseInt(raw.Value("msgtype"));
            var code = RwsClient.ParseLong(raw.Value("code"));
            var severity = RwsEnumMapper.MapEventSeverity(messageType);
            var title = raw.Value("title") ?? raw.Title;
            var description = raw.Value("desc");
            var cleared = messageType == 3 && code == 0 ||
                          ContainsWord(title, "cleared") || ContainsWord(title, "reset") ||
                          ContainsWord(description, "cleared") || ContainsWord(description, "恢复");
            yield return new RwsMonitorEvent(
                cleared ? RwsMonitorEventKind.AlarmCleared : RwsMonitorEventKind.AlarmRaised,
                RwsClient.ParseTimestamp(raw.Value("tstamp")) ?? now,
                title,
                description,
                code,
                severity,
                Options.Domain,
                rawType,
                values,
                isInitial);
        }

        if (values.TryGetValue("ctrlstate", out var controllerState))
        {
            if (!string.Equals(controllerState, _lastControllerState, StringComparison.OrdinalIgnoreCase))
            {
                _lastControllerState = controllerState;
                yield return new RwsMonitorEvent(
                    RwsMonitorEventKind.MotorStateChanged,
                    now,
                    controllerState,
                    $"控制器状态变化：{controllerState}",
                    null,
                    EventSeverity.Info,
                    null,
                    rawType,
                    values,
                    isInitial);

                var safety = RwsEnumMapper.MapSafetyState(controllerState);
                if (Options.IncludeSafetyState && safety != RwsSafetyState.Normal)
                {
                    yield return new RwsMonitorEvent(
                        RwsMonitorEventKind.SafetyStateChanged,
                        now,
                        safety.ToString(),
                        $"安全状态：{safety}（{controllerState}）",
                        null,
                        EventSeverity.Warning,
                        null,
                        rawType,
                        values,
                        isInitial);
                }
            }
        }

        if (values.TryGetValue("ctrlexecstate", out var executionState))
        {
            if (!string.Equals(executionState, _lastExecutionState, StringComparison.OrdinalIgnoreCase))
            {
                _lastExecutionState = executionState;
                if (Options.IncludeProgramState &&
                    executionState.Equals("stopped", StringComparison.OrdinalIgnoreCase))
                {
                    yield return new RwsMonitorEvent(
                        RwsMonitorEventKind.ProgramStopped,
                        now,
                        "stopped",
                        $"程序停止，cycle={raw.Value("cycle") ?? string.Empty}",
                        null,
                        EventSeverity.Info,
                        null,
                        rawType,
                        values,
                        isInitial);
                }
            }
        }
    }

    private static bool ContainsWord(string? text, string word) =>
        !string.IsNullOrEmpty(text) && text.Contains(word, StringComparison.OrdinalIgnoreCase);

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 1)
        {
            return;
        }

        _cts.Cancel();
        try
        {
            await _pump.ConfigureAwait(false);
        }
        catch
        {
            // 接收循环内部已处理异常
        }

        await _subscription.DisposeAsync().ConfigureAwait(false);
        _cts.Dispose();
    }
}
