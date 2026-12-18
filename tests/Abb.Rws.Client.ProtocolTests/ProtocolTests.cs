using System.Net;
using System.Net.Http.Headers;
using System.Text;
using Abb.Rws.Client.Internal;
using Xunit;

namespace Abb.Rws.Client.ProtocolTests;

internal sealed class StubHttpMessageHandler : HttpMessageHandler
{
    private readonly Func<HttpRequestMessage, int, HttpResponseMessage> _handler;

    public StubHttpMessageHandler(Func<HttpRequestMessage, int, HttpResponseMessage> handler) =>
        _handler = handler;

    public List<HttpRequestMessage> Requests { get; } = [];

    public List<string?> Authorizations { get; } = [];

    public List<string?> Accepts { get; } = [];

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Requests.Add(request);
        Authorizations.Add(request.Headers.Authorization?.ToString());
        Accepts.Add(string.Join(",", request.Headers.Accept.Select(accept => accept.ToString())));
        return Task.FromResult(_handler(request, Requests.Count));
    }
}

internal static class SampleFiles
{
    public static string Read(string name) =>
        File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Samples", name));
}

internal static class Responses
{
    public static HttpResponseMessage Xhtml(string body, HttpStatusCode status = HttpStatusCode.OK,
        string contentType = "application/xhtml+xml;v=2.0", string? wwwAuthenticate = null)
    {
        var response = new HttpResponseMessage(status)
        {
            Content = new StringContent(body, Encoding.UTF8)
        };
        response.Content.Headers.ContentType = MediaTypeHeaderValue.Parse(contentType);
        if (wwwAuthenticate is not null)
        {
            response.Headers.TryAddWithoutValidation("WWW-Authenticate", wwwAuthenticate);
        }

        return response;
    }

    public static HttpResponseMessage Json(string body, HttpStatusCode status = HttpStatusCode.OK)
    {
        var response = new HttpResponseMessage(status)
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json")
        };
        return response;
    }
}

public class ParserTests
{
    [Fact]
    public void XhtmlParser_ParsesSystemSampleWithBothAttributeShapes()
    {
        var result = RwsXhtmlParser.Parse(SampleFiles.Read("rws2_system.xhtml"));
        var item = result.First();

        Assert.Equal("CRB15000", item.Value("name"));
        Assert.Equal("7", result.Items[1].Value("major"));
        Assert.Equal("21", result.Items[2].Value("minor"));
        Assert.Equal("502", result.Items[3].Value("build"));
        Assert.Equal("0", result.Items[4].Value("revision"));
        Assert.Equal("7.21.502.0", result.Items[5].Value("rwversion"));
        Assert.Equal("rw/system", result.SelfHref);
    }

    [Fact]
    public void XhtmlParser_ParsesEventLogPagingSample()
    {
        var result = RwsXhtmlParser.Parse(SampleFiles.Read("rws2_elog_page.xhtml"));

        Assert.Equal(2, result.Items.Count);
        Assert.Contains("start=2", result.NextHref);
        var first = result.Items[0];
        Assert.Equal("elog/0/3", first.Title);
        Assert.Equal("Program stopped", first.Value("title"));
        Assert.Equal("Task T_ROB1 stopped", first.Value("desc"));
        Assert.Equal("10001", first.Value("code"));
        Assert.Equal("1", first.Value("msgtype"));
        Assert.Equal("2026-01-03T10:00:00Z", first.Value("tstamp"));
    }

    [Fact]
    public void XhtmlParser_ParsesEmptyErrorAndWebSocketEventSamples()
    {
        Assert.Empty(RwsXhtmlParser.Parse(SampleFiles.Read("rws2_empty.xhtml")).Items);

        Assert.True(RwsXhtmlParser.TryGetError(SampleFiles.Read("rws2_error_404.xhtml"),
            out var code, out var message));
        Assert.Equal(404, code);
        Assert.Equal("Resource not found", message);

        var events = RwsXhtmlParser.Parse(SampleFiles.Read("rws2_event_ws.xhtml"));
        Assert.Equal(2, events.Items.Count);
        Assert.Equal("Emergency stop", events.Items[0].Value("title"));
        Assert.Equal("40001", events.Items[0].Value("code"));
        Assert.Equal("guardstop", events.Items[1].Value("ctrlstate"));
    }

