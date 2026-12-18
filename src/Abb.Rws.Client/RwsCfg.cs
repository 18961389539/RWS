using System.Globalization;
using System.Text;

namespace Abb.Rws.Client;

/// <summary>CFG 属性定义。</summary>
public sealed record CfgAttributeDefinition(
    string Name,
    string DataType,
    bool IsReadOnly = false,
    string? Description = null);

/// <summary>CFG 实例（名称 + 属性值）。</summary>
public sealed record CfgInstance(
    string Name,
    IReadOnlyDictionary<string, string> Attributes,
    IReadOnlyDictionary<string, string>? RawValues = null);

/// <summary>CFG 类型模式：属性集合、实例集合与控制器统计。</summary>
public sealed record CfgSchema(
    string Domain,
    string Type,
    int AttributeCount,
    int InstanceCount,
    IReadOnlyList<CfgAttributeDefinition> Attributes,
    IReadOnlyList<CfgInstance> Instances);

/// <summary>CFG 变更类型。</summary>
public enum CfgChangeKind
{
    Added,
    Removed,
    Modified
}

/// <summary>单条 CFG 变更。</summary>
public sealed record CfgChange(
    CfgChangeKind Kind,
    string Domain,
    string Type,
    string Instance,
    string? Attribute,
    string? OldValue,
    string? NewValue,
    bool RequiresRestart,
    bool RequiresSave);

/// <summary>CFG 差异预览结果。</summary>
public sealed record CfgChangeSet(
    string Domain,
    string Type,
    IReadOnlyList<CfgChange> Changes,
    int AddedInstances,
    int RemovedInstances,
    int ModifiedInstances,
    int ModifiedAttributes)
{
    public bool HasChanges => Changes.Count > 0;

    public bool RequiresRestart => Changes.Any(change => change.RequiresRestart);

    public bool RequiresSave => Changes.Any(change => change.RequiresSave);
}

/// <summary>事务式 CFG 应用结果。</summary>
public sealed record CfgApplyResult(
    bool Success,
    bool Applied,
    bool RolledBack,
    string? BackupPath,
    CfgChangeSet Changes,
    string? Message,
    Exception? Error = null);

/// <summary>
/// CFG 表单编码器：对属性名与值进行 UTF-8 百分号编码，正确处理
/// &amp;、=、[、]、逗号、中文、换行等特殊字符，并生成 RWS 2.0 的 key=[value,1] 表单。
/// </summary>
public static class CfgFormEncoder
{
    private const string Unreserved = "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789-._~";

    /// <summary>百分号编码属性值（UTF-8）。</summary>
    public static string Encode(string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return string.Empty;
        }

        var builder = new StringBuilder(value.Length * 2);
        foreach (var b in Encoding.UTF8.GetBytes(value))
        {
            var ch = (char)b;
            if (b < 128 && Unreserved.Contains(ch))
            {
                builder.Append(ch);
            }
            else
            {
                builder.Append('%').Append(b.ToString("X2", CultureInfo.InvariantCulture));
            }
        }

        return builder.ToString();
    }

    /// <summary>解码百分号编码的属性值。</summary>
    public static string Decode(string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return string.Empty;
        }

        var bytes = new List<byte>(value.Length);
        for (var i = 0; i < value.Length; i++)
        {
            if (value[i] == '%' && i + 2 < value.Length &&
                byte.TryParse(value.AsSpan(i + 1, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture,
                    out var parsed))
            {
                bytes.Add(parsed);
                i += 2;
            }
            else
            {
                bytes.AddRange(Encoding.UTF8.GetBytes(value[i].ToString()));
            }
        }

        return Encoding.UTF8.GetString(bytes.ToArray());
    }

    /// <summary>生成 RWS 2.0 CFG 更新表单：key=[encodedValue,1]&amp;...。</summary>
    public static string BuildRws2Body(IReadOnlyDictionary<string, string> attributes)
    {
        ArgumentNullException.ThrowIfNull(attributes);
        return string.Join('&', attributes.Select(pair =>
            $"{Encode(pair.Key)}=[{Encode(pair.Value)},1]"));
    }
}

public sealed partial class RwsClient
{
    /// <summary>读取 CFG 类型模式：基于类型统计与实例数据推断属性集合。</summary>
    public async Task<CfgSchema> GetCfgSchemaAsync(string domain, string type,
        CancellationToken ct = default)
    {
        var info = await GetCfgTypeAsync(domain, type, ct).ConfigureAwait(false);
        var names = await GetCfgInstancesAsync(domain, type, ct).ConfigureAwait(false);
        var instances = new List<CfgInstance>();
        var attributeNames = new List<string>();
        var attributeTypes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        foreach (var name in names)
        {
            var attributes = await GetCfgInstanceAsync(domain, type, name, ct).ConfigureAwait(false);
            foreach (var pair in attributes)
            {
                if (!attributeNames.Contains(pair.Key, StringComparer.OrdinalIgnoreCase))
                {
                    attributeNames.Add(pair.Key);
                    attributeTypes[pair.Key] = InferCfgDataType(pair.Value);
                }
            }

            instances.Add(new CfgInstance(name, attributes));
        }

        var definitions = attributeNames
            .Select(name => new CfgAttributeDefinition(name, attributeTypes[name]))
            .ToList();
        return new CfgSchema(domain, type, info.AttributeCount > 0 ? info.AttributeCount : definitions.Count,
            info.InstanceCount > 0 ? info.InstanceCount : instances.Count, definitions, instances);
    }

