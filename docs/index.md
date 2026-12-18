# Abb.Rws.Client 文档

`Abb.Rws.Client` 是面向 ABB 机器人 RWS（Robot Web Services）的 .NET 客户端库，目标框架为 `net8.0` 与 `net10.0`。

## 功能概览

- **协议**：RWS 1.0（IRC5/RW6，HTTP Digest + JSON）、RWS 2.0（OmniCore/RW7，HTTPS Basic + XHTML）、RWS 2.1（事件日志 LIFO 等）。
- **连接诊断**：自动协议探测、逐次尝试记录、错误分类与处理建议。
- **默认只读**：所有写操作默认拒绝，需要显式 `Allow*` 开关并执行操作前检查。
- **高权限隔离**：控制器重启、备份恢复、安全操作、系统升级、用户管理通过 `RwsAdminClient` / `RwsSafetyAdminClient` 隔离并审计。
- **强类型与安全**：强类型控制器状态、运动安全门与仿真预览、单位类型与位姿校验、校准回滚审计。
- **事务能力**：RAPID 模块上传失败自动恢复、CFG 变更备份与回滚、原子文件替换、备份等待/恢复重连。
- **IO 与设备**：统一信号描述符、泛型读写、批量操作、基于 WebSocket 的变化监控、递归设备树与能力分析。
- **WebSocket 订阅**：有界队列与溢出策略、指数退避重连、心跳健康检测、事件序列号与丢失标记、幂等释放。

## 快速开始

```csharp
using Abb.Rws.Client;

using var client = await RwsClient.ConnectAsync(new RwsClientOptions
{
    Host = "192.168.4.10",
    Username = "Default User",
    Password = "robotics",
    OperationMode = RwsOperationMode.ReadOnly
});

var diagnostics = await RwsClient.ConnectWithDiagnosticsAsync(new RwsClientOptions
{
    Host = "192.168.4.10",
    Username = "Default User",
    Password = "robotics"
});
Console.WriteLine($"协议 {diagnostics.Client.Version} / {diagnostics.Client.ApiVersion}");

var status = await client.GetControllerStatusAsync();
Console.WriteLine($"{status.ControllerState} {status.OperationMode} {status.SafetyState} {status.SpeedRatio}%");
```

## 文档导航

- [兼容性与 RobotWare 版本](compatibility.md)
- [权限、安全等级与操作门禁](security.md)
- [API 与异常参考](api.md)
- [示例项目](examples.md)
- [测试与危险测试隔离](testing.md)