    [Fact]
    public void XhtmlParser_ParsesCfgInstanceSample()
    {
        var result = RwsXhtmlParser.Parse(SampleFiles.Read("rws2_cfg_instance.xhtml"));
        Assert.Equal(2, result.Items.Count);
        Assert.Equal("Local_Network", result.Items[0].Value("value"));
        Assert.Equal("a&b=c[1]", result.Items[1].Value("value"));
    }
}

public class ProtocolPipelineTests
{
    [Fact]
    public async Task Rws2Protocol_AddsAcceptVersionAndBasicAuthAndParsesXhtml()
    {
        var stub = new StubHttpMessageHandler((request, call) =>
        {
            Assert.Equal("https", request.RequestUri!.Scheme);
            Assert.Equal("/rw/system", request.RequestUri.AbsolutePath);
            return Responses.Xhtml(SampleFiles.Read("rws2_system.xhtml"));
        });
        var options = new RwsClientOptions
        {
            Host = "controller",
            Version = RwsProtocolVersion.Rws2,
            UseHttps = true,
            Username = "admin",
            Password = "secret",
            HttpMessageHandler = stub
        };
        using var protocol = new Rws2Protocol(new Uri("https://controller:443/"), options);

        var result = await protocol.GetAsync("rw/system");

        Assert.Equal("CRB15000", result.First().Value("name"));
        Assert.Equal("2.0", protocol.ApiVersion);
        Assert.Contains("application/xhtml+xml", stub.Accepts[0]);
        Assert.Contains("v=2.0", stub.Accepts[0]);
        Assert.StartsWith("Basic ", stub.Authorizations[0]);
        Assert.DoesNotContain("secret", stub.Authorizations[0]);
    }

    [Fact]
    public async Task Rws1Protocol_AppendsJsonAndPerformsDigestHandshake()
    {
        var stub = new StubHttpMessageHandler((request, call) =>
        {
            if (call == 1)
            {
                return Responses.Xhtml("", HttpStatusCode.Unauthorized,
                    wwwAuthenticate: "Digest realm=\"RWS\", nonce=\"abc123\", qop=\"auth\"");
            }

            return Responses.Json(SampleFiles.Read("rws1_system.json"));
        });
        var options = new RwsClientOptions
        {
            Host = "controller",
            Version = RwsProtocolVersion.Rws1,
            UseHttps = false,
            Username = "Default User",
            Password = "robotics",
            HttpMessageHandler = stub
        };
        using var protocol = new Rws1Protocol(new Uri("http://controller:80/"), options);

        var result = await protocol.GetAsync("rw/system");

        Assert.Equal("IRC5", result.First().Value("name"));
        Assert.Equal("6", result.First().Value("major"));
        Assert.Equal(2, stub.Requests.Count);
        Assert.Contains("json=1", stub.Requests[0].RequestUri!.Query);
        Assert.StartsWith("Digest ", stub.Authorizations[1]);
        Assert.DoesNotContain("robotics", stub.Authorizations[1] ?? string.Empty);
    }

    [Fact]
    public async Task ErrorResponses_MapToTypedExceptionsWithControllerCode()
    {
        var stub = new StubHttpMessageHandler((request, call) =>
            Responses.Xhtml(SampleFiles.Read("rws2_error_404.xhtml"), HttpStatusCode.NotFound));
        var options = new RwsClientOptions
        {
            Host = "controller",
            Version = RwsProtocolVersion.Rws2,
            UseHttps = true,
            HttpMessageHandler = stub,
            EnableRetry = false
        };
        using var protocol = new Rws2Protocol(new Uri("https://controller:443/"), options);

        var exception = await Assert.ThrowsAsync<RwsProtocolException>(() => protocol.GetAsync("rw/system"));

        Assert.Equal(404, exception.HttpStatusCode);
        Assert.Equal(404, exception.RobotErrorCode);
        Assert.Contains("Resource not found", exception.Message);
        Assert.Equal("rw/system", exception.ResourcePath);
        Assert.False(exception.IsRetryable);
    }

