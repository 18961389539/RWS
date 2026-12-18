using Abb.Rws.Client;

// 只读连接示例：协议探测、连接诊断、强类型状态与设备树。
var host = args.Length > 0 ? args[0] : Environment.GetEnvironmentVariable("RWS_VC_HOST") ?? "192.168.4.10";
var options = new RwsClientOptions
{
    Host = host,
    Username = Environment.GetEnvironmentVariable("RWS_VC_USER") ?? "Default User",
    Password = Environment.GetEnvironmentVariable("RWS_VC_PASSWORD") ?? "robotics",
    OperationMode = RwsOperationMode.ReadOnly
};

var diagnostics = await RwsClient.ConnectWithDiagnosticsAsync(options);
using var client = diagnostics.Client;

Console.WriteLine($"协议 {client.Version}，内容版本 {client.ApiVersion}");
foreach (var attempt in diagnostics.Attempts)
{
    Console.WriteLine($"  尝试 {attempt.Version} {attempt.Endpoint}: {(attempt.Success ? "成功" : attempt.Error)}");
}

var status = await client.GetControllerStatusAsync();
Console.WriteLine($"状态={status.ControllerState}({status.RawControllerState}) 模式={status.OperationMode}({status.RawOperationMode}) " +
                  $"安全={status.SafetyState} 运行={status.RapidRunState} 速度={status.SpeedRatio}%");

var system = await client.GetSystemInfoAsync();
Console.WriteLine($"控制器={system.Name} RobotWare={system.RobotWareVersion}");

var tree = await client.GetDeviceTreeAsync(maxDepth: 2);
Console.WriteLine($"设备树节点数={tree.TotalNodes}");
foreach (var root in tree.Roots)
{
    Console.WriteLine($"  - {root.Name} ({root.Path}) 能力={root.Capabilities}");
}
