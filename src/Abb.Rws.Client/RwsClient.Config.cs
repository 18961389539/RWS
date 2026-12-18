using System.Xml.Linq;

namespace Abb.Rws.Client;

public sealed partial class RwsClient
{
    /// <summary>列出 CFG 域（EIO/MOC/PROC/SIO/SYS 等）。</summary>
    public async Task<IReadOnlyList<string>> GetCfgDomainsAsync(CancellationToken ct = default)
    {
        var result = await _protocol.GetAsync("rw/cfg", ct).ConfigureAwait(false);
        return result.Items.Select(item => item.Title ?? item.Value("name") ?? string.Empty)
            .Where(name => name.Length > 0).ToList();
    }

    /// <summary>列出域下的配置类型。</summary>
    public async Task<IReadOnlyList<string>> GetCfgTypesAsync(string domain, CancellationToken ct = default)
    {
        var result = await _protocol.GetAsync($"rw/cfg/{Escape(domain)}", ct).ConfigureAwait(false);
        return result.Items.Select(item => item.Title ?? item.Value("name") ?? string.Empty)
            .Where(name => name.Length > 0).ToList();
    }

    /// <summary>读取配置类型的属性数和实例数。</summary>
    public async Task<CfgTypeInfo> GetCfgTypeAsync(string domain, string type, CancellationToken ct = default)
    {
        var result = await _protocol.GetAsync($"rw/cfg/{Escape(domain)}/{Escape(type)}", ct)
            .ConfigureAwait(false);
        var item = result.First();
        return new CfgTypeInfo(
            type,
            ParseInt(item.Value("cfg-no-of-attributes")),
            ParseInt(item.Value("cfg-no-of-instances")));
    }

    /// <summary>列出配置实例名称。</summary>
    public async Task<IReadOnlyList<string>> GetCfgInstancesAsync(string domain, string type,
        CancellationToken ct = default)
    {
        var result = await _protocol
            .GetAsync($"rw/cfg/{Escape(domain)}/{Escape(type)}/instances", ct).ConfigureAwait(false);
        return result.Items.Select(item => item.Title ?? item.Value("name") ?? string.Empty)
            .Where(name => name.Length > 0).ToList();
    }

    /// <summary>读取配置实例的属性值。</summary>
    public async Task<IReadOnlyDictionary<string, string>> GetCfgInstanceAsync(string domain, string type,
        string instance, CancellationToken ct = default)
    {
        if (Version == RwsProtocolVersion.Rws1)
        {
            // RWS 1.0 没有单实例资源，读取列表后按 _title 过滤
            var list = await _protocol.GetAsync($"rw/cfg/{Escape(domain)}/{Escape(type)}/instances", ct)
                .ConfigureAwait(false);
            var entry = list.Items.FirstOrDefault(i => i.Title == instance) ?? list.First();
            return entry.Values
                .Where(pair => !pair.Key.StartsWith('_') && pair.Key is not "rdonly" and not "instanceid")
                .ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.OrdinalIgnoreCase);
        }

        var result = await _protocol
            .GetAsync($"rw/cfg/{Escape(domain)}/{Escape(type)}/instances/{Escape(instance)}", ct)
            .ConfigureAwait(false);

        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (!string.IsNullOrEmpty(result.RawBody))
        {
            try
            {
                var document = XDocument.Parse(result.RawBody);
                foreach (var li in document.Descendants()
                             .Where(e => e.Name.LocalName == "li" &&
                                         e.Attribute("class")?.Value is "cfg-ia-t" or "cfg-ia"))
                {
                    var name = li.Attribute("title")?.Value;
                    var value = li.Elements()
                        .FirstOrDefault(e => e.Name.LocalName == "span" &&
                                             e.Attribute("class")?.Value == "value")?.Value;
                    if (!string.IsNullOrEmpty(name) && value is not null)
                    {
                        values[name] = value.Trim();
                    }
                }
            }
            catch
            {
                // 退回通用解析
            }
        }

        if (values.Count == 0 && result.Items.Count > 0)
        {
            foreach (var pair in result.First().Values)
            {
                if (!pair.Key.StartsWith('_') && pair.Key is not "rdonly" and not "instanceid")
                {
                    values[pair.Key] = pair.Value;
                }
            }
        }

