using Abb.Rws.Client;

// RAPID 事务式上传示例：
//   1) 本地解析/语法检查（不连接控制器）
//   2) 操作前检查并打印结果
//   3) 只有显式传入 --confirm 才执行上传/加载，失败自动恢复原模块
const string defaultSource = """
    MODULE MainModule
        PROC main()
            ! 示例模块：不包含运动指令
            WaitDI di1, 1;
        ENDPROC
    ENDMODULE
    """;

var host = args.FirstOrDefault(arg => !arg.StartsWith("--")) ??
           Environment.GetEnvironmentVariable("RWS_VC_HOST") ?? "192.168.4.10";
var confirm = args.Contains("--confirm", StringComparer.OrdinalIgnoreCase);
var sourcePath = args.FirstOrDefault(arg => arg.EndsWith(".mod", StringComparison.OrdinalIgnoreCase));
var source = sourcePath is null ? defaultSource : await File.ReadAllTextAsync(sourcePath);

var parsed = RapidSourceParser.Parse(source);
Console.WriteLine($"本地解析：{(parsed.Success ? "通过" : "失败")}，模块={parsed.Module?.Name}，" +
                  $"例行程序={parsed.Module?.Routines.Count}，变量={parsed.Module?.Variables.Count}");
foreach (var error in parsed.Errors)
{
    Console.WriteLine($"  第 {error.Line} 行第 {error.Column} 列：{error.Message}");
}

if (!parsed.Success)
{
    return;
}

var options = new RwsClientOptions
{
    Host = host,
    Username = Environment.GetEnvironmentVariable("RWS_VC_USER") ?? "Default User",
    Password = Environment.GetEnvironmentVariable("RWS_VC_PASSWORD") ?? "robotics",
    AllowRapidWrite = true,
    AllowFileWrite = true
};
using var client = await RwsClient.ConnectAsync(options);

var validation = await client.ValidateOperationAsync(RwsOperationType.RapidWrite);
Console.WriteLine($"操作前检查：{(validation.Allowed ? "允许" : "拒绝")}");
foreach (var check in validation.Checks)
{
    Console.WriteLine($"  [{(check.Passed ? "通过" : check.IsWarning ? "警告" : "失败")}] {check.Name}: {check.Detail}");
}

if (!confirm)
{
    Console.WriteLine("未传入 --confirm，仅执行只读检查，不上传模块。");
    return;
}

var moduleName = parsed.Module?.Name ?? "MainModule";
var result = await client.UploadRapidModuleTransactionalAsync("T_ROB1", moduleName, source, replace: true);
Console.WriteLine($"上传结果：模块={result.ModuleName} 任务={result.Task} 大小={result.Size} " +
                  $"SHA256={result.Sha256} 已替换={result.Replaced} 已停止任务={result.TaskStopped} " +
                  $"已回滚={result.RolledBack} 消息={result.Message}");
