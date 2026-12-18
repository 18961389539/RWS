using System.Text.Json;

namespace Abb.Rws.Client.Internal;

/// <summary>
/// RWS 1.0：HTTP + Digest 认证，响应为 JSON（自动追加 ?json=1）。
/// </summary>
internal sealed class Rws1Protocol : RwsProtocolBase
{
    private DigestAuthHandler? _digestHandler;

    public Rws1Protocol(Uri baseUri, RwsClientOptions options) : base(baseUri, options)
    {
        ApiVersion = null;
    }

    public override RwsProtocolVersion Version => RwsProtocolVersion.Rws1;

    public override string? ApiVersion { get; protected set; }

    protected override string FormContentType => "application/x-www-form-urlencoded";

    protected override string BinaryContentType => "application/octet-stream";

    protected override string DefaultAccept => "application/json";

    protected override HttpClient CreateHttpClient(HttpMessageHandler inner, RwsClientOptions options)
    {
        _digestHandler = new DigestAuthHandler(options.Username, options.Password, inner,
            options.MaxDigestAuthFailures, options.DigestNonceLifetime);
        return new HttpClient(_digestHandler, disposeHandler: true);
    }

    public override string? CreateWebSocketAuthorization(Uri uri) =>
        _digestHandler?.CreateAuthorizationHeader("GET", uri);

    protected override string PrepareResource(string resource, bool jsonResponse)
    {
        if (!jsonResponse)
        {
            return resource;
        }

        return resource.Contains('?') ? resource + "&json=1" : resource + "?json=1";
    }

    protected override RwsResult ParseBody(string body, HttpResponseMessage response, string resource)
    {
        if (string.IsNullOrWhiteSpace(body))
        {
            return new RwsResult { RawBody = body };
        }

        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(body);
        }
        catch (JsonException ex)
        {
            throw RwsException.Create(RwsErrorCategory.Protocol, "无法解析控制器返回的 JSON",
                (int)response.StatusCode, null, ex, resource, "GET", BaseUri, body);
        }

        using (document)
        {
            var result = ParseJson(document.RootElement);
            result.RawBody = body;
            return result;
        }
    }

    protected override void ParseErrorBody(string body, out long? code, out string? message)
    {
        code = null;
        message = null;
        if (string.IsNullOrWhiteSpace(body))
        {
            return;
        }

        try
        {
            using var document = JsonDocument.Parse(body);
            var root = document.RootElement;
            JsonElement status;
            if (root.TryGetProperty("_embedded", out var embedded) &&
                embedded.TryGetProperty("status", out status))
            {
                // 标准错误位置
            }
            else if (root.TryGetProperty("status", out status))
            {
                // 少数接口
            }
            else
            {
                status = default;
            }

            if (status.ValueKind == JsonValueKind.Object)
            {
                if (status.TryGetProperty("code", out var codeElement))
                {
                    if (codeElement.ValueKind == JsonValueKind.Number && codeElement.TryGetInt64(out var number))
                    {
                        code = number;
                    }
                    else if (long.TryParse(codeElement.ToString(), out var parsed))
                    {
                        code = parsed;
                    }
                }

                if (status.TryGetProperty("msg", out var messageElement))
                {
                    message = messageElement.GetString();
                }
            }
        }
        catch (JsonException)
        {
            // 保留 HTTP 层错误信息
        }
    }

    private static RwsResult ParseJson(JsonElement root)
    {
        var result = new RwsResult();

        if (root.TryGetProperty("_links", out var links))
        {
            if (links.TryGetProperty("self", out var self) && self.TryGetProperty("href", out var selfHref))
            {
                result.SelfHref = selfHref.GetString();
            }

            if (links.TryGetProperty("next", out var next) && next.TryGetProperty("href", out var nextHref))
            {
                result.NextHref = nextHref.GetString();
            }
        }

        JsonElement state;
        if (root.TryGetProperty("_embedded", out var embedded) && embedded.TryGetProperty("_state", out state))
        {
            // 常见形态
        }
        else if (root.TryGetProperty("_state", out state))
        {
            // 少数资源直接在根节点返回
        }
        else
        {
            return result;
        }

        if (state.ValueKind == JsonValueKind.Array)
        {
            foreach (var element in state.EnumerateArray())
            {
                AddItem(result, element);
            }
        }
        else if (state.ValueKind == JsonValueKind.Object)
        {
            AddItem(result, state);
        }

        return result;
    }

    private static void AddItem(RwsResult result, JsonElement element)
    {
        var item = new RwsItem();
        foreach (var property in element.EnumerateObject())
        {
            switch (property.Name)
            {
                case "_title":
                    item.Title = property.Value.ToString();
                    break;
                case "_type":
                    item.Type = property.Value.ToString();
                    break;
                case "_href":
                    item.Href = property.Value.ToString();
                    break;
                case "_links":
                    if (property.Value.ValueKind == JsonValueKind.Object &&
                        property.Value.TryGetProperty("self", out var self) &&
                        self.TryGetProperty("href", out var href))
                    {
                        item.Href = href.GetString();
                    }

                    break;
                default:
                    if (property.Value.ValueKind is JsonValueKind.String or JsonValueKind.Number
                        or JsonValueKind.True or JsonValueKind.False)
                    {
                        item.Values[property.Name] = property.Value.ToString();
                    }

                    break;
            }
        }

        result.Items.Add(item);
    }
}
