using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace Abb.Rws.Client.Internal;

/// <summary>
/// .NET 没有内置 HTTP Digest 客户端认证，这里实现 RFC 2617 的 MD5 / qop=auth / qop=auth-int 流程。
/// 支持 stale=true 重新握手、并发 nonce 管理、nonce 过期刷新、认证失败次数限制。
/// RWS 1.0 (IRC5) 默认使用 Digest。密码不会写入日志或异常消息。
/// </summary>
internal sealed class DigestAuthHandler : DelegatingHandler
{
    private static readonly Regex ParameterRegex = new(
        "(?<key>[a-zA-Z0-9_-]+)\\s*=\\s*(?:\"(?<quoted>[^\"]*)\"|(?<bare>[^,]*))",
        RegexOptions.Compiled);

    private readonly string _username;
    private readonly string _password;
    private readonly int _maxAuthFailures;
    private readonly TimeSpan _nonceLifetime;
    private readonly SemaphoreSlim _challengeLock = new(1, 1);
    private volatile DigestChallenge? _challenge;
    private int _consecutiveAuthFailures;

    public DigestAuthHandler(string username, string password, HttpMessageHandler innerHandler,
        int maxAuthFailures = 5, TimeSpan? nonceLifetime = null)
        : base(innerHandler)
    {
        _username = username;
        _password = password;
        _maxAuthFailures = Math.Max(1, maxAuthFailures);
        _nonceLifetime = nonceLifetime ?? TimeSpan.FromMinutes(5);
    }

    /// <summary>用已缓存的 Digest 挑战为 WebSocket 握手生成 Authorization 头。</summary>
    public string? CreateAuthorizationHeader(string method, Uri uri)
    {
        var challenge = _challenge;
        if (challenge is null || challenge.IsExpired(_nonceLifetime))
        {
            return null;
        }

        return challenge.CreateAuthorization(_username, _password, method, uri.PathAndQuery);
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,
        CancellationToken cancellationToken)
    {
        // 最多两轮：第一轮使用缓存/新获取的挑战，第二轮处理 stale=true 或 nonce 过期。
        for (var attempt = 0; attempt < 2; attempt++)
        {
            var challenge = await GetOrAcquireChallengeAsync(request, cancellationToken).ConfigureAwait(false);
            if (challenge.Response is not null)
            {
                return challenge.Response;
            }

            if (challenge.Challenge is null)
            {
                // 控制器未返回 Digest 挑战（可能是 Basic 或无需认证），按原样发送一次。
                var plain = await CloneRequestAsync(request, cancellationToken).ConfigureAwait(false);
                try
                {
                    var response = await base.SendAsync(plain.Request, cancellationToken).ConfigureAwait(false);
                    if (response.StatusCode == HttpStatusCode.Unauthorized)
                    {
                        HandleAuthFailure(response);
                    }

                    return response;
                }
                finally
                {
                    plain.Request.Dispose();
                }
            }

            var cloned = await CloneRequestAsync(request, cancellationToken).ConfigureAwait(false);
            try
            {
                var authorization = challenge.Challenge.CreateAuthorization(
                    _username, _password, cloned.Request.Method.Method, cloned.Request.RequestUri!.PathAndQuery,
                    entityBodyHash: cloned.BodyBytes is null ? null : Md5Hex(cloned.BodyBytes));
                cloned.Request.Headers.TryAddWithoutValidation("Authorization", authorization);
                var response = await base.SendAsync(cloned.Request, cancellationToken).ConfigureAwait(false);
                if (response.StatusCode != HttpStatusCode.Unauthorized)
                {
                    Interlocked.Exchange(ref _consecutiveAuthFailures, 0);
                    return response;
                }

                // 401：检查 stale=true 或新 nonce，更新挑战后再试一次。
                var staleChallenge = ExtractDigestChallenge(response);
                response.Dispose();
                if (staleChallenge is not null && attempt == 0)
                {
                    _challenge = staleChallenge;
                    continue;
                }

                Interlocked.Increment(ref _consecutiveAuthFailures);
                if (_consecutiveAuthFailures >= _maxAuthFailures)
                {
                    throw new RwsAuthenticationException(
                        $"RWS 认证失败：连续 {_consecutiveAuthFailures} 次 Digest 认证未通过，请检查用户名和密码",
                        401);
                }

                // 返回 401，由协议层构造带上下文的认证异常。
                var final = await CloneRequestAsync(request, cancellationToken).ConfigureAwait(false);
                try
                {
                    var auth = challenge.Challenge.CreateAuthorization(_username, _password,
                        final.Request.Method.Method, final.Request.RequestUri!.PathAndQuery,
                        entityBodyHash: final.BodyBytes is null ? null : Md5Hex(final.BodyBytes));
                    final.Request.Headers.TryAddWithoutValidation("Authorization", auth);
                    return await base.SendAsync(final.Request, cancellationToken).ConfigureAwait(false);
                }
                finally
                {
                    final.Request.Dispose();
                }
            }
            finally
            {
                cloned.Request.Dispose();
            }
        }

        throw new RwsAuthenticationException("RWS 认证失败：Digest 握手超过最大重试次数", 401);
    }

