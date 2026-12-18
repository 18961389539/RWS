using Abb.Rws.Client;

// IO 描述符读取与变化监控示例。默认只读；--watch 持续订阅信号变化。
var host = args.FirstOrDefault(arg => !arg.StartsWith("--")) ??
           Environment.GetEnvironmentVariable("RWS_VC_HOST") ?? "192.168.4.10";
var watch = args.Contains("--watch", StringComparer.OrdinalIgnoreCase);
var signalNames = args.Where(arg => !arg.StartsWith("--") && !arg.Equals(host, StringComparison.OrdinalIgnoreCase))
    .ToArray();
if (signalNames.Length == 0)
{
    signalNames = ["di1", "do1"];
}

var options = new RwsClientOptions
{
    Host = host,
    Username = Environment.GetEnvironmentVariable("RWS_VC_USER") ?? "Default User",
    Password = Environment.GetEnvironmentVariable("RWS_VC_PASSWORD") ?? "robotics",
    OperationMode = RwsOperationMode.ReadOnly
};
using var client = await RwsClient.ConnectAsync(options);

var addresses = signalNames.Select(name => new SignalAddress(name)).ToList();
foreach (var address in addresses)
{
    try
    {
        var descriptor = await client.GetSignalDescriptorAsync(address);
        Console.WriteLine($"{descriptor.Name} 类型={descriptor.Kind} 方向={descriptor.Direction} " +
                          $"值={descriptor.Value} 可写={descriptor.CanWrite} 安全={descriptor.IsSafetySignal}");
    }
    catch (RwsException ex)
    {
        Console.WriteLine($"{address.Key}: 读取失败 {ex.Message}");
    }
}

if (!watch)
{
    return;
}

using var cts = new CancellationTokenSource();
Console.CancelKeyPress += (_, eventArgs) =>
{
    eventArgs.Cancel = true;
    cts.Cancel();
};

await using var monitor = await client.MonitorSignalsAsync(addresses, new SignalMonitorOptions
{
    Debounce = TimeSpan.FromMilliseconds(100),
    DetectEdges = true,
    ResyncOnReconnect = true
}, cts.Token);
Console.WriteLine("开始监控信号变化（Ctrl+C 退出）...");
try
{
    await foreach (var change in monitor.ReadAllAsync(cts.Token))
    {
        Console.WriteLine($"[{change.Timestamp:O}] #{change.Sequence} {change.SignalName}: " +
                          $"{change.OldValue} -> {change.NewValue} ({change.Edge})" +
                          (change.IsResync ? " [重连重同步]" : string.Empty));
    }
}
catch (OperationCanceledException)
{
    // 正常退出
}
