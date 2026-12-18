using System.Globalization;

namespace Abb.Rws.Client;

public sealed partial class RwsClient
{
    /// <summary>列出任务中的 RAPID 模块。</summary>
    public async Task<IReadOnlyList<RapidModuleInfo>> GetRapidModulesAsync(string task = "T_ROB1",
        CancellationToken ct = default)
    {
        var resource = IsRws2Family
            ? $"rw/rapid/tasks/{Escape(task)}/modules"
            : $"rw/rapid/modules?task={Escape(task)}";
        var result = await _protocol.GetAsync(resource, ct).ConfigureAwait(false);
        return result.Items
            .Where(item => item.Value("name") is not null || item.Value("modname") is not null)
            .Select(ParseModule)
            .ToList();
    }

    /// <summary>读取单个模块的详细信息。</summary>
    public async Task<RapidModuleInfo> GetRapidModuleAsync(string module, string task = "T_ROB1",
        CancellationToken ct = default)
    {
        var resource = IsRws2Family
            ? $"rw/rapid/tasks/{Escape(task)}/modules/{Escape(module)}"
            : $"rw/rapid/modules/{Escape(module)}?task={Escape(task)}";
        var result = await _protocol.GetAsync(resource, ct).ConfigureAwait(false);
        var item = result.Items.LastOrDefault(i => i.Value("modname") is not null || i.Value("filename") is not null)
                   ?? result.First();
        return ParseModule(item);
    }

    /// <summary>读取模块源代码文本。</summary>
    public async Task<string> GetRapidModuleTextAsync(string module, string task = "T_ROB1",
        CancellationToken ct = default)
    {
        var resource = IsRws2Family
            ? $"rw/rapid/tasks/{Escape(task)}/modules/{Escape(module)}/text"
            : $"rw/rapid/modules/{Escape(module)}?task={Escape(task)}&resource=module-text";
        var result = await _protocol.GetAsync(resource, ct).ConfigureAwait(false);
        var item = result.Items.FirstOrDefault(i => i.Value("module-text") is not null) ?? result.First();
        return item.Value("module-text") ?? item.Value("text") ?? string.Empty;
    }

    /// <summary>列出模块中的例行程序（PROC/FUNC/TRAP）。</summary>
    public async Task<IReadOnlyList<string>> GetRapidModuleRoutinesAsync(string module, string task = "T_ROB1",
        CancellationToken ct = default)
    {
        var form = new Dictionary<string, string>
        {
            ["view"] = "block",
            ["vartyp"] = "any",
            ["blockurl"] = $"RAPID/{task}/{module}",
            ["symtyp"] = "any",
            ["recursive"] = "FALSE",
            ["skipshared"] = "FALSE",
            ["onlyused"] = "FALSE",
            ["stack"] = "0",
            ["posl"] = "0",
            ["posc"] = "0"
        };

        var resource = IsRws2Family
            ? "rw/rapid/symbols/search"
            : "rw/rapid/symbols?action=search-symbols";
        var result = await _protocol.PostAsync(resource, form, ct).ConfigureAwait(false);
        return result.Items
            .Where(item => item.Value("symtyp") is "prc" or "fun" or "trp")
            .Select(item => item.Value("name") ?? item.Title ?? string.Empty)
            .Where(name => name.Length > 0)
            .ToList();
    }

    /// <summary>读取程序指针。</summary>
    public async Task<ProgramPointerInfo> GetProgramPointerAsync(string task = "T_ROB1",
        CancellationToken ct = default)
    {
        var result = await _protocol.GetAsync($"rw/rapid/tasks/{Escape(task)}/pcp", ct).ConfigureAwait(false);
        var item = result.Items.FirstOrDefault(i => i.Title == "progpointer") ?? result.First();
        return new ProgramPointerInfo(
            item.Value("modulename") ?? item.Value("modulemame"),
            item.Value("routinename"),
            item.Value("beginposition") ?? item.Value("begposition"),
            item.Value("endposition"),
            ParseUInt(item.Value("changecount")));
    }