    private async Task<(DigestChallenge? Challenge, HttpResponseMessage? Response)> GetOrAcquireChallengeAsync(
        HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var cached = _challenge;
        if (cached is not null && !cached.IsExpired(_nonceLifetime))
        {
            return (cached, null);
        }

        await _challengeLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            cached = _challenge;
            if (cached is not null && !cached.IsExpired(_nonceLifetime))
            {
                return (cached, null);
            }

            var probe = await CloneRequestAsync(request, cancellationToken).ConfigureAwait(false);
            HttpResponseMessage response;
            try
            {
                response = await base.SendAsync(probe.Request, cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                probe.Request.Dispose();
            }

            if (response.StatusCode != HttpStatusCode.Unauthorized)
            {
                return (null, response);
            }

            var parsed = ExtractDigestChallenge(response);
            if (parsed is null)
            {
                return (null, response);
            }

            response.Dispose();
            _challenge = parsed;
            return (parsed, null);
        }
        finally
        {
            _challengeLock.Release();
        }
    }

    private void HandleAuthFailure(HttpResponseMessage response)
    {
        Interlocked.Increment(ref _consecutiveAuthFailures);
        if (_consecutiveAuthFailures >= _maxAuthFailures)
        {
            response.Dispose();
            throw new RwsAuthenticationException(
                $"RWS 认证失败：连续 {_consecutiveAuthFailures} 次认证未通过，请检查用户名和密码", 401);
        }
    }

    private static DigestChallenge? ExtractDigestChallenge(HttpResponseMessage response)
    {
        var header = response.Headers.WwwAuthenticate
            .FirstOrDefault(h => h.Scheme.Equals("Digest", StringComparison.OrdinalIgnoreCase));
        return header?.Parameter is null ? null : DigestChallenge.Parse(header.Parameter);
    }

    private static async Task<(HttpRequestMessage Request, byte[]? BodyBytes)> CloneRequestAsync(
        HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var clone = new HttpRequestMessage(request.Method, request.RequestUri)
        {
            Version = request.Version,
            VersionPolicy = request.VersionPolicy
        };

        foreach (var header in request.Headers)
        {
            if (!header.Key.Equals("Authorization", StringComparison.OrdinalIgnoreCase))
            {
                clone.Headers.TryAddWithoutValidation(header.Key, header.Value);
            }
        }

        byte[]? bodyBytes = null;
        if (request.Content is not null)
        {
            bodyBytes = await request.Content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false);
            var content = new ByteArrayContent(bodyBytes);
            foreach (var header in request.Content.Headers)
            {
                content.Headers.TryAddWithoutValidation(header.Key, header.Value);
            }

            clone.Content = content;
        }

