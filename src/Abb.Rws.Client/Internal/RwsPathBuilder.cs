using System.Globalization;

namespace Abb.Rws.Client.Internal;

/// <summary>
/// 统一处理 RWS 路径与查询参数转义：域名、设备名、信号名、模块名、文件路径、查询参数。
/// </summary>
public static class RwsPathBuilder
{
    /// <summary>转义单个路径段。</summary>
    public static string Escape(string segment) => Uri.EscapeDataString(segment);

    /// <summary>按 / 分段转义文件路径，保留 / 分隔符。</summary>
    public static string EscapePath(string path)
    {
        var trimmed = path.Trim('/');
        if (trimmed.Length == 0)
        {
            return string.Empty;
        }

        // ABB 文件路径中的 $HOME、$SYSTEM 等虚拟目录需要保留 $，其余字符按段转义。
        return string.Join('/', trimmed.Split('/', StringSplitOptions.RemoveEmptyEntries)
            .Select(segment => Escape(segment).Replace("%24", "$", StringComparison.Ordinal)));
    }

    /// <summary>组合多个路径段并逐段转义。</summary>
    public static string Combine(params string[] segments) =>
        string.Join('/', segments
            .Where(segment => !string.IsNullOrEmpty(segment))
            .Select(segment => segment.Trim('/'))
            .Where(segment => segment.Length > 0)
            .Select(Escape));

    /// <summary>组合已经包含路径分隔符的路径与额外段，路径部分按段转义。</summary>
    public static string CombinePath(string basePath, params string[] segments)
    {
        var prefix = EscapePath(basePath);
        var suffix = Combine(segments);
        if (prefix.Length == 0)
        {
            return suffix;
        }

        return suffix.Length == 0 ? prefix : prefix + "/" + suffix;
    }

    /// <summary>构建信号路径：network/device/signal。network 与 device 均为空时只返回 signal。</summary>
    public static string SignalPath(string? network, string? device, string signal)
    {
        if (string.IsNullOrEmpty(network) && string.IsNullOrEmpty(device))
        {
            return Escape(signal);
        }

        return Combine(network ?? string.Empty, device ?? string.Empty, signal);
    }

    /// <summary>构建查询字符串（不含前导 ?）。</summary>
    public static string BuildQuery(params (string Key, string? Value)[] parameters)
    {
        var parts = new List<string>(parameters.Length);
        foreach (var (key, value) in parameters)
        {
            if (value is null)
            {
                continue;
            }

            parts.Add($"{Escape(key)}={Escape(value)}");
        }

        return string.Join('&', parts);
    }

    /// <summary>向资源追加查询字符串。</summary>
    public static string WithQuery(string resource, params (string Key, string? Value)[] parameters)
    {
        var query = BuildQuery(parameters);
        if (query.Length == 0)
        {
            return resource;
        }

        return resource.Contains('?') ? resource + "&" + query : resource + "?" + query;
    }

    /// <summary>规范化 RAPID 符号 URL。symbol 可以是 "Module1/var" 或完整 "RAPID/T_ROB1/Module1/var"。</summary>
    public static string NormalizeSymbolUrl(string symbol, string task)
    {
        var trimmed = symbol.Trim().TrimStart('/');
        if (trimmed.StartsWith("RAPID/", StringComparison.OrdinalIgnoreCase))
        {
            var rest = trimmed[6..];
            var slash = rest.IndexOf('/');
            if (slash < 0)
            {
                return "RAPID/" + Escape(task) + "/" + Escape(rest);
            }

            var symbolTask = rest[..slash];
            var symbolPath = rest[(slash + 1)..];
            return "RAPID/" + Escape(symbolTask) + "/" +
                   string.Join('/', symbolPath.Split('/', StringSplitOptions.RemoveEmptyEntries).Select(Escape));
        }

        return "RAPID/" + Escape(task) + "/" +
               string.Join('/', trimmed.Split('/', StringSplitOptions.RemoveEmptyEntries).Select(Escape));
    }

    /// <summary>把 RWS 2.0 的 /rw/panel/ctrl-state 路径转换为资源路径。</summary>
    public static string NormalizeResource(string resource) => resource.TrimStart('/');

    /// <summary>格式化不变区域性的数字。</summary>
    public static string Number(double value) => value.ToString(CultureInfo.InvariantCulture);
}
