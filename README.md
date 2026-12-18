# Abb.Rws.Client

面向 ABB 机器人 RWS（Robot Web Services）的 .NET 客户端库，目标框架 `net8.0` 与 `net10.0`，当前版本 `2.0.0`。

[![CI](https://github.com/18961389539/RWS/actions/workflows/ci.yml/badge.svg)](https://github.com/18961389539/RWS/actions/workflows/ci.yml)

## 特性

- **多协议**：RWS 1.0（IRC5 / RobotWare 6，HTTP Digest + JSON）、RWS 2.0（OmniCore / RobotWare 7，HTTPS Basic + XHTML）、RWS 2.1（事件日志 LIFO 等部分能力）。
- **连接诊断**：自动协议探测，逐次记录 `RwsConnectionAttempt`，错误按认证/权限/协议/网络/证书/超时/安全分类并给出处理建议。
- **默认只读**：所有写操作默认被客户端门禁拒绝，需要显式 `Allow*` 开关，并在执行前进行状态、控制权、UAS 授权等检查。
- **高权限隔离**：控制器重启、备份恢复、安全操作、系统升级、用户管理通过 `RwsAdminClient` / `RwsSafetyAdminClient` 显式声明 `Scope` 与确认，并输出审计。
- **事务与回滚**：RAPID 模块事务式上传、CFG 差异预览与失败回滚、原子文件替换、校准备份与失败恢复、备份等待与恢复重连。
- **运动安全**：运动安全门、仿真模式（不发指令）、单位类型、位姿/四元数校验、点动结果与审计。
- **IO 与设备**：统一信号描述符、泛型读写、批量操作、变化监控（去抖/边沿/重连重同步）、递归设备树与能力分析。
- **WebSocket 订阅**：有界队列与溢出策略、指数退避重连、心跳健康检测、事件序列号与丢失标记、幂等释放。

项目已在 CRB 15000 / RobotWare 7.21.502 上完成真机验证。

## 环境要求

- .NET 10 SDK（库同时面向 `net8.0` 与 `net10.0`，构建 `net8.0` 需要 .NET 8 目标包或 SDK）
- 控制器已启用 RWS
- 可用的 RWS 用户（默认 `Default User` / `robotics`）
- 写入和运动操作需要相应的 UAS 权限与控制权

## 构建、测试与打包

```bash
dotnet build AbbRwsClient.sln -c Release
dotnet test AbbRwsClient.sln -c Release
dotnet pack src/Abb.Rws.Client/Abb.Rws.Client.csproj -c Release -o artifacts/packages
```

CI 配置见 [.github/workflows/ci.yml](.github/workflows/ci.yml)，包含多目标构建、测试、NuGet/snupkg 打包与产物上传。

## 快速开始

```csharp
using Abb.Rws.Client;

using var client = await RwsClient.ConnectAsync(new RwsClientOptions
{
    Host = "192.168.4.10",
    Username = "Default User",
    Password = "robotics"
});

Console.WriteLine($"协议 {client.Version}，内容版本 {client.ApiVersion}");

var status = await client.GetControllerStatusAsync();
Console.WriteLine($"{status.ControllerState} / {status.OperationMode} / {status.SafetyState} / {status.SpeedRatio}%");

var system = await client.GetSystemInfoAsync();
Console.WriteLine($"控制器={system.Name} RobotWare={system.RobotWareVersion}");
```

连接诊断：

```csharp
var diagnostics = await RwsClient.ConnectWithDiagnosticsAsync(new RwsClientOptions
{
    Host = "192.168.4.10",
    Username = "Default User",
    Password = "robotics"
});
using var client = diagnostics.Client;
foreach (var attempt in diagnostics.Attempts)
{
    Console.WriteLine($"{attempt.Version} {attempt.Endpoint}: {(attempt.Success ? "成功" : attempt.Error)}");
}
```

常用连接选项：

```csharp
var options = new RwsClientOptions
{
    Host = "192.168.4.10",
    Port = 443,
    UseHttps = true,
    Username = "Admin",
    Password = "robotics",
    Version = RwsProtocolVersion.Auto, // Auto / Rws1 / Rws2 / Rws21
    VerifyCertificate = false,         // ABB 默认自签名证书
    Timeout = TimeSpan.FromSeconds(10),
    OperationMode = RwsOperationMode.ReadOnly, // 默认只读
    EnforceOperationChecks = true,
    EnforceMotionSafetyGate = true
};
```

`Version = Auto` 时依次尝试：

1. RWS 2.0，HTTPS 443
2. RWS 1.0，HTTP 80
3. RWS 1.0，HTTPS 443

## 安全默认值与危险操作门禁

- 默认 `OperationMode = ReadOnly`；写方法会先检查 `Allow*` 开关并执行操作前检查，未授权时抛出 `RwsOperationRejectedException`（带 `Checks`）。
- 可通过 `ValidateOperationAsync(RwsOperationType)` 在不抛异常的情况下预览检查结果。
- 开关包括：`AllowMotion`、`AllowControllerControl`、`AllowIoWrite`、`AllowRapidWrite`、`AllowRapidStartStop`、`AllowControllerRestart`、`AllowBackup`、`AllowBackupRestore`、`AllowSafetyOperations`、`AllowCalibration`、`AllowSystemUpdate`、`AllowConfigWrite`、`AllowFileWrite`、`AllowUserAdmin`；`AllowAllDangerousOperations = true` 会开启全部（含 `AllowControllerControl`）。
- 控制权通过 `RequestMastershipAsync` / `ReleaseMastershipAsync` 管理，`IsMastershipHeldAsync` 查询。
- 高权限操作通过 `RwsAdminClient.Create(client, new RwsAdminOptions { Scope = ... })` 隔离；安全操作还需 `ConfirmDangerousOperations = true` 或使用 `RwsSafetyAdminClient.Create(client, confirmDangerousOperations: true)`。
- 审计记录为 `RwsAuditEntry`；日志与审计中密码、Authorization、Cookie、Token 等由 `RwsSecretRedactor` 脱敏。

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

## 常用示例

### RAPID 事务式上传

```csharp
const string source = """
    MODULE MainModule
        PROC main()
            WaitDI di1, 1;
        ENDPROC
    ENDMODULE
    """;

var parse = RapidSourceParser.Parse(source); // 本地语法检查
var result = await client.UploadRapidModuleTransactionalAsync("T_ROB1", "MainModule", source, replace: true);
Console.WriteLine($"模块={result.ModuleName} 大小={result.Size} 回滚={result.RolledBack}");
```

### IO 描述符与变化监控

```csharp
var descriptor = await client.GetSignalDescriptorAsync("di1");
Console.WriteLine($"{descriptor.Name} {descriptor.Kind} {descriptor.Value} 可写={descriptor.CanWrite}");

await using var monitor = await client.MonitorSignalsAsync(
    [new SignalAddress("di1"), new SignalAddress("do1")],
    new SignalMonitorOptions { Debounce = TimeSpan.FromMilliseconds(100) });
await foreach (var change in monitor.ReadAllAsync())
{
    Console.WriteLine($"{change.SignalName}: {change.OldValue} -> {change.NewValue} ({change.Edge})");
}
```

### CFG 差异与事务式应用

```csharp
var schema = await client.GetCfgSchemaAsync("SYS", "CABINET");
var desired = schema.Instances.ToDictionary(
    i => i.Name,
    i => (IReadOnlyDictionary<string, string>)i.Attributes);
var diff = await client.CompareCfgAsync("SYS", "CABINET", desired);
Console.WriteLine($"修改实例={diff.ModifiedInstances} 需要重启={diff.RequiresRestart}");

// 需要 AllowConfigWrite=true 且显式 confirmChanges=true；失败自动回滚
var applied = await client.ApplyCfgChangesTransactionalAsync("SYS", "CABINET", desired, confirmChanges: true);
```

### 运动安全门与仿真

```csharp
var options = new RwsClientOptions
{
    Host = "192.168.4.10",
    Username = "Admin",
    Password = "robotics",
    AllowMotion = true,
    MotionExecutionMode = MotionExecutionMode.Simulation
};
using var motionClient = await RwsClient.ConnectAsync(options);

var jog = await motionClient.JogWithResultAsync("ROB_1", new[] { 1.0, 0, 0, 0, 0, 0 });
Console.WriteLine($"仿真={jog.Simulated} 执行={jog.Executed} 消息={jog.Message}");
```

### WebSocket 订阅

```csharp
var subscriptionOptions = new RwsClientOptions
{
    Host = "192.168.4.10",
    Username = "Default User",
    Password = "robotics",
    SubscriptionBufferCapacity = 256,
    SubscriptionOverflowMode = SubscriptionOverflowMode.DropOldest
};
using var subscriptionClient = await RwsClient.ConnectAsync(subscriptionOptions);

await using var subscription = await subscriptionClient.SubscribeAsync(
[
    RwsSubscriptionResource.SpeedRatio(),
    RwsSubscriptionResource.OperationMode()
]);

await foreach (var evt in subscription.Events.ReadAllAsync())
{
    Console.WriteLine($"#{evt.Sequence} {evt.Type} speedratio={evt.Value("speedratio")} opmode={evt.Value("opmode")}");
}
```

### 事件日志分页与筛选

```csharp
var query = new EventLogQuery { Domain = 0, PageSize = 50 };
await foreach (var entry in client.ReadEventLogAsync(query))
{
    Console.WriteLine($"{entry.TimeStamp} [{entry.Code}] {entry.Title}");
}
```

### 高权限客户端

```csharp
var admin = RwsAdminClient.Create(client, new RwsAdminOptions
{
    Scope = RwsAdminScope.BackupRestore,
    AuditSink = entry => Console.WriteLine($"{entry.Category}/{entry.Action} 成功={entry.Success}")
});
var backup = await admin.WaitForBackupCompletionAsync(timeout: TimeSpan.FromMinutes(10));
```

## API 覆盖

| 领域 | 主要接口 |
| --- | --- |
| 连接与协议 | `ConnectAsync`、`ConnectWithDiagnosticsAsync`、`Version`、`ApiVersion`、`IsRws2Family`、`GetRwsServicesAsync`、`GetSystemProductsAsync`、`GetReturnCodesAsync`、`GetResourceOptionsAsync` |
| 系统与面板 | 强类型控制器状态、操作模式、速度倍率、电机上下电、模式锁、碰撞检测、使能请求、控制器时钟 `DateTimeOffset`、时区/时间服务器/网络、备份/恢复/重启、面板状态与命令预检查 |
| 事件日志 | 游标分页 `IAsyncEnumerable`、筛选查询、按序号读取、LIFO、清空、实时报警监控 `SubscribeEventLogAsync` |
| RAPID | 读写接口分离 `IRapidReader/IRapidWriter/IRapidExecutionController`、强类型 `RapidValue`、源码解析/差异/高亮、事务式上传、任务、模块、源码、符号、变量、程序指针、执行、启停、断点、调用栈、UI 指令、服务例行程序、ModPos、Hold-to-run、Alias IO、Task Spy |
| 运动系统 | 机械单元、轴、轴姿态、pjoints、基座标、笛卡尔位姿、SMB、电机校准、Lead-through、工具/工件/负载/模式/Jog/坐标系、运动安全门与仿真、位姿校验、单位类型、监控、路径监控、变更计数、碰撞预测与模型、SingleUserLin 校准与回滚审计、能耗 |
| IO | 统一描述符、泛型读写、批量读写、变化监控、网络、设备、信号、高级搜索、配置、仿真、阻塞解除、DO/AO/GO 写入、设备输入输出数据 |
| 设备树 | 递归设备树、节点、属性读取、能力分析、缓存与刷新 |
| 控制器诊断 | 控制器身份读取/改名、系统资源、软件更新、诊断读取、证书存储、安全状态读写、注册表、控制器选项/特性、文件压缩、会话登出 |
| CFG | Schema/实例模型、差异预览、事务式应用与回滚、表单编码器、域、类型、实例读写、域保存、文件加载/校验 |
| 文件 | 流式上传/下载、安全策略 `RwsFilePolicy`、原子替换、写入确认、卷、目录、元数据、创建目录、复制、重命名、删除 |
| DIPC | 队列/消息模型、信封编解码、超时取消、请求响应、限制信息、队列列表、创建/删除队列、发送/读取消息 |
| UAS | 用户、角色、Grants、LDAP、角色模板对比、导入回滚、最后一个管理员保护、配置导入导出、用户/角色写操作 |
| 订阅 | 多资源 WebSocket 订阅、有界队列与溢出策略、重连退避、心跳健康、序列号与丢失标记、组管理 |
| 高权限隔离 | `RwsAdminClient`（Scope 校验 + 审计）、`RwsSafetyAdminClient`（强制确认） |

## 示例项目

| 示例 | 说明 |
| --- | --- |
| `samples/BasicConnect` | 连接诊断、强类型状态、系统信息、设备树 |
| `samples/RapidUpload` | 本地 RAPID 解析、操作前检查、事务式上传（需 `--confirm`） |
| `samples/IoMonitor` | 信号描述符与 WebSocket 变化监控（`--watch`） |
| `samples/CfgDiff` | CFG 差异预览与事务式应用（`--apply --confirm`） |
| `samples/AdminSafety` | 高权限 Scope 校验、安全状态读取与审计 |

运行方式见 [docs/examples.md](docs/examples.md)。

## 测试

```bash
# 单元测试 + 协议测试 + 集成测试（无控制器环境变量时集成测试直接返回）
dotnet test AbbRwsClient.sln -c Release

# 针对虚拟控制器/真机运行集成测试（只读）
RWS_VC_HOST=192.168.4.10 dotnet test tests/Abb.Rws.Client.IntegrationTests
```

- 单元测试：`tests/Abb.Rws.Client.UnitTests`（Fake 协议）
- 协议测试：`tests/Abb.Rws.Client.ProtocolTests`（Stub HTTP + `Samples/` 协议样本库）
- 集成测试：`tests/Abb.Rws.Client.IntegrationTests`（由 `RWS_VC_HOST` 等环境变量控制）
- 真机脚本：`tests/Abb.Rws.Client.Smoke`、`tests/Abb.Rws.Client.MoveTest`

危险测试隔离：

- `Smoke` 默认只读，写测试需 `--allow-write` 或 `RWS_ALLOW_DANGEROUS_TESTS=1`。
- `MoveTest` 必须传入 `--confirm` 或设置 `RWS_ALLOW_DANGEROUS_TESTS=1`。
- 集成测试危险用例需同时设置 `RWS_VC_HOST` 与 `RWS_ALLOW_DANGEROUS_TESTS=1`。

```bash
# 只读 Smoke 测试
dotnet run --project tests/Abb.Rws.Client.Smoke -- 192.168.4.10

# 现场 MoveTest（必须显式确认）
dotnet run --project tests/Abb.Rws.Client.MoveTest -- 192.168.4.10 status --confirm
```

## 文档

- [文档首页](docs/index.md)
- [兼容性与 RobotWare 版本](docs/compatibility.md)
- [权限、安全等级与操作门禁](docs/security.md)
- [API 与异常参考](docs/api.md)
- [示例项目](docs/examples.md)
- [测试与危险测试隔离](docs/testing.md)
- DocFX 配置：`docs/docfx.json`、`docs/toc.yml`

## 已知限制

- **RWS 1.0** 代码已实现，但没有 IRC5 真机验证。
- **RWS 2.1** 仅部分资源支持（如事件日志 LIFO），其他资源使用 `v=2.1` 会返回 406。
- **`rw/vision`** 视觉服务与 **EGM** 未包含在本库中。
- 仅封装 SingleUserLin 精细校准；其他校准方法未封装。
- 轴姿态写入、SingleUserLin 校准、安全控制器写入、系统软件更新属于高风险操作，未经现场安全确认不要在真机执行。
- 当前 RobotWare 7.21 上，运动监控和路径监控只有读接口；`ctrl/virtualtime` 仅虚拟控制器支持。
- 指令推荐类型和指令面板条目需要 RAPID 程序处于停止状态才能读取。
- GO/AO 远程写入、远程 Start 取决于控制器信号属性与 UAS 授权。
- 面板语言只支持写入，控制器不提供读回接口。

## 安全说明

本库不是安全级组件。运动、IO、备份恢复、重启、安全配置等操作可能改变机器人状态：

- 仅在测试控制器或确认安全的工作空间运行
- 使用低速度倍率并随时准备急停
- 写入前先读取当前值，操作后恢复
- 生产环境结合 UAS 权限、SafeMove 与现场安全规程
- 保持默认只读，按最小权限开启必要的 `Allow*` 开关

## 项目结构

```text
AbbRwsClient.sln
src/Abb.Rws.Client/              核心库（net8.0; net10.0）
  RwsClient.*.cs                 各 RWS 资源分组
  RwsOperations.cs               操作前检查与强类型状态
  RwsAdminClient.cs              高权限隔离客户端
  RwsRapid.cs / RapidValue.cs / RapidSourceParser.cs
  RwsMotion.cs / RwsUnits.cs
  RwsIo.cs / RwsClient.Devices.cs
  RwsFiles.cs / RwsCfg.cs
  RwsDipc.cs / RwsUas.cs
  RwsEventLog.cs / RwsSubscription.cs
  Internal/                      协议层（RWS 1.0 / 2.0、Digest、XHTML 解析、路径转义）
tests/
  Abb.Rws.Client.UnitTests/      单元测试
  Abb.Rws.Client.ProtocolTests/  协议测试与 Samples 样本库
  Abb.Rws.Client.IntegrationTests/集成测试
  Abb.Rws.Client.Smoke/          真机只读回归
  Abb.Rws.Client.MoveTest/       现场验证与运动准备
samples/                         示例项目
docs/                            文档与 DocFX 配置
.github/workflows/ci.yml         CI
```
