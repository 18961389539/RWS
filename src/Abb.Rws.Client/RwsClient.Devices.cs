using System.Collections.Concurrent;

namespace Abb.Rws.Client;

/// <summary>设备节点能力标记（由路径、类型和属性推断）。</summary>
[Flags]
public enum RwsDeviceCapabilities
{
    None = 0,
    Readable = 1 << 0,
    Writable = 1 << 1,
    Subscribable = 1 << 2,
    Configurable = 1 << 3,
    Simulatable = 1 << 4,
    SafetySystem = 1 << 5,
    RequiresMastership = 1 << 6
}

/// <summary>递归设备树节点。</summary>
public sealed record RwsDeviceNode(
    string Id,
    string Name,
    string Path,
    string? Type,
    IReadOnlyList<RwsDeviceProperty> Properties,
    IReadOnlyList<RwsDeviceNode> Children,
    RwsDeviceCapabilities Capabilities,
    int Depth = 0,
    bool IsTruncated = false);

/// <summary>设备树查询结果（含缓存标记）。</summary>
public sealed record RwsDeviceTree(
    IReadOnlyList<RwsDeviceNode> Roots,
    DateTimeOffset CachedAt,
    bool FromCache,
    int TotalNodes);

/// <summary>根据设备路径、类型与属性推断设备能力。</summary>
public static class RwsDeviceCapabilityAnalyzer
{
    public static RwsDeviceCapabilities Analyze(string path, string? type,
        IReadOnlyList<RwsDeviceProperty>? properties = null)
    {
        var text = ((path ?? string.Empty) + " " + (type ?? string.Empty) + " " +
                    string.Join(" ", (properties ?? []).Select(p => $"{p.Id} {p.Name} {p.Value}")))
            .ToUpperInvariant();

        var capabilities = RwsDeviceCapabilities.Readable;
        if (ContainsAny(text, "SAFETY", "SAFE_", "SMS", "SMB"))
        {
            capabilities |= RwsDeviceCapabilities.SafetySystem | RwsDeviceCapabilities.RequiresMastership;
        }

        if (ContainsAny(text, "IO", "I/O", "SIGNAL", "IPL", "DSQC", "DEVICENET", "PROFINET", "ETHERCAT"))
        {
            capabilities |= RwsDeviceCapabilities.Writable | RwsDeviceCapabilities.Subscribable |
                            RwsDeviceCapabilities.RequiresMastership;
        }

        if (ContainsAny(text, "ROBOT", "MECHUNIT", "MOTION", "AXIS", "MOTOR"))
        {
            capabilities |= RwsDeviceCapabilities.Subscribable | RwsDeviceCapabilities.RequiresMastership;
        }

        if (ContainsAny(text, "CFG", "CONFIG", "SYSTEM", "SYSPARAM", "CONTROLLER", "NETWORK"))
        {
            capabilities |= RwsDeviceCapabilities.Configurable;
        }

        if (ContainsAny(text, "SIM", "VIRTUAL", "VC_", "SIMULATION"))
        {
            capabilities |= RwsDeviceCapabilities.Simulatable;
        }

        if (ContainsAny(text, "FILE", "HOME", "DISK", "MEMORY"))
        {
            capabilities |= RwsDeviceCapabilities.Writable;
        }

        if (ContainsAny(text, "ELOG", "EVENT", "LOG"))
        {
            capabilities |= RwsDeviceCapabilities.Writable | RwsDeviceCapabilities.Subscribable;
        }

        return capabilities;
    }

    private static bool ContainsAny(string text, params string[] values) =>
        values.Any(value => text.Contains(value, StringComparison.Ordinal));
}

public sealed partial class RwsClient
{
    private readonly ConcurrentDictionary<string, (RwsDeviceTree Tree, DateTimeOffset ExpiresAt)> _deviceTreeCache =
        new(StringComparer.OrdinalIgnoreCase);

    /// <summary>读取设备树根分组（HW_DEVICES / SW_RESOURCES）。</summary>
    public Task<RwsDeviceInfo> GetDeviceGroupsAsync(CancellationToken ct = default) =>
        GetDeviceAsync(string.Empty, ct);

    /// <summary>
    /// 读取一个设备节点。path 形如 HW_DEVICES/MAIN_COMPUTER，空字符串表示设备树根。
    /// 返回该节点的子设备和属性。
    /// </summary>
    public async Task<RwsDeviceInfo> GetDeviceAsync(string path, CancellationToken ct = default)
    {
        var normalized = path.Trim('/');
        var resource = normalized.Length == 0 ? "rw/devices" : $"rw/devices/{EscapePath(normalized)}";
        var result = await _protocol.GetAsync(resource, ct).ConfigureAwait(false);

        var children = new List<RwsDeviceInfo>();
        var properties = new List<RwsDeviceProperty>();
        foreach (var item in result.Items)
        {
            var type = item.Type ?? string.Empty;
            if (type.StartsWith("dev-id", StringComparison.OrdinalIgnoreCase))
            {
                var id = item.Title ?? string.Empty;
                var childPath = normalized.Length == 0 ? id : $"{normalized}/{id}";
                children.Add(new RwsDeviceInfo(id, item.Value("name") ?? id, childPath,
                    [], []));
            }
            else if (type.StartsWith("dev-prop", StringComparison.OrdinalIgnoreCase))
            {
                properties.Add(new RwsDeviceProperty(
                    item.Title ?? string.Empty,
                    item.Value("name") ?? item.Title ?? string.Empty,
                    item.Value("value") ?? string.Empty,
                    item.Value("unit")));
            }
        }

        var nodeId = normalized.Length == 0
            ? "devices"
            : normalized[(normalized.LastIndexOf('/') + 1)..];
        return new RwsDeviceInfo(nodeId, nodeId, normalized, children, properties);
    }

