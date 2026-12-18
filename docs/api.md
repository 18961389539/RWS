# API 与异常参考

## 连接与诊断

- `RwsClient.ConnectAsync(RwsClientOptions, CancellationToken)`：自动或指定协议连接。
- `RwsClient.ConnectWithDiagnosticsAsync(RwsClientOptions, CancellationToken)`：返回 `RwsConnectionResult`（`Client`、`Attempts`）。
- `RwsClient.IsConnected`、`Version`、`ApiVersion`、`IsRws2Family`、`ConnectionState`。
- `RwsConnectionAttempt`：`Version`、`Endpoint`、`Success`、`StatusCode`、`Error`、`ErrorCategory`、`Duration`，以及 `IsAuthenticationFailure`、`IsNetworkUnreachable` 等判断属性。
- `RwsClientOptions`：连接、超时、重试、证书、认证、缓存、WebSocket 重连/心跳/队列、操作门禁、文件策略、审计回调等。

## 异常体系

| 异常 | 分类 | 典型场景 |
| --- | --- | --- |
| `RwsException` | 基类 | 所有 RWS 错误的公共字段：`HttpStatusCode`、`RobotErrorCode`、`ResourcePath`、`HttpMethod`、`ControllerAddress`、`RawResponse`、`IsRetryable`、`SuggestedAction`、`Category`、`Attempts`、`Checks` |
| `RwsConnectionException` | `NetworkUnreachable` / `Certificate` | 无法连接、证书校验失败 |
| `RwsAuthenticationException` | `Authentication` | 401、Digest/Basic 认证失败 |
| `RwsPermissionException` | `Authorization` | 403、缺少 UAS 授权/控制权 |
| `RwsProtocolException` | `Protocol` / `Unsupported` | JSON/XHTML 解析失败、404/405/406、响应超限 |
| `RwsControllerException` | `Controller` | 500/503、控制器报警 |
| `RwsTimeoutException` | `Timeout` | 408/504、请求超时 |
| `RwsSafetyException` | `Safety` | 安全停止、安全配置限制 |
| `RwsOperationRejectedException` | `OperationRejected` | 客户端门禁拒绝、未确认危险操作；`Operation` 属性标明操作类型 |

重试策略：GET 等幂等请求在 `EnableRetry = true` 时对 408/429/5xx 按指数退避重试（`MaxRetries`、`RetryBaseDelay`）；非幂等写请求不自动重试。

## 系统与控制器

- 强类型：`GetControllerStatusAsync`、`GetOperationModeEnumAsync`、`GetControllerStateEnumAsync`、`GetRapidRunStateAsync`、`GetBackupStateTypedAsync`。
- 枚举映射：`RwsEnumMapper`（`ControllerState`、`ControllerOperationMode`、`RwsSafetyState`、`RapidRunState`、`BackupState`、`EventSeverity`、`SignalKind`、`SignalDirection`、`PanelLanguage`）。
- 缓存：`GetSystemInfoAsync`、`GetRobotTypeAsync`、`GetOptionsAsync`、`GetLicenseAsync`、`GetSystemProductsAsync` 使用 `SystemInfoCacheDuration` 缓存；`RefreshSystemInfoAsync` / `ClearSystemInfoCache`。
- 时钟：`GetControllerTimeAsync` 返回 `ControllerTimeInfo`（含 `DateTimeOffset` UTC 时间）；`SetSystemClockAsync` 需 `ControllerControl`。
- 备份：`CreateBackupAsync`、`GetBackupProgressAsync`、`WaitForBackupCompletionAsync`、`CheckRestoreAsync`、`RestoreBackupAsync`、`RestoreBackupWithReconnectAsync`。
- 面板：`GetPanelStatusAsync`、`CheckPanelCommandAsync`、`ExecutePanelCommandAsync`、`PanelLanguage` 枚举与 `PanelLanguages` 列表。

## 事件日志

- `ReadEventLogAsync(EventLogQuery, CancellationToken)`：`IAsyncEnumerable` 游标分页。
- `QueryEventLogAsync(EventLogQuery, CancellationToken)`：按时间/代码/严重级别/关键词/域筛选。
- `SubscribeEventLogAsync(EventLogMonitorOptions, CancellationToken)`：基于订阅的实时事件与报警监控，输出 `RwsMonitorEvent`（`Event` / `Alarm` / `StateChange`）。

