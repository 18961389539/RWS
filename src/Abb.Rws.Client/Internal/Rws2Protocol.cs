using System.Text;

namespace Abb.Rws.Client.Internal;

/// <summary>
/// RWS 2.0 / 2.1：HTTPS + Basic 认证，响应为 XHTML。
/// </summary>
internal sealed class Rws2Protocol : RwsProtocolBase
{
    private readonly string _preferredVersion;
    private readonly string _authorizationHeader;

    public Rws2Protocol(Uri baseUri, RwsClientOptions options) : base(baseUri, options)
    {
        if (baseUri.Scheme != Uri.UriSchemeHttps && !options.AllowBasicAuthOverHttp)
        {
            throw new RwsConnectionException(
                "RWS 2.0 使用 Basic 认证，禁止在非 HTTPS 连接上发送凭据。请使用 HTTPS 或显式设置 AllowBasicAuthOverHttp=true。")
            {
                Category = RwsErrorCategory.Authentication,
                ControllerAddress = baseUri,
                SuggestedAction = "使用 https:// 地址，或仅在内网调试时显式允许非 HTTPS Basic 认证"
            };
        }

        _preferredVersion = options.Version == RwsProtocolVersion.Rws21 ? "2.1" : "2.0";
        ApiVersion = _preferredVersion;
        var credentials = Convert.ToBase64String(Encoding.UTF8.GetBytes($"{options.Username}:{options.Password}"));
        _authorizationHeader = "Basic " + credentials;
    }

    public override RwsProtocolVersion Version =>
        _preferredVersion == "2.1" ? RwsProtocolVersion.Rws21 : RwsProtocolVersion.Rws2;

    public override string? ApiVersion { get; protected set; }

    protected override string FormContentType => "application/x-www-form-urlencoded;v=2.0";

    protected override string BinaryContentType => "application/octet-stream;v=2.0";

    protected override string DefaultAccept => $"application/xhtml+xml;v={_preferredVersion}";

    protected override HttpClient CreateHttpClient(HttpMessageHandler inner, RwsClientOptions options) =>
        new(inner, disposeHandler: true);

    public override string? CreateWebSocketAuthorization(Uri uri) => null;

    protected override void PrepareRequest(HttpRequestMessage request, string resource, string? accept)
    {
        request.Headers.TryAddWithoutValidation("Authorization", _authorizationHeader);
        var version = ExtractVersion(accept);
        if (version is not null)
        {
            ApiVersion = version;
        }
        else if (request.Headers.Accept.Count == 0)
        {
            ApiVersion = _preferredVersion;
        }
    }

    protected override RwsResult ParseBody(string body, HttpResponseMessage response, string resource)
    {
        var result = RwsXhtmlParser.Parse(body);
        result.RawBody = body;
        return result;
    }

    protected override void ParseErrorBody(string body, out long? code, out string? message)
    {
        RwsXhtmlParser.TryGetError(body, out code, out message);
    }

    private static string? ExtractVersion(string? accept)
    {
        if (string.IsNullOrEmpty(accept))
        {
            return null;
        }

        var marker = accept.IndexOf(";v=", StringComparison.OrdinalIgnoreCase);
        return marker < 0 ? null : accept[(marker + 3)..].Split(';')[0].Trim();
    }
}
