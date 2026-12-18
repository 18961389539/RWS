# 测试与危险测试隔离

## 测试项目

| 项目 | 说明 | 是否需要控制器 |
| --- | --- | --- |
| `tests/Abb.Rws.Client.UnitTests` | 核心路径转义、脱敏、枚举映射、RAPID 编解码/解析、CFG/DIPC、文件策略、位姿校验、客户端门禁与 IO/设备/订阅/日志 | 否（Fake 协议） |
| `tests/Abb.Rws.Client.ProtocolTests` | 协议管线：RWS 1.0 Digest/JSON、RWS 2.0 Basic/XHTML、Accept 版本、错误映射、重试、最大响应字节、连接诊断；含 `Samples/` 样本库 | 否（Stub HTTP） |
| `tests/Abb.Rws.Client.IntegrationTests` | 虚拟控制器/真机只读集成测试与危险操作测试 | 是（默认跳过） |
| `tests/Abb.Rws.Client.Smoke` | 真机只读回归；需显式允许才执行写测试 | 是 |
| `tests/Abb.Rws.Client.MoveTest` | 现场运动与写操作验证 | 是（需确认） |

## 本地运行

```bash
# 全量构建与测试（集成测试无环境变量时自动返回）
dotnet build AbbRwsClient.sln -c Release
dotnet test AbbRwsClient.sln -c Release

# 仅单元与协议测试
dotnet test tests/Abb.Rws.Client.UnitTests/Abb.Rws.Client.UnitTests.csproj
dotnet test tests/Abb.Rws.Client.ProtocolTests/Abb.Rws.Client.ProtocolTests.csproj
```

## 协议样本库

`tests/Abb.Rws.Client.ProtocolTests/Samples/` 包含：

- `rws2_system.xhtml`、`rws2_elog_page.xhtml`、`rws2_error_404.xhtml`、`rws2_empty.xhtml`
- `rws2_event_ws.xhtml`、`rws2_cfg_instance.xhtml`
- `rws1_system.json`、`rws1_error.json`、`rws1_elog.json`

样本随测试项目复制到输出目录，供 XHTML/JSON 解析与错误映射回归测试使用。

## 集成测试环境变量

只读测试仅在设置 `RWS_VC_HOST` 时执行：

| 变量 | 默认值 | 说明 |
| --- | --- | --- |
| `RWS_VC_HOST` | 未设置（跳过） | 控制器地址 |
| `RWS_VC_PORT` | 协议默认 | 端口 |
| `RWS_VC_USER` | `Default User` | 用户名 |
| `RWS_VC_PASSWORD` | `robotics` | 密码 |
| `RWS_VC_VERSION` | `Auto` | `Rws1` / `Rws2` / `Rws21` / `Auto` |
| `RWS_VC_HTTPS` | 协议默认 | `true` / `false` |

```bash
RWS_VC_HOST=192.168.4.10 dotnet test tests/Abb.Rws.Client.IntegrationTests
```

## 危险测试隔离

以下入口在未显式确认时不会执行写操作或运动：

- `Smoke`：默认只读；需要 `--allow-write` 或 `RWS_ALLOW_DANGEROUS_TESTS=1`。
- `MoveTest`：需要 `--confirm` 或 `RWS_ALLOW_DANGEROUS_TESTS=1`，否则直接退出。
- `IntegrationTests` 中的 `VirtualControllerDangerousTests`：需要同时设置 `RWS_VC_HOST` 与 `RWS_ALLOW_DANGEROUS_TESTS=1`。

危险测试应仅在测试控制器或已确认安全的工作空间运行，并保持低速度倍率、随时准备急停。