## RAPID

- 接口分离：`IRapidReader`、`IRapidWriter`、`IRapidExecutionController`，`RwsClient` 同时实现三者。
- 类型系统：`RapidValue`（`RapidNumber`/`RapidBoolean`/`RapidString`/`RapidIdentifier`/`RapidArray`）、`RapidRecord`、`RapidSpeedData`、`RapidZoneData`、`RapidToolData`、`RapidWobjData`、`RapidValueCodec`。
- 泛型读写：`GetRapidVariableAsync<T>`、`SetRapidVariableAsync<T>`。
- 源码解析：`RapidSourceParser.Parse/Tokenize/Diff`、`RapidSyntaxHighlighter.ToHtml`。
- 事务上传：`UploadRapidModuleTransactionalAsync`（本地语法检查→上传临时文件→长度校验→停止任务→加载→校验→失败恢复/卸载→清理临时文件）。

## 运动与单位

- `RwsUnits`：`LengthMm`、`AngleDeg`、`SpeedMmPerSec`、`Quaternion`。
- `PoseValidator`、`ValidateMotionTargetAsync`、`CheckMotionSafetyAsync`、`JogWithResultAsync`、`LastMotionExecution`。
- 校准：`ValidateCalibrationPoints`、`SimulateCalibrationAsync`、`BackupCalibrationAsync`、`CalibrateSingleUserLinWithRollbackAsync`、`RestoreCalibrationAsync`。

## IO 与设备

- `SignalAddress`、`AbbSignalDescriptor`、`SignalWriteRequest`、`SignalReadResult`、`SignalWriteResult`、`SignalChangeEvent`、`SignalMonitorOptions`、`SignalMonitor`。
- 方法：`GetSignalDescriptorAsync`、`GetSignalValueAsync<T>`、`SetSignalValueAsync<T>`、`ReadSignalsAsync`、`WriteSignalsAsync`、`MonitorSignalsAsync`。
- 设备：`GetDeviceTreeAsync`、`GetDeviceNodeAsync`、`RefreshDeviceTreeAsync`、`ClearDeviceCache`、`RwsDeviceCapabilityAnalyzer`。

## 文件与 CFG

- 文件：`DownloadFileToStreamAsync`、`DownloadFileToFileAsync`、`UploadFileAsync`（Stream/byte[]）、`ReplaceFileAtomicallyAsync`、`DeleteFileAsync(path, confirmed)`、`RwsFilePolicy`、`FileTransferOptions`、`FileTransferProgress`、`RwsTransferResult`、`AtomicFileReplaceResult`。
- CFG：`GetCfgSchemaAsync`、`GetCfgInstanceModelAsync`、`PreviewCfgChangeAsync`、`CompareCfgAsync`、`ApplyCfgChangesTransactionalAsync`、`CfgFormEncoder`。

## DIPC 与 UAS

- DIPC：`GetIpcQueueAsync`、`GetIpcQueuesDetailedAsync`、`ReadIpcMessagesDetailedAsync`、`ReadIpcMessageAsync`、`SendIpcRequestAsync`、`SendIpcResponseAsync`、`DipcEnvelopeCodec`、`DipcQueue`、`DipcMessage`。
- UAS：`CompareUasRoleWithTemplateAsync`、`UasRoleTemplates`、`ImportUasConfigurationWithRollbackAsync`、`GetAdminUsersAsync`、`EnsureNotLastAdminAsync`、`EnsureNotLastAdminRoleAsync`。

## WebSocket 订阅

- `SubscribeAsync`、`RwsSubscription`：有界 Channel、`SubscriptionOverflowMode`（`Wait`/`DropNewest`/`DropOldest`/`Disconnect`，通过 `RwsClientOptions.SubscriptionBufferCapacity` / `SubscriptionOverflowMode` 配置）、`Overflow`/`Reconnecting`/`Reconnected`/`Disconnected` 事件、`IsHealthy`、`LastHeartbeatTime`、`LastEventTime`。
- 事件模型 `RwsEvent`：`Sequence`、`ReceivedAt`、`ControllerTime`、`IsInitialEvent`、`PossibleEventLoss`。
- `DisposeAsync` 幂等且带超时。