    /// <summary>读取单个 CFG 实例模型。</summary>
    public async Task<CfgInstance> GetCfgInstanceModelAsync(string domain, string type, string instance,
        CancellationToken ct = default)
    {
        var attributes = await GetCfgInstanceAsync(domain, type, instance, ct).ConfigureAwait(false);
        return new CfgInstance(instance, attributes);
    }

    /// <summary>预览单个实例属性变更的差异。</summary>
    public async Task<CfgChangeSet> PreviewCfgChangeAsync(string domain, string type, string instance,
        IReadOnlyDictionary<string, string> newAttributes, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(newAttributes);
        IReadOnlyDictionary<string, string> current;
        try
        {
            current = await GetCfgInstanceAsync(domain, type, instance, ct).ConfigureAwait(false);
        }
        catch (RwsException ex) when (ex.HttpStatusCode == 404)
        {
            current = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        }

        var changes = new List<CfgChange>();
        if (current.Count == 0)
        {
            foreach (var pair in newAttributes)
            {
                changes.Add(new CfgChange(CfgChangeKind.Added, domain, type, instance, pair.Key, null,
                    pair.Value, RequiresRestart: true, RequiresSave: true));
            }
        }
        else
        {
            foreach (var pair in newAttributes)
            {
                current.TryGetValue(pair.Key, out var oldValue);
                if (oldValue is null)
                {
                    changes.Add(new CfgChange(CfgChangeKind.Added, domain, type, instance, pair.Key, null,
                        pair.Value, RequiresRestart: true, RequiresSave: true));
                }
                else if (!string.Equals(oldValue, pair.Value, StringComparison.Ordinal))
                {
                    changes.Add(new CfgChange(CfgChangeKind.Modified, domain, type, instance, pair.Key,
                        oldValue, pair.Value, RequiresRestart: true, RequiresSave: true));
                }
            }
        }

        return SummarizeCfgChanges(domain, type, changes);
    }

    /// <summary>
    /// 对比期望的 CFG 实例集合与当前控制器配置，返回新增/删除/修改的属性级差异预览。
    /// </summary>
    public async Task<CfgChangeSet> CompareCfgAsync(string domain, string type,
        IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>> desiredInstances,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(desiredInstances);
        var schema = await GetCfgSchemaAsync(domain, type, ct).ConfigureAwait(false);
        var current = schema.Instances.ToDictionary(item => item.Name, item => item.Attributes,
            StringComparer.OrdinalIgnoreCase);
        var changes = new List<CfgChange>();

        foreach (var desired in desiredInstances)
        {
            if (!current.TryGetValue(desired.Key, out var existing))
            {
                changes.Add(new CfgChange(CfgChangeKind.Added, domain, type, desired.Key, null, null,
                    string.Join(";", desired.Value.Select(p => $"{p.Key}={p.Value}")),
                    RequiresRestart: true, RequiresSave: true));
                foreach (var attribute in desired.Value)
                {
                    changes.Add(new CfgChange(CfgChangeKind.Added, domain, type, desired.Key, attribute.Key,
                        null, attribute.Value, RequiresRestart: true, RequiresSave: true));
                }

                continue;
            }

            foreach (var attribute in desired.Value)
            {
                existing.TryGetValue(attribute.Key, out var oldValue);
                if (oldValue is null)
                {
                    changes.Add(new CfgChange(CfgChangeKind.Added, domain, type, desired.Key, attribute.Key,
                        null, attribute.Value, RequiresRestart: true, RequiresSave: true));
                }
                else if (!string.Equals(oldValue, attribute.Value, StringComparison.Ordinal))
                {
                    changes.Add(new CfgChange(CfgChangeKind.Modified, domain, type, desired.Key, attribute.Key,
                        oldValue, attribute.Value, RequiresRestart: true, RequiresSave: true));
                }
            }
        }

        foreach (var existing in current)
        {
            if (!desiredInstances.ContainsKey(existing.Key))
            {
                changes.Add(new CfgChange(CfgChangeKind.Removed, domain, type, existing.Key, null,
                    string.Join(";", existing.Value.Select(p => $"{p.Key}={p.Value}")), null,
                    RequiresRestart: true, RequiresSave: true));
            }
        }

        return SummarizeCfgChanges(domain, type, changes);
    }