    /// <summary>读取程序的构建/语法错误。</summary>
    public async Task<IReadOnlyList<RapidBuildError>> GetBuildErrorsAsync(string task = "T_ROB1",
        CancellationToken ct = default)
    {
        var result = await _protocol
            .GetAsync($"rw/rapid/tasks/{Escape(task)}/program/builderror", ct).ConfigureAwait(false);
        return result.Items.Select(item => new RapidBuildError(
            item.Value("module-name") ?? item.Value("modulename") ?? item.Value("module") ?? string.Empty,
            ParseInt(item.Value("row")),
            ParseInt(item.Value("column") ?? item.Value("col")),
            item.Value("error") ?? item.Value("text") ?? string.Empty)).ToList();
    }

    /// <summary>按 URL 执行例行程序（RWS 2.0）。需要 RapidStart 授权。</summary>
    public async Task ExecuteRoutineAsync(string module, string routine, string task = "T_ROB1",
        CancellationToken ct = default)
    {
        if (!IsRws2Family)
        {
            throw new NotSupportedException("routine-from-url 仅在 RWS 2.0 上受支持");
        }

        await EnsureOperationReadyAsync(RwsOperationType.RapidStart, ct).ConfigureAwait(false);
        var form = new Dictionary<string, string>
        {
            ["routineurl"] = $"/RAPID/{task}/{module}/{routine}",
            ["userlevel"] = "false"
        };
        await _protocol.PostAsync($"rw/rapid/tasks/{Escape(task)}/pcp/routine-from-url", form, ct)
            .ConfigureAwait(false);
    }

    /// <summary>激活任务。需要 RapidWrite 授权。</summary>
    public async Task ActivateTaskAsync(string task, CancellationToken ct = default)
    {
        await EnsureOperationReadyAsync(RwsOperationType.RapidWrite, ct).ConfigureAwait(false);
        var resource = IsRws2Family
            ? $"rw/rapid/tasks/{Escape(task)}/activate"
            : $"rw/rapid/tasks/{Escape(task)}?action=activate";
        await _protocol.PostAsync(resource, null, ct).ConfigureAwait(false);
    }

    /// <summary>停用任务。需要 RapidWrite 授权。</summary>
    public async Task DeactivateTaskAsync(string task, CancellationToken ct = default)
    {
        await EnsureOperationReadyAsync(RwsOperationType.RapidWrite, ct).ConfigureAwait(false);
        var resource = IsRws2Family
            ? $"rw/rapid/tasks/{Escape(task)}/deactivate"
            : $"rw/rapid/tasks/{Escape(task)}?action=deactivate";
        await _protocol.PostAsync(resource, null, ct).ConfigureAwait(false);
    }

    /// <summary>加载单个模块。需要 Edit 控制权。</summary>
    public async Task LoadModuleAsync(string modulePath, bool replace = false, string task = "T_ROB1",
        CancellationToken ct = default)
    {
        await EnsureOperationReadyAsync(RwsOperationType.RapidWrite, ct).ConfigureAwait(false);
        if (IsRws2Family && modulePath.StartsWith('$'))
        {
            modulePath = modulePath[1..];
        }

        var form = new Dictionary<string, string>
        {
            ["modulepath"] = modulePath,
            ["replace"] = replace ? "true" : "false"
        };
        var resource = IsRws2Family
            ? $"rw/rapid/tasks/{Escape(task)}/loadmod"
            : $"rw/rapid/tasks/{Escape(task)}?action=loadmod";
        await _protocol.PostAsync(resource, form, ct).ConfigureAwait(false);
    }

    /// <summary>卸载模块。需要 Edit 控制权。</summary>
    public async Task UnloadModuleAsync(string module, string task = "T_ROB1", CancellationToken ct = default)
    {
        await EnsureOperationReadyAsync(RwsOperationType.RapidWrite, ct).ConfigureAwait(false);
        var form = new Dictionary<string, string> { ["module"] = module };
        var resource = IsRws2Family
            ? $"rw/rapid/tasks/{Escape(task)}/unloadmod"
            : $"rw/rapid/tasks/{Escape(task)}?action=unloadmod";
        await _protocol.PostAsync(resource, form, ct).ConfigureAwait(false);
    }