        return values;
    }

    /// <summary>更新配置实例属性。需要 Edit 控制权与 ConfigWrite 授权；RWS 2.0 使用 CfgFormEncoder 编码特殊字符。</summary>
    public async Task SetCfgInstanceAsync(string domain, string type, string instance,
        IReadOnlyDictionary<string, string> attributes, CancellationToken ct = default)
    {
        await EnsureOperationReadyAsync(RwsOperationType.ConfigWrite, ct).ConfigureAwait(false);
        var resource = $"rw/cfg/{Escape(domain)}/{Escape(type)}/instances/{Escape(instance)}";
        if (IsRws2Family)
        {
            var body = CfgFormEncoder.BuildRws2Body(attributes);
            await _protocol.PostRawAsync(resource, body, ct).ConfigureAwait(false);
        }
        else
        {
            await _protocol.PostAsync($"{resource}?action=set", attributes, ct).ConfigureAwait(false);
        }

        RecordAudit("Cfg", "SetInstance", $"{domain}/{type}/{instance}", true);
    }

    /// <summary>创建配置实例（使用默认属性）。需要 Edit 控制权与 ConfigWrite 授权。</summary>
    public async Task CreateCfgInstanceAsync(string domain, string type, string instance,
        CancellationToken ct = default)
    {
        await EnsureOperationReadyAsync(RwsOperationType.ConfigWrite, ct).ConfigureAwait(false);
        if (IsRws2Family)
        {
            var body = $"name={CfgFormEncoder.Encode(instance)}";
            await _protocol.PostRawAsync(
                $"rw/cfg/{Escape(domain)}/{Escape(type)}/instances/create-default", body, ct)
                .ConfigureAwait(false);
        }
        else
        {
            var form = new Dictionary<string, string> { ["name"] = instance };
            await _protocol.PostAsync(
                $"rw/cfg/{Escape(domain)}/{Escape(type)}/instances?action=create-default", form, ct)
                .ConfigureAwait(false);
        }

        RecordAudit("Cfg", "CreateInstance", $"{domain}/{type}/{instance}", true);
    }

    /// <summary>删除配置实例。需要 Edit 控制权与 ConfigWrite 授权。</summary>
    public async Task DeleteCfgInstanceAsync(string domain, string type, string instance,
        CancellationToken ct = default)
    {
        await EnsureOperationReadyAsync(RwsOperationType.ConfigWrite, ct).ConfigureAwait(false);
        await _protocol.DeleteAsync($"rw/cfg/{Escape(domain)}/{Escape(type)}/instances/{Escape(instance)}", ct)
            .ConfigureAwait(false);
        RecordAudit("Cfg", "DeleteInstance", $"{domain}/{type}/{instance}", true);
    }

    /// <summary>保存整个 CFG 域到文件。需要 ConfigWrite 授权。</summary>
    public async Task SaveCfgDomainAsync(string domain, string filePath, CancellationToken ct = default)
    {
        await EnsureOperationReadyAsync(RwsOperationType.ConfigWrite, ct).ConfigureAwait(false);
        var form = new Dictionary<string, string> { ["filepath"] = filePath };
        var resource = IsRws2Family
            ? $"rw/cfg/{Escape(domain)}/saveas"
            : $"rw/cfg/{Escape(domain)}?action=saveas";
        await _protocol.PostAsync(resource, form, ct).ConfigureAwait(false);
    }

    /// <summary>加载 CFG 文件。需要 ConfigWrite 授权。</summary>
    public async Task LoadCfgFileAsync(string filePath, string action = "replace",
        CancellationToken ct = default)
    {
        await EnsureOperationReadyAsync(RwsOperationType.ConfigWrite, ct).ConfigureAwait(false);
        var form = new Dictionary<string, string>
        {
            ["filepath"] = filePath,
            ["action-type"] = action
        };
        var resource = IsRws2Family
            ? "rw/cfg/load"
            : "rw/cfg?action=load";
        await _protocol.PostAsync(resource, form, ct).ConfigureAwait(false);
        RecordAudit("Cfg", "LoadFile", filePath, true, $"action={action}");
    }

    /// <summary>校验 CFG 文件（不写入）。</summary>
    public async Task ValidateCfgFileAsync(string filePath, string action = "add",
        CancellationToken ct = default)
    {
        var form = new Dictionary<string, string>
        {
            ["filepath"] = filePath,
            ["action-type"] = action
        };
        var resource = IsRws2Family
            ? "rw/cfg/validate"
            : "rw/cfg?action=validate";
        await _protocol.PostAsync(resource, form, ct).ConfigureAwait(false);
    }
}