    /// <summary>
    /// 事务式应用 CFG 变更：自动保存当前域 → 应用新增/修改/删除 → 失败时加载备份回滚。
    /// 需要 ConfigWrite 授权与 confirmChanges=true。
    /// </summary>
    public async Task<CfgApplyResult> ApplyCfgChangesTransactionalAsync(string domain, string type,
        IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>> desiredInstances,
        bool confirmChanges = false, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(desiredInstances);
        if (!confirmChanges)
        {
            throw new RwsOperationRejectedException("应用 CFG 变更需要显式设置 confirmChanges=true")
            {
                Operation = RwsOperationType.ConfigWrite,
                Category = RwsErrorCategory.OperationRejected,
                IsRetryable = false,
                ControllerAddress = BaseUri
            };
        }

        await EnsureOperationReadyAsync(RwsOperationType.ConfigWrite, ct).ConfigureAwait(false);
        var changes = await CompareCfgAsync(domain, type, desiredInstances, ct).ConfigureAwait(false);
        if (!changes.HasChanges)
        {
            return new CfgApplyResult(true, false, false, null, changes, "没有需要应用的变更");
        }

        var backupPath = $"$HOME/__rws_cfg_bak_{Escape(domain)}_{Escape(type)}_{Guid.NewGuid():N}.cfg";
        try
        {
            await SaveCfgDomainAsync(domain, backupPath, ct).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            RecordAudit("Cfg", "Apply", $"{domain}/{type}", false, $"备份失败：{ex.Message}");
            return new CfgApplyResult(false, false, false, null, changes,
                $"保存 CFG 备份失败：{RwsSecretRedactor.Redact(ex.Message)}", ex);
        }

        try
        {
            foreach (var instance in desiredInstances)
            {
                ct.ThrowIfCancellationRequested();
                var instanceChanges = changes.Changes
                    .Where(change => change.Instance.Equals(instance.Key, StringComparison.OrdinalIgnoreCase))
                    .ToList();
                if (instanceChanges.Any(change => change.Kind == CfgChangeKind.Removed))
                {
                    await DeleteCfgInstanceAsync(domain, type, instance.Key, ct).ConfigureAwait(false);
                    continue;
                }

                var isNew = instanceChanges.Any(change =>
                    change.Kind == CfgChangeKind.Added && change.Attribute is null);
                if (isNew)
                {
                    await CreateCfgInstanceAsync(domain, type, instance.Key, ct).ConfigureAwait(false);
                }

                if (instanceChanges.Count > 0)
                {
                    await SetCfgInstanceAsync(domain, type, instance.Key, instance.Value, ct)
                        .ConfigureAwait(false);
                }
            }

            foreach (var change in changes.Changes.Where(change => change.Kind == CfgChangeKind.Removed))
            {
                ct.ThrowIfCancellationRequested();
                await DeleteCfgInstanceAsync(domain, type, change.Instance, ct).ConfigureAwait(false);
            }

            RecordAudit("Cfg", "Apply", $"{domain}/{type}", true,
                $"changes={changes.Changes.Count} backup={backupPath}");
            return new CfgApplyResult(true, true, false, backupPath, changes, "CFG 变更已应用");
        }
        catch (Exception ex)
        {
            var rolledBack = false;
            try
            {
                await LoadCfgFileAsync(backupPath, action: "replace", CancellationToken.None)
                    .ConfigureAwait(false);
                rolledBack = true;
            }
            catch (Exception rollbackError)
            {
                RecordAudit("Cfg", "Rollback", $"{domain}/{type}", false,
                    RwsSecretRedactor.Redact(rollbackError.Message));
            }

            RecordAudit("Cfg", "Apply", $"{domain}/{type}", false,
                $"{RwsSecretRedactor.Redact(ex.Message)} rolledBack={rolledBack}");
            return new CfgApplyResult(false, true, rolledBack, backupPath, changes,
                RwsSecretRedactor.Redact(ex.Message), ex);
        }
        finally
        {
            try
            {
                await _protocol.DeleteAsync("fileservice/" + EscapePath(backupPath), CancellationToken.None)
                    .ConfigureAwait(false);
            }
            catch
            {
                // 备份文件清理失败不影响主流程
            }
        }
    }

    private static CfgChangeSet SummarizeCfgChanges(string domain, string type, List<CfgChange> changes)
    {
        var added = changes.Count(change => change.Kind == CfgChangeKind.Added && change.Attribute is null);
        var removed = changes.Count(change => change.Kind == CfgChangeKind.Removed);
        var modifiedInstances = changes
            .Where(change => change.Kind == CfgChangeKind.Modified)
            .Select(change => change.Instance)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Count();
        var modifiedAttributes = changes.Count(change => change.Kind == CfgChangeKind.Modified);
        return new CfgChangeSet(domain, type, changes, added, removed, modifiedInstances, modifiedAttributes);
    }

    private static string InferCfgDataType(string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return "string";
        }

        if (value.Equals("TRUE", StringComparison.OrdinalIgnoreCase) ||
            value.Equals("FALSE", StringComparison.OrdinalIgnoreCase) ||
            value.Equals("ON", StringComparison.OrdinalIgnoreCase) ||
            value.Equals("OFF", StringComparison.OrdinalIgnoreCase))
        {
            return "bool";
        }

        if (double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out _))
        {
            return "num";
        }

        return "string";
    }
}