    [Fact]
    public async Task ErrorResponses_MapAuthAndPermissionAndServerErrors()
    {
        var stub = new StubHttpMessageHandler((request, call) => call switch
        {
            1 => Responses.Xhtml("", HttpStatusCode.Unauthorized),
            2 => Responses.Xhtml("", HttpStatusCode.Forbidden),
            _ => Responses.Xhtml("", HttpStatusCode.InternalServerError)
        });
        var options = new RwsClientOptions
        {
            Host = "controller",
            Version = RwsProtocolVersion.Rws2,
            UseHttps = true,
            HttpMessageHandler = stub,
            EnableRetry = false
        };
        using var protocol = new Rws2Protocol(new Uri("https://controller:443/"), options);

        await Assert.ThrowsAsync<RwsAuthenticationException>(() => protocol.GetAsync("rw/system"));
        await Assert.ThrowsAsync<RwsPermissionException>(() => protocol.GetAsync("rw/system"));
        var server = await Assert.ThrowsAsync<RwsControllerException>(() => protocol.GetAsync("rw/system"));
        Assert.Equal(500, server.HttpStatusCode);
        Assert.True(server.IsRetryable);
    }

    [Fact]
    public async Task Retry_RetriesIdempotentGetButNotNonIdempotentPost()
    {
        var stub = new StubHttpMessageHandler((request, call) =>
        {
            if (request.Method == HttpMethod.Get && call == 1)
            {
                return Responses.Xhtml("", HttpStatusCode.ServiceUnavailable);
            }

            if (request.Method == HttpMethod.Get)
            {
                return Responses.Xhtml(SampleFiles.Read("rws2_system.xhtml"));
            }

            return Responses.Xhtml("", HttpStatusCode.ServiceUnavailable);
        });
        var options = new RwsClientOptions
        {
            Host = "controller",
            Version = RwsProtocolVersion.Rws2,
            UseHttps = true,
            HttpMessageHandler = stub,
            EnableRetry = true,
            MaxRetries = 2,
            RetryBaseDelay = TimeSpan.FromMilliseconds(1)
        };
        using var protocol = new Rws2Protocol(new Uri("https://controller:443/"), options);

        var result = await protocol.GetAsync("rw/system");
        Assert.Equal("CRB15000", result.First().Value("name"));
        Assert.Equal(2, stub.Requests.Count);

        stub.Requests.Clear();
        await Assert.ThrowsAsync<RwsControllerException>(() =>
            protocol.PostAsync("rw/panel/speedratio", new Dictionary<string, string> { ["speed-ratio"] = "10" }));
        Assert.Single(stub.Requests);
    }

    [Fact]
    public async Task MaxResponseBytes_RejectsOversizedResponse()
    {
        var stub = new StubHttpMessageHandler((request, call) =>
            Responses.Xhtml(new string('x', 5000)));
        var options = new RwsClientOptions
        {
            Host = "controller",
            Version = RwsProtocolVersion.Rws2,
            UseHttps = true,
            HttpMessageHandler = stub,
            MaxResponseBytes = 100,
            EnableRetry = false
        };
        using var protocol = new Rws2Protocol(new Uri("https://controller:443/"), options);

        await Assert.ThrowsAsync<RwsProtocolException>(() => protocol.GetAsync("rw/system"));
    }

    [Fact]
    public async Task ConnectWithDiagnostics_ReportsSuccessAttempts()
    {
        var stub = new StubHttpMessageHandler((request, call) =>
            Responses.Xhtml(SampleFiles.Read("rws2_system.xhtml")));
        var options = new RwsClientOptions
        {
            Host = "controller",
            Version = RwsProtocolVersion.Rws2,
            UseHttps = true,
            HttpMessageHandler = stub
        };

        var result = await RwsClient.ConnectWithDiagnosticsAsync(options);

        using var client = result.Client;
        Assert.True(client.IsConnected);
        Assert.Equal(RwsProtocolVersion.Rws2, client.Version);
        var attempt = Assert.Single(result.Attempts);
        Assert.True(attempt.Success);
        Assert.Equal(200, attempt.StatusCode);
        Assert.Equal(RwsErrorCategory.None, attempt.ErrorCategory);
    }

    [Fact]
    public async Task ConnectWithDiagnostics_ClassifiesAuthFailureAndKeepsAttempts()
    {
        var stub = new StubHttpMessageHandler((request, call) =>
            Responses.Xhtml("", HttpStatusCode.Unauthorized));
        var options = new RwsClientOptions
        {
            Host = "controller",
            Version = RwsProtocolVersion.Rws2,
            UseHttps = true,
            HttpMessageHandler = stub
        };

        var exception = await Assert.ThrowsAsync<RwsAuthenticationException>(() =>
            RwsClient.ConnectWithDiagnosticsAsync(options));

        Assert.NotEmpty(exception.Attempts);
        Assert.Equal(RwsErrorCategory.Authentication, exception.Attempts[0].ErrorCategory);
        Assert.Equal(401, exception.Attempts[0].StatusCode);
    }
}
