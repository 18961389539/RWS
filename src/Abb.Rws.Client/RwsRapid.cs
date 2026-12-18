using System.Security.Cryptography;
using System.Text;

namespace Abb.Rws.Client;

/// <summary>RAPID 只读接口：监控程序只注入该接口，避免误调用写入与启动接口。</summary>
public interface IRapidReader
{
    Task<IReadOnlyList<AbbTask>> GetTasksAsync(CancellationToken ct = default);

    Task<IReadOnlyList<RapidModuleInfo>> GetRapidModulesAsync(string task = "T_ROB1",
        CancellationToken ct = default);

    Task<RapidModuleInfo> GetRapidModuleAsync(string module, string task = "T_ROB1",
        CancellationToken ct = default);

    Task<string> GetRapidModuleTextAsync(string module, string task = "T_ROB1",
        CancellationToken ct = default);

    Task<IReadOnlyList<string>> GetRapidModuleRoutinesAsync(string module, string task = "T_ROB1",
        CancellationToken ct = default);

    Task<IReadOnlyList<RapidSymbol>> GetRapidSymbolsAsync(string task = "T_ROB1",
        bool persistentOnly = true, CancellationToken ct = default);

    Task<string> GetRapidVariableAsync(string symbol, string task = "T_ROB1",
        CancellationToken ct = default);

    Task<T> GetRapidVariableAsync<T>(string symbol, string task = "T_ROB1",
        CancellationToken ct = default);

    Task<ProgramPointerInfo> GetProgramPointerAsync(string task = "T_ROB1",
        CancellationToken ct = default);

    Task<IReadOnlyList<RapidBuildError>> GetBuildErrorsAsync(string task = "T_ROB1",
        CancellationToken ct = default);
}

/// <summary>RAPID 写入接口：变量、模块与程序指针修改。</summary>
public interface IRapidWriter
{
    Task SetRapidVariableAsync(string symbol, string value, string task = "T_ROB1",
        CancellationToken ct = default);

    Task SetRapidVariableAsync<T>(string symbol, T value, string task = "T_ROB1",
        CancellationToken ct = default);

    Task LoadModuleAsync(string modulePath, bool replace = false, string task = "T_ROB1",
        CancellationToken ct = default);

    Task UnloadModuleAsync(string module, string task = "T_ROB1", CancellationToken ct = default);

    Task SetModuleTextAsync(string module, string text, string task = "T_ROB1",
        CancellationToken ct = default);

    Task SetProgramPointerAsync(string module, string routine, bool userLevel = false,
        string task = "T_ROB1", CancellationToken ct = default);

    Task<RapidModuleUploadResult> UploadRapidModuleTransactionalAsync(string task, string moduleName,
        string sourceText, bool replace = true, CancellationToken ct = default);
}

/// <summary>RAPID 执行控制接口：启动、停止、重置程序指针与执行例行程序。</summary>
public interface IRapidExecutionController
{
    Task<RapidExecutionState> GetExecutionStateAsync(CancellationToken ct = default);

    Task StartAsync(string cycle = "asis", CancellationToken ct = default);

    Task StopAsync(CancellationToken ct = default);

    Task ResetProgramPointerAsync(CancellationToken ct = default);

    Task ExecuteRoutineAsync(string module, string routine, string task = "T_ROB1",
        CancellationToken ct = default);
}

/// <summary>事务式 RAPID 模块上传结果。</summary>
public sealed record RapidModuleUploadResult(
    string ModuleName,
    string Task,
    string TempPath,
    string Sha256,
    long Size,
    bool Replaced,
    bool TaskStopped,
    bool RolledBack,
    string? PreviousSource,
    string? Message = null);

public sealed partial class RwsClient : IRapidReader, IRapidWriter, IRapidExecutionController
{
    /// <summary>读取 RAPID 强类型变量（支持 num/bool/string/robtarget/jointtarget/speeddata/zonedata/tooldata/wobjdata/数组/记录）。</summary>
    public async Task<T> GetRapidVariableAsync<T>(string symbol, string task = "T_ROB1",
        CancellationToken ct = default)
    {
        var raw = await GetRapidVariableAsync(symbol, task, ct).ConfigureAwait(false);
        return RapidValueCodec.Deserialize<T>(raw);
    }

