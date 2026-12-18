# 权限、安全等级与操作门禁

## 默认只读

`RwsClientOptions.OperationMode` 默认为 `RwsOperationMode.ReadOnly`。任何写操作都会在发送请求前调用 `EnsureOperationReadyAsync`，未授权或前置检查失败时抛出 `RwsOperationRejectedException`。

开启方式：

```csharp
var options = new RwsClientOptions
{
    Host = "192.168.4.10",
    AllowRapidWrite = true,
    AllowFileWrite = true,
    EnforceOperationChecks = true // 默认开启
};
```

| 开关 | 允许的操作 |
| --- | --- |
| `AllowMotion` | 点动、轴姿态写入、机械单元属性写入、校准 |
| `AllowControllerControl` | 模式切换/确认/锁定、速度倍率、电机上下电、清空日志、系统时钟、面板命令 |
| `AllowIoWrite` | 信号写入（含安全信号、写权限、范围检查） |
| `AllowRapidWrite` | 模块/程序加载卸载保存、变量/符号写入、DIPC 写入、任务程序指针等 |
| `AllowRapidStartStop` | 执行例行程序、启停复位 |
| `AllowControllerRestart` | 控制器重启 |
| `AllowBackup` / `AllowBackupRestore` | 创建备份 / 恢复备份 |
| `AllowSafetyOperations` | 安全控制器状态与配置操作 |
| `AllowCalibration` | 机械单元校准 |
| `AllowSystemUpdate` | 系统软件更新 |
| `AllowConfigWrite` | CFG 写入、面板语言写入、网络/时区/时间服务器等配置 |
| `AllowFileWrite` | 文件上传、删除、重命名、复制、创建目录、压缩 |
| `AllowUserAdmin` | UAS 用户/角色写操作与配置导入 |
| `AllowAllDangerousOperations = true` | 一次性开启以上全部开关（含 `AllowControllerControl`） |

## 操作前检查

`ValidateOperationAsync(RwsOperationType)` 返回 `RwsOperationValidationResult`（`Allowed`、`Checks`），不会抛异常；`EnsureOperationReadyAsync` 在失败时抛出带 `Checks` 的 `RwsOperationRejectedException`。

检查项包括：连接状态、控制器状态、操作模式、电机状态、安全状态、程序运行状态、速度倍率、机械单元、使能开关、Motion Mastership、碰撞预测、UAS Grant（通过 `CheckGrantAsync` 读取用户与角色授权）。

## 控制权租约

写操作前需通过 `RequestMastershipAsync` 获取 Edit/Motion 控制权，完成后释放；`IsMastershipHeldAsync` 可查询当前是否持有。未持有时操作前检查会失败。

## 运动安全门

- `MotionExecutionMode = Live`（默认）或 `Simulation`。
- `EnforceMotionSafetyGate = true` 时，运动前检查连接、手动模式、电机、安全状态、程序未运行、速度倍率、机械单元、使能开关、Motion Mastership、碰撞预测与 UAS 授权。
- 仿真模式不向控制器发送运动指令，仅记录 `LastMotionExecution` 并返回 `MotionExecutionResult`。
- 位姿校验：`PoseValidator` 校验四元数归一化/范围与配置数据；`RwsUnits` 提供长度、角度、速度与四元数单位类型。
- 校准：`ValidateCalibrationPoints`、`SimulateCalibrationAsync`、`CalibrateSingleUserLinWithRollbackAsync`（备份→模拟→执行→读取→失败尝试恢复并审计）。

## 文件安全策略

`RwsFilePolicy` 规范化路径并拒绝 `..`/`.`；默认屏蔽 `$SYSTEM`、`$HOME/INTERNAL`、`$HOME/SYSTEM`（`BlockedFilePaths`）；支持扩展名白名单与写入确认。`ReplaceFileAtomicallyAsync` 提供临时文件 + 校验 + 原子替换。

## 高权限客户端隔离

```csharp
var admin = RwsAdminClient.Create(client, new RwsAdminOptions
{
    Scope = RwsAdminScope.BackupRestore | RwsAdminScope.UserAdministration,
    ConfirmDangerousOperations = false,
    AuditSink = entry => Console.WriteLine($"{entry.Action} {entry.Success}")
});

var safety = RwsSafetyAdminClient.Create(client, confirmDangerousOperations: true);
```

- `Scope` 为空时拒绝创建；包含 `SafetyOperations` 时必须 `ConfirmDangerousOperations = true`。
- 所有管理操作先检查 `Scope`，未授权时记录失败审计并抛出 `RwsOperationRejectedException`。
- 底层 `RwsClientOptions` 仍需开启对应 `Allow*` 开关，形成双重门禁。
- 审计通过 `RwsAuditEntry` 回调输出；密码类字段不会写入审计或日志，`RwsSecretRedactor` 对密码、Authorization、Cookie、Token 等脱敏。

## 危险测试隔离

- `tests/Abb.Rws.Client.Smoke` 默认只读；仅当传入 `--allow-write` 或设置 `RWS_ALLOW_DANGEROUS_TESTS=1` 才启用 `AllowAllDangerousOperations`。
- `tests/Abb.Rws.Client.MoveTest` 必须传入 `--confirm` 或设置 `RWS_ALLOW_DANGEROUS_TESTS=1`，否则直接退出。
- 集成测试中危险用例同时要求 `RWS_VC_HOST` 与 `RWS_ALLOW_DANGEROUS_TESTS=1`。
