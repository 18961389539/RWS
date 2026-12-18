namespace Abb.Rws.Client.Internal;

internal sealed class RwsResult
{
    public string? SelfHref { get; set; }

    public string? NextHref { get; set; }

    public string? Location { get; set; }

    public string? ETag { get; set; }

    public string? ContentType { get; set; }

    public string? ApiVersion { get; set; }

    public int StatusCode { get; set; } = 200;

    public string? RawBody { get; set; }

    public IReadOnlyDictionary<string, string> Headers { get; set; } =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

    public List<RwsItem> Items { get; } = [];

    public RwsItem First() => Items.Count > 0 ? Items[0] : throw new RwsException("RWS 响应中没有数据项");
}

internal sealed record RwsOptionsResult(IReadOnlyList<string> Allow, string? RawBody);

internal sealed class RwsItem
{
    public string? Title { get; set; }

    public string? Type { get; set; }

    public string? Href { get; set; }

    /// <summary>订阅组列表里 rel="events" 的 WebSocket 地址。</summary>
    public string? EventsHref { get; set; }

    public Dictionary<string, string> Values { get; } = new(StringComparer.OrdinalIgnoreCase);

    public string? Value(string key) => Values.TryGetValue(key, out var value) ? value : null;

    public string Require(string key) => Value(key) ?? throw new RwsException($"RWS 响应缺少字段 '{key}'");
}

/// <summary>统一请求上下文。</summary>
internal sealed class RwsRequestContext
{
    public required string Method { get; init; }

    public required string Resource { get; init; }

    public string? Accept { get; init; }

    public IReadOnlyDictionary<string, string>? Form { get; init; }

    public string? RawBody { get; init; }

    public byte[]? Bytes { get; init; }

    public Stream? Stream { get; init; }

    public string? ContentType { get; init; }

    public bool Idempotent { get; init; }

    public TimeSpan? Timeout { get; init; }

    public string? Range { get; init; }

    public long? ContentLength { get; init; }
}

/// <summary>统一响应上下文。</summary>
internal sealed class RwsResponseContext
{
    public required string Method { get; init; }

    public required string Resource { get; init; }

    public required int StatusCode { get; init; }

    public required IReadOnlyDictionary<string, string> Headers { get; init; }

    public string? Location { get; init; }

    public string? ETag { get; init; }

    public string? ContentType { get; init; }

    public string? RawBody { get; init; }

    public string? ApiVersion { get; init; }

    public TimeSpan Duration { get; init; }
}

/// <summary>单次请求的选项。</summary>
internal sealed class RwsRequestOptions
{
    public static RwsRequestOptions Default { get; } = new();

    public bool Idempotent { get; init; }

    public bool AllowRetry { get; init; } = true;

    public TimeSpan? Timeout { get; init; }

    public string? Accept { get; init; }
}