    /// <summary>写入 RAPID 强类型变量。</summary>
    public async Task SetRapidVariableAsync<T>(string symbol, T value, string task = "T_ROB1",
        CancellationToken ct = default)
    {
        var text = RapidValueCodec.Serialize(value);
        await SetRapidVariableAsync(symbol, text, task, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// 事务式上传并加载 RAPID 模块：
    /// 本地语法检查 → 上传临时文件 → 校验长度/哈希 → 停止任务 → 加载模块 → 验证状态与构建错误 → 失败恢复原模块。
    /// </summary>
    public async Task<RapidModuleUploadResult> UploadRapidModuleTransactionalAsync(string task,
        string moduleName, string sourceText, bool replace = true, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(task);
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceText);

        var parse = RapidSourceParser.Parse(sourceText);
        if (!parse.Success)
        {
            var reason = string.Join("；", parse.Errors.Select(error =>
                $"第 {error.Line} 行第 {error.Column} 列：{error.Message}"));
            throw new RwsOperationRejectedException($"RAPID 模块语法检查未通过：{reason}")
            {
                Operation = RwsOperationType.RapidWrite,
                Category = RwsErrorCategory.OperationRejected,
                Checks = [new RwsOperationCheck("RapidSyntax", false, reason)],
                SuggestedAction = "修正 RAPID 源码语法错误后重试",
                ControllerAddress = BaseUri
            };
        }

        var declaredName = parse.Module?.Name;
        if (!string.IsNullOrEmpty(declaredName) && !string.IsNullOrEmpty(moduleName) &&
            !string.Equals(declaredName, moduleName, StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException($"模块名不匹配：参数为 {moduleName}，源码声明为 {declaredName}", nameof(moduleName));
        }

        if (string.IsNullOrEmpty(moduleName))
        {
            moduleName = declaredName ?? throw new ArgumentException("缺少模块名", nameof(moduleName));
        }

        await EnsureOperationReadyAsync(RwsOperationType.FileWrite, ct).ConfigureAwait(false);
        await EnsureOperationReadyAsync(RwsOperationType.RapidWrite, ct).ConfigureAwait(false);

        string? previousSource = null;
        try
        {
            previousSource = await GetRapidModuleTextAsync(moduleName, task, ct).ConfigureAwait(false);
        }
        catch (RwsException ex) when (ex.HttpStatusCode is 404 or 405)
        {
            // 模块尚不存在
        }

        var bytes = Encoding.UTF8.GetBytes(sourceText);
        var sha256 = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
        var tempPath = $"$HOME/__rws_tx_{moduleName}_{Guid.NewGuid():N}.mod";
        var taskStopped = false;
        var loaded = false;

        try
        {
            await UploadFileAsync(tempPath, bytes, ct).ConfigureAwait(false);

            try
            {
                var metadata = await GetFileMetadataAsync(tempPath, ct).ConfigureAwait(false);
                if (metadata.Length is { } length && length != bytes.Length)
                {
                    throw RwsException.Create(RwsErrorCategory.Protocol,
                        $"上传文件长度校验失败：期望 {bytes.Length} 字节，控制器返回 {length} 字节",
                        resource: "fileservice/" + tempPath, method: "PUT", address: BaseUri, isRetryable: false);
                }
            }
            catch (RwsException ex) when (ex.HttpStatusCode is 404 or 405)
            {
                // 部分版本不提供父目录列表，跳过长度复核
            }

            RapidExecutionState execution;
            try
            {
                execution = await GetExecutionStateAsync(ct).ConfigureAwait(false);
            }
            catch (RwsException)
            {
                execution = new RapidExecutionState("stopped", "forever");
            }

            if (!execution.CtrlExecState.Equals("stopped", StringComparison.OrdinalIgnoreCase))
            {
                await StopAsync(ct).ConfigureAwait(false);
                taskStopped = true;
                await WaitForExecutionStateAsync("stopped", TimeSpan.FromSeconds(10), ct).ConfigureAwait(false);
            }

            await LoadModuleAsync(tempPath, replace, task, ct).ConfigureAwait(false);
            loaded = true;

            await GetRapidModuleAsync(moduleName, task, ct).ConfigureAwait(false);
            var buildErrors = await GetBuildErrorsAsync(task, ct).ConfigureAwait(false);
            var moduleErrors = buildErrors
                .Where(error => string.Equals(error.ModuleName, moduleName, StringComparison.OrdinalIgnoreCase))
                .ToList();
            if (moduleErrors.Count > 0)
            {
                var message = $"模块 {moduleName} 加载后存在错误：" +
                              string.Join("；", moduleErrors.Select(error => $"第 {error.Row} 行：{error.Error}"));
                throw RwsException.Create(RwsErrorCategory.Controller, message,
                    resource: $"rw/rapid/tasks/{task}/program/builderror", method: "GET",
                    address: BaseUri, isRetryable: false);
            }

            RecordAudit("Rapid", "UploadModule", $"{task}/{moduleName}", true,
                $"sha256={sha256} size={bytes.Length}");
            return new RapidModuleUploadResult(moduleName, task, tempPath, sha256, bytes.Length, replace,
                taskStopped, false, previousSource, "模块已加载");
        }
        catch (Exception ex)
        {
            var rolledBack = false;
            try
            {
                if (previousSource is not null)
                {
                    await SetModuleTextAsync(moduleName, previousSource, task, CancellationToken.None)
                        .ConfigureAwait(false);
                    rolledBack = true;
                }
                else if (loaded)
                {
                    await UnloadModuleAsync(moduleName, task, CancellationToken.None).ConfigureAwait(false);
                    rolledBack = true;
                }
            }
            catch
            {
                // 恢复失败时保留原始异常，调用方可通过 Data["RolledBack"] 判断
            }

            RecordAudit("Rapid", "UploadModule", $"{task}/{moduleName}", false,
                $"{RwsSecretRedactor.Redact(ex.Message)} rolledBack={rolledBack}");
            if (ex is RwsException rws)
            {
                rws.Data["RolledBack"] = rolledBack;
                rws.Data["PreviousSource"] = previousSource;
            }

            throw;
        }
        finally
        {
            try
            {
                await DeleteFileAsync(tempPath, CancellationToken.None).ConfigureAwait(false);
            }
            catch
            {
                // 临时文件清理失败不影响主流程
            }
        }
    }

    /// <summary>事务式上传并加载 RAPID 模块（从流读取 UTF-8 源码）。</summary>
    public async Task<RapidModuleUploadResult> UploadRapidModuleTransactionalAsync(string task,
        string moduleName, Stream source, bool replace = true, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        using var reader = new StreamReader(source, Encoding.UTF8, detectEncodingFromByteOrderMarks: true,
            leaveOpen: true);
        var text = await reader.ReadToEndAsync(ct).ConfigureAwait(false);
        return await UploadRapidModuleTransactionalAsync(task, moduleName, text, replace, ct).ConfigureAwait(false);
    }

    private async Task WaitForExecutionStateAsync(string expected, TimeSpan timeout, CancellationToken ct)
    {
        var deadline = DateTimeOffset.UtcNow + timeout;
        while (DateTimeOffset.UtcNow < deadline)
        {
            try
            {
                var state = await GetExecutionStateAsync(ct).ConfigureAwait(false);
                if (state.CtrlExecState.Equals(expected, StringComparison.OrdinalIgnoreCase))
                {
                    return;
                }
            }
            catch (RwsException)
            {
            }

            await Task.Delay(TimeSpan.FromMilliseconds(300), ct).ConfigureAwait(false);
        }
    }
}