    /// <summary>读取设备节点的单个属性。</summary>
    public async Task<RwsDeviceProperty?> GetDevicePropertyAsync(string path, string propertyId,
        CancellationToken ct = default)
    {
        var device = await GetDeviceAsync(path, ct).ConfigureAwait(false);
        return device.Properties.FirstOrDefault(property =>
            property.Id.Equals(propertyId, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// 递归读取完整设备树（带缓存）。maxDepth 为最大层级深度。
    /// </summary>
    public async Task<RwsDeviceTree> GetDeviceTreeAsync(int maxDepth = 5, CancellationToken ct = default)
    {
        if (maxDepth < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(maxDepth), "maxDepth 不能为负数");
        }

        var key = $"root:{maxDepth}";
        var duration = _options.SystemInfoCacheDuration;
        if (duration > TimeSpan.Zero &&
            _deviceTreeCache.TryGetValue(key, out var entry) &&
            entry.ExpiresAt > DateTimeOffset.UtcNow)
        {
            return entry.Tree with { FromCache = true };
        }

        var root = await GetDeviceAsync(string.Empty, ct).ConfigureAwait(false);
        var roots = new List<RwsDeviceNode>();
        foreach (var child in root.Children)
        {
            roots.Add(await BuildDeviceNodeAsync(child.Path, 0, maxDepth, ct).ConfigureAwait(false));
        }

        var tree = new RwsDeviceTree(roots, DateTimeOffset.UtcNow, false, CountNodes(roots));
        if (duration > TimeSpan.Zero)
        {
            _deviceTreeCache[key] = (tree, DateTimeOffset.UtcNow + duration);
        }

        return tree;
    }

    /// <summary>递归读取指定设备节点下的子树。</summary>
    public async Task<RwsDeviceNode> GetDeviceNodeAsync(string path, int maxDepth = 5,
        CancellationToken ct = default)
    {
        if (maxDepth < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(maxDepth), "maxDepth 不能为负数");
        }

        return await BuildDeviceNodeAsync(path.Trim('/'), 0, maxDepth, ct).ConfigureAwait(false);
    }

    /// <summary>清空设备缓存并重新读取设备树。</summary>
    public Task<RwsDeviceTree> RefreshDeviceTreeAsync(int maxDepth = 5, CancellationToken ct = default)
    {
        _deviceTreeCache.Clear();
        return GetDeviceTreeAsync(maxDepth, ct);
    }

    /// <summary>清空设备树缓存（不发起请求）。</summary>
    public void ClearDeviceCache() => _deviceTreeCache.Clear();

    private async Task<RwsDeviceNode> BuildDeviceNodeAsync(string path, int depth, int maxDepth,
        CancellationToken ct)
    {
        var info = await GetDeviceAsync(path, ct).ConfigureAwait(false);
        var type = info.Properties.FirstOrDefault(property =>
            property.Id.Equals("type", StringComparison.OrdinalIgnoreCase) ||
            property.Name.Equals("type", StringComparison.OrdinalIgnoreCase))?.Value;
        var propertyName = info.Properties.FirstOrDefault(property =>
            property.Id.Equals("name", StringComparison.OrdinalIgnoreCase) ||
            property.Name.Equals("name", StringComparison.OrdinalIgnoreCase))?.Value;
        var name = string.IsNullOrWhiteSpace(propertyName) ? info.Name : propertyName;

        var children = new List<RwsDeviceNode>();
        var truncated = false;
        if (depth + 1 < maxDepth)
        {
            foreach (var child in info.Children)
            {
                children.Add(await BuildDeviceNodeAsync(child.Path, depth + 1, maxDepth, ct).ConfigureAwait(false));
            }
        }
        else if (info.Children.Count > 0)
        {
            truncated = true;
        }

        return new RwsDeviceNode(
            info.Id,
            name,
            info.Path,
            type,
            info.Properties,
            children,
            RwsDeviceCapabilityAnalyzer.Analyze(info.Path, type, info.Properties),
            depth,
            truncated);
    }

    private static int CountNodes(IEnumerable<RwsDeviceNode> nodes) =>
        nodes.Sum(node => 1 + CountNodes(node.Children));
}
