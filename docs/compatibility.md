# 兼容性与 RobotWare 版本

## 协议与控制器矩阵

| 协议 | 控制器 / RobotWare | 传输 | 认证 | 响应格式 | 说明 |
| --- | --- | --- | --- | --- | --- |
| RWS 1.0 | IRC5 / RobotWare 6 | HTTP 80（可选 HTTPS） | Digest | JSON（自动追加 `?json=1`） | 代码已实现，未经 IRC5 真机验证 |
| RWS 2.0 | OmniCore / RobotWare 7 | HTTPS 443 | Basic | XHTML（`Accept: application/xhtml+xml;v=2.0`） | 已在 CRB 15000 / RW 7.21.502 验证 |
| RWS 2.1 | OmniCore / RobotWare 7 | HTTPS 443 | Basic | XHTML（`v=2.1`） | 与 RWS 2.0 共用传输；事件日志 LIFO 等部分能力使用 `v=2.1` |

`RwsProtocolVersion` 取值：`Auto`、`Rws1`、`Rws2`、`Rws21`。`RwsClient.IsRws2Family` 统一判断 `Rws2` / `Rws21`。

## 自动探测顺序

`Version = Auto` 时依次尝试：

1. RWS 2.0，HTTPS 443
2. RWS 1.0，HTTP 80
3. RWS 1.0，HTTPS 443

显式设置 `UseHttps` 或 `Version` 时只尝试对应候选；`ConnectWithDiagnosticsAsync` 会返回每次尝试的 `RwsConnectionAttempt`。

## 能力支持矩阵

`RwsCompatibilityMatrix` 提供按能力名与协议版本查询支持等级（`Supported` / `Partial` / `Unsupported` / `Unverified`）：

```csharp
var support = RwsCompatibilityMatrix.GetSupport("EventLog", RwsProtocolVersion.Rws2); // Partial
var rapidWrite = RwsCompatibilityMatrix.Find("RapidWrite");
Console.WriteLine($"{rapidWrite?.RequiredGrant} / 需要控制权={rapidWrite?.RequiresMastership}");
```

常用能力条目：

| 能力 | 需要控制权 | 所需 UAS Grant | 备注 |
| --- | --- | --- | --- |
| SystemInfo | 否 | 无 | 支持缓存 |
| EventLog | 否 | 无 | RWS 2.0 不支持 LIFO，自动改用 `v=2.1` |
| RapidWrite | 是（Edit） | `UAS_RAPID_EDIT` | 写入前检查与事务上传 |
| RapidStart | 是 | `UAS_REMOTE_START_STOP_IN_AUTO` | 远程启动受控制器 UAS 限制 |
| IoWrite | 是（Edit） | `UAS_IO_WRITE` | 安全信号与写权限另行校验 |
| ConfigWrite | 是 | `UAS_CFG_WRITE` | 支持差异预览与回滚 |
| FileWrite | 是 | `UAS_FILESYSTEM_WRITE` | 路径安全策略与确认 |
| Motion | 是（Motion） | `UAS_MOTION_WRITE` | 运动安全门与仿真模式 |
| ControllerControl | 是 | 控制器控制授权 | 模式切换、速度倍率、电机上下电等 |
| SafetyOperations | 是 | 安全授权 | 必须通过 `RwsAdminClient`/`RwsSafetyAdminClient` 并确认 |

## RobotWare 版本相关说明

- RWS 2.0 使用 `v=2.0`；`v=2.1` 仅部分资源支持（事件日志 LIFO、订阅等），其他资源使用 `v=2.1` 可能返回 406。
- 事件日志页码 `start` 从 1 开始；`lifo` 排序在 RWS 2.0 上自动切换为 `v=2.1`。
- 控制权状态值大小写与语义因版本略有差异，库通过 `IsMastershipStateHeld` 统一判断。
- 面板语言只支持写入，控制器不提供读回接口；库记录最近写入值。
- 当前 RW 7.21 上运动监控/路径监控仅支持读取；`ctrl/virtualtime` 仅虚拟控制器支持。
- 视觉服务 `rw/vision` 与 EGM 不包含在本库范围内。
