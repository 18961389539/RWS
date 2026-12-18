# 示例项目

示例位于 `samples/`，均引用核心库并默认以只读方式运行；任何写操作都需要显式命令行确认。

| 示例 | 说明 | 运行 |
| --- | --- | --- |
| `BasicConnect` | 连接诊断、强类型状态、系统信息、设备树 | `dotnet run --project samples/BasicConnect -- 192.168.4.10` |
| `RapidUpload` | 本地 RAPID 解析、操作前检查、事务式上传（需 `--confirm`） | `dotnet run --project samples/RapidUpload -- 192.168.4.10 [file.mod] --confirm` |
| `IoMonitor` | 信号描述符读取与 WebSocket 变化监控（`--watch`） | `dotnet run --project samples/IoMonitor -- 192.168.4.10 di1 do1 --watch` |
| `CfgDiff` | CFG 模式、差异预览与事务式应用（`--apply --confirm`） | `dotnet run --project samples/CfgDiff -- 192.168.4.10 --domain=SYS --type=CABINET` |
| `AdminSafety` | 高权限客户端 Scope 校验、安全状态读取与审计 | `dotnet run --project samples/AdminSafety -- 192.168.4.10` |

## 环境变量

所有示例都支持以下环境变量，避免把凭据写入命令行：

- `RWS_VC_HOST`
- `RWS_VC_USER`
- `RWS_VC_PASSWORD`

## 最小示例：默认只读

```csharp
using Abb.Rws.Client;

using var client = await RwsClient.ConnectAsync(new RwsClientOptions
{
    Host = "192.168.4.10",
    Username = "Default User",
    Password = "robotics"
});

var status = await client.GetControllerStatusAsync();
Console.WriteLine($"{status.ControllerState} / {status.OperationMode} / {status.SpeedRatio}%");

// 未开启 Allow* 时会被客户端拒绝
try
{
    await client.SetSpeedRatioAsync(50);
}
catch (RwsOperationRejectedException ex)
{
    Console.WriteLine($"已拒绝：{ex.Message}");
}
```

## 最小示例：开启写入并检查前置条件

```csharp
var options = new RwsClientOptions
{
    Host = "192.168.4.10",
    Username = "Admin",
    Password = "robotics",
    AllowRapidWrite = true,
    AllowFileWrite = true
};
using var client = await RwsClient.ConnectAsync(options);

var validation = await client.ValidateOperationAsync(RwsOperationType.RapidWrite);
foreach (var check in validation.Checks)
{
    Console.WriteLine($"[{check.Passed}] {check.Name}: {check.Detail}");
}
```
