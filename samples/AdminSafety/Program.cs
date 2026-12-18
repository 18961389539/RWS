using Abb.Rws.Client;

// 高权限隔离示例：
//   - RwsAdminClient 必须显式声明 Scope
//   - 包含 SafetyOperations 时必须 ConfirmDangerousOperations=true
//   - RwsSafetyAdminClient 创建时必须 confirmDangerousOperations=true
// 默认仅演示只读安全状态读取；任何写操作都需要命令行 --reset-safety 明确确认。
var host = args.FirstOrDefault(arg => !arg.StartsWith("--")) ??
           Environment.GetEnvironmentVariable("RWS_VC_HOST") ?? "192.168.4.10";
var resetSafety = args.Contains("--reset-safety", StringComparer.OrdinalIgnoreCase);
var auditEntries = new List<RwsAuditEntry>();

var options = new RwsClientOptions
{
    Host = host,
    Username = Environment.GetEnvironmentVariable("RWS_VC_USER") ?? "Default User",
    Password = Environment.GetEnvironmentVariable("RWS_VC_PASSWORD") ?? "robotics",
    AllowSafetyOperations = resetSafety
};
using var client = await RwsClient.ConnectAsync(options);

try
{
    _ = RwsAdminClient.Create(client, new RwsAdminOptions
    {
        Scope = RwsAdminScope.SafetyOperations
    });
}
catch (RwsOperationRejectedException ex)
{
    Console.WriteLine($"未确认高风险操作，按预期拒绝：{ex.Message}");
}

var admin = RwsAdminClient.Create(client, new RwsAdminOptions
{
    Scope = RwsAdminScope.SafetyOperations,
    ConfirmDangerousOperations = true,
    AuditSink = entry => auditEntries.Add(entry)
});
var safety = RwsSafetyAdminClient.Create(client, confirmDangerousOperations: true);

var mode = await safety.GetSafetyModeAsync();
Console.WriteLine($"安全模式：{mode.Mode}（原始值={mode.UserData}）");
Console.WriteLine($"安全配置：{await safety.GetSafetyLoadStatusAsync()}");
Console.WriteLine($"安全违规：{await safety.GetSafetyViolationAsync()}");

if (resetSafety)
{
    Console.WriteLine("执行安全控制器复位...");
    await admin.ResetSafetyControllerAsync();
    Console.WriteLine("复位请求已发送。");
}

foreach (var entry in auditEntries)
{
    Console.WriteLine($"审计 [{entry.Timestamp:O}] {entry.Category}/{entry.Action} 成功={entry.Success} {entry.Detail}");
}