    /// <summary>保存模块到控制器磁盘。需要 Edit 控制权。</summary>
    public async Task SaveModuleAsync(string module, string path, string task = "T_ROB1",
        CancellationToken ct = default)
    {
        await EnsureOperationReadyAsync(RwsOperationType.RapidWrite, ct).ConfigureAwait(false);
        var form = new Dictionary<string, string>
        {
            ["name"] = module,
            ["path"] = path
        };
        var resource = IsRws2Family
            ? $"rw/rapid/tasks/{Escape(task)}/modules/{Escape(module)}/save"
            : $"rw/rapid/modules/{Escape(module)}?task={Escape(task)}&action=save";
        await _protocol.PostAsync(resource, form, ct).ConfigureAwait(false);
    }

    /// <summary>替换模块源代码。需要 Edit 控制权。</summary>
    public async Task SetModuleTextAsync(string module, string text, string task = "T_ROB1",
        CancellationToken ct = default)
    {
        await EnsureOperationReadyAsync(RwsOperationType.RapidWrite, ct).ConfigureAwait(false);
        var form = new Dictionary<string, string>
        {
            ["task"] = task,
            ["text"] = text
        };
        var resource = IsRws2Family
            ? $"rw/rapid/tasks/{Escape(task)}/modules/{Escape(module)}/text"
            : $"rw/rapid/modules/{Escape(module)}?task={Escape(task)}&action=set-module-text";
        await _protocol.PostAsync(resource, form, ct).ConfigureAwait(false);
    }

    /// <summary>加载 RAPID 程序文件。需要 Edit 控制权。</summary>
    public async Task LoadProgramAsync(string programPath, string loadMode = "replace", string task = "T_ROB1",
        CancellationToken ct = default)
    {
        await EnsureOperationReadyAsync(RwsOperationType.RapidWrite, ct).ConfigureAwait(false);
        var form = new Dictionary<string, string>
        {
            ["progpath"] = programPath,
            ["loadmode"] = loadMode
        };
        var resource = IsRws2Family
            ? $"rw/rapid/tasks/{Escape(task)}/program/load"
            : $"rw/rapid/tasks/{Escape(task)}/program?action=loadprog";
        await _protocol.PostAsync(resource, form, ct).ConfigureAwait(false);
    }

    /// <summary>卸载任务程序。需要 Edit 控制权。</summary>
    public async Task UnloadProgramAsync(string task = "T_ROB1", CancellationToken ct = default)
    {
        await EnsureOperationReadyAsync(RwsOperationType.RapidWrite, ct).ConfigureAwait(false);
        var resource = IsRws2Family
            ? $"rw/rapid/tasks/{Escape(task)}/program/unload"
            : $"rw/rapid/tasks/{Escape(task)}/program?action=unloadprog";
        await _protocol.PostAsync(resource, null, ct).ConfigureAwait(false);
    }

    /// <summary>保存任务程序。需要 Edit 控制权。</summary>
    public async Task SaveProgramAsync(string path, string task = "T_ROB1", CancellationToken ct = default)
    {
        await EnsureOperationReadyAsync(RwsOperationType.RapidWrite, ct).ConfigureAwait(false);
        var form = new Dictionary<string, string> { ["path"] = path };
        var resource = IsRws2Family
            ? $"rw/rapid/tasks/{Escape(task)}/program/save"
            : $"rw/rapid/tasks/{Escape(task)}/program?action=save";
        await _protocol.PostAsync(resource, form, ct).ConfigureAwait(false);
    }

    /// <summary>重置任务程序指针（RWS 2.0）。</summary>
    public async Task ResetTaskProgramPointerAsync(string task = "T_ROB1", CancellationToken ct = default)
    {
        if (!IsRws2Family)
        {
            throw new NotSupportedException("任务级程序指针重置仅在 RWS 2.0 上受支持");
        }

        await EnsureOperationReadyAsync(RwsOperationType.RapidWrite, ct).ConfigureAwait(false);
        await _protocol.PostAsync($"rw/rapid/tasks/{Escape(task)}/pcp/reset", null, ct).ConfigureAwait(false);
    }

    private static RapidModuleInfo ParseModule(Internal.RwsItem item)
    {
        var name = item.Value("name") ?? item.Value("modname") ?? item.Title ?? string.Empty;
        if (name.Contains('/'))
        {
            name = name[(name.LastIndexOf('/') + 1)..];
        }

        return new RapidModuleInfo(
            name,
            item.Value("type") ?? item.Value("attribute") ?? string.Empty,
            item.Value("filename"),
            item.Value("attribute"));
    }

    private static uint ParseUInt(string? text) =>
        uint.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) ? value : 0;
}
