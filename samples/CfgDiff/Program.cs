using Abb.Rws.Client;

// CFG 差异预览与事务式应用示例。
// 默认只读；--apply --confirm 时开启 ConfigWrite 并执行带回滚的变更应用。
var host = args.FirstOrDefault(arg => !arg.StartsWith("--")) ??
           Environment.GetEnvironmentVariable("RWS_VC_HOST") ?? "192.168.4.10";
var apply = args.Contains("--apply", StringComparer.OrdinalIgnoreCase);
var confirm = args.Contains("--confirm", StringComparer.OrdinalIgnoreCase);
var domain = args.FirstOrDefault(arg => arg.StartsWith("--domain="))?.Split('=', 2)[1] ?? "SYS";
var type = args.FirstOrDefault(arg => arg.StartsWith("--type="))?.Split('=', 2)[1] ?? "CABINET";

var options = new RwsClientOptions
{
    Host = host,
    Username = Environment.GetEnvironmentVariable("RWS_VC_USER") ?? "Default User",
    Password = Environment.GetEnvironmentVariable("RWS_VC_PASSWORD") ?? "robotics",
    AllowConfigWrite = apply
};
using var client = await RwsClient.ConnectAsync(options);

var schema = await client.GetCfgSchemaAsync(domain, type);
Console.WriteLine($"CFG {domain}/{type}: 属性={schema.AttributeCount} 实例={schema.InstanceCount}");
foreach (var attribute in schema.Attributes)
{
    Console.WriteLine($"  - {attribute.Name}: {attribute.DataType}");
}

// 示例：只修改已存在实例的某个属性，其余实例保持不变。
var desired = schema.Instances.ToDictionary(
    instance => instance.Name,
    instance => (IReadOnlyDictionary<string, string>)instance.Attributes.ToDictionary(pair => pair.Key, pair => pair.Value),
    StringComparer.OrdinalIgnoreCase);

if (desired.Count == 0)
{
    Console.WriteLine("控制器上没有可对比的实例。");
    return;
}

var target = desired.Keys.First();
var changeSet = await client.CompareCfgAsync(domain, type, desired);
Console.WriteLine($"差异：新增实例={changeSet.AddedInstances} 删除实例={changeSet.RemovedInstances} " +
                  $"修改实例={changeSet.ModifiedInstances} 修改属性={changeSet.ModifiedAttributes} 需要重启={changeSet.RequiresRestart}");

if (!apply)
{
    Console.WriteLine($"示例目标实例：{target}。传入 --apply --confirm 可执行事务式应用。");
    return;
}

if (!confirm)
{
    Console.WriteLine("拒绝应用：事务式修改 CFG 必须显式传入 --confirm。");
    return;
}

// 演示修改：将目标实例的属性值写回原值（无实际变化时不会触发写入与备份）。
var result = await client.ApplyCfgChangesTransactionalAsync(domain, type, desired, confirmChanges: true);
Console.WriteLine($"应用结果：成功={result.Success} 已应用={result.Applied} 已回滚={result.RolledBack} 消息={result.Message}");