        return (clone, bodyBytes);
    }

    private static string Md5Hex(byte[] data) =>
        Convert.ToHexString(MD5.HashData(data)).ToLowerInvariant();

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _challengeLock.Dispose();
        }

        base.Dispose(disposing);
    }

    private sealed class DigestChallenge
    {
        public required string Realm { get; init; }

        public required string Nonce { get; init; }

        public string? Opaque { get; init; }

        public string? Qop { get; init; }

        public string? Algorithm { get; init; }

        public bool Stale { get; init; }

        public DateTimeOffset IssuedAt { get; init; } = DateTimeOffset.UtcNow;

        private int _nonceCount;

        public bool IsExpired(TimeSpan lifetime) =>
            lifetime > TimeSpan.Zero && DateTimeOffset.UtcNow - IssuedAt > lifetime;

        public static DigestChallenge Parse(string parameter)
        {
            var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (Match match in ParameterRegex.Matches(parameter))
            {
                values[match.Groups["key"].Value] = match.Groups["quoted"].Success
                    ? match.Groups["quoted"].Value
                    : match.Groups["bare"].Value.Trim();
            }

            return new DigestChallenge
            {
                Realm = values.GetValueOrDefault("realm", string.Empty),
                Nonce = values.GetValueOrDefault("nonce", string.Empty),
                Opaque = values.GetValueOrDefault("opaque"),
                Qop = values.GetValueOrDefault("qop"),
                Algorithm = values.GetValueOrDefault("algorithm"),
                Stale = string.Equals(values.GetValueOrDefault("stale"), "true", StringComparison.OrdinalIgnoreCase)
            };
        }

        public string CreateAuthorization(string username, string password, string method, string uri,
            string? entityBodyHash = null)
        {
            var qop = SelectQop();
            var cnonce = Convert.ToHexString(RandomNumberGenerator.GetBytes(8)).ToLowerInvariant();
            var nonceCount = Interlocked.Increment(ref _nonceCount);
            var nc = nonceCount.ToString("x8", CultureInfo.InvariantCulture);

            var ha1 = Md5($"{username}:{Realm}:{password}");
            if (Algorithm?.StartsWith("MD5-sess", StringComparison.OrdinalIgnoreCase) == true)
            {
                ha1 = Md5($"{ha1}:{Nonce}:{cnonce}");
            }

            var ha2 = qop == "auth-int"
                ? Md5($"{method}:{uri}:{entityBodyHash ?? Md5(string.Empty)}")
                : Md5($"{method}:{uri}");
            var response = qop is null
                ? Md5($"{ha1}:{Nonce}:{ha2}")
                : Md5($"{ha1}:{Nonce}:{nc}:{cnonce}:{qop}:{ha2}");

            var parts = new List<string>
            {
                $"username=\"{username}\"",
                $"realm=\"{Realm}\"",
                $"nonce=\"{Nonce}\"",
                $"uri=\"{uri}\"",
                $"response=\"{response}\""
            };

            if (!string.IsNullOrEmpty(Opaque))
            {
                parts.Add($"opaque=\"{Opaque}\"");
            }

            if (qop is not null)
            {
                parts.Add($"qop={qop}");
                parts.Add($"nc={nc}");
                parts.Add($"cnonce=\"{cnonce}\"");
            }

            if (!string.IsNullOrEmpty(Algorithm))
            {
                parts.Add($"algorithm={Algorithm}");
            }

            return "Digest " + string.Join(", ", parts);
        }

        private string? SelectQop()
        {
            if (string.IsNullOrEmpty(Qop))
            {
                return null;
            }

            var options = Qop.Split(',')
                .Select(value => value.Trim())
                .Where(value => value.Length > 0)
                .ToList();
            if (options.Any(value => value.Equals("auth", StringComparison.OrdinalIgnoreCase)))
            {
                return "auth";
            }

            return options.FirstOrDefault(value => value.Equals("auth-int", StringComparison.OrdinalIgnoreCase))
                ?.ToLowerInvariant();
        }

        private static string Md5(string text) => Md5Hex(Encoding.UTF8.GetBytes(text));
    }
}
