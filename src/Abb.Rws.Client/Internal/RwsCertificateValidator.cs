using System.Net.Security;
using System.Security.Cryptography.X509Certificates;

namespace Abb.Rws.Client.Internal;

/// <summary>服务器证书信息快照。</summary>
public sealed record RwsCertificateInfo(
    string Subject,
    string Issuer,
    string Thumbprint,
    DateTimeOffset NotBefore,
    DateTimeOffset NotAfter,
    bool IsValid,
    string? ValidationError = null)
{
    public bool IsExpired => DateTimeOffset.UtcNow > NotAfter;
}

/// <summary>
/// TLS 证书校验器：支持指纹白名单、自定义根证书、过期检查、证书变更事件。
/// </summary>
internal sealed class RwsCertificateValidator
{
    private readonly RwsClientOptions _options;
    private readonly HashSet<string> _thumbprints;
    private string? _lastThumbprint;

    public RwsCertificateValidator(RwsClientOptions options)
    {
        _options = options;
        _thumbprints = new HashSet<string>(
            options.TrustedCertificateThumbprints.Select(NormalizeThumbprint),
            StringComparer.OrdinalIgnoreCase);
    }

    public event Action<RwsCertificateInfo>? CertificateChanged;

    public RwsCertificateInfo? LastCertificate { get; private set; }

    public bool Validate(X509Certificate2? certificate, X509Chain? chain, SslPolicyErrors errors)
    {
        if (certificate is null)
        {
            return !_options.VerifyCertificate;
        }

        var thumbprint = NormalizeThumbprint(certificate.Thumbprint);
        var notBefore = new DateTimeOffset(certificate.NotBefore.ToUniversalTime(), TimeSpan.Zero);
        var notAfter = new DateTimeOffset(certificate.NotAfter.ToUniversalTime(), TimeSpan.Zero);
        var expired = DateTimeOffset.UtcNow > notAfter || DateTimeOffset.UtcNow < notBefore;

        var info = new RwsCertificateInfo(
            certificate.Subject,
            certificate.Issuer,
            thumbprint,
            notBefore,
            notAfter,
            !expired && errors == SslPolicyErrors.None,
            errors == SslPolicyErrors.None ? null : errors.ToString());
        LastCertificate = info;

        if (!string.Equals(_lastThumbprint, thumbprint, StringComparison.OrdinalIgnoreCase))
        {
            _lastThumbprint = thumbprint;
            CertificateChanged?.Invoke(info);
        }

        if (_options.CheckCertificateExpiration && expired)
        {
            return false;
        }

        if (_thumbprints.Count > 0 && _thumbprints.Contains(thumbprint))
        {
            return true;
        }

        if (!_options.VerifyCertificate)
        {
            return true;
        }

        if (_options.CustomRootCertificates.Count > 0 && chain is not null)
        {
            using var customChain = new X509Chain();
            customChain.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
            customChain.ChainPolicy.TrustMode = X509ChainTrustMode.CustomRootTrust;
            foreach (var root in _options.CustomRootCertificates)
            {
                customChain.ChainPolicy.CustomTrustStore.Add(root);
            }

            customChain.ChainPolicy.ExtraStore.AddRange(chain.ChainElements
                .Select(element => element.Certificate).ToArray());
            if (customChain.Build(certificate))
            {
                return true;
            }
        }

        if (_thumbprints.Count > 0 && errors != SslPolicyErrors.None)
        {
            // 配置了指纹白名单但未命中，拒绝。
            return false;
        }

        return errors == SslPolicyErrors.None;
    }

    public static string NormalizeThumbprint(string? thumbprint) =>
        (thumbprint ?? string.Empty).Replace(":", string.Empty, StringComparison.Ordinal)
            .Replace(" ", string.Empty, StringComparison.Ordinal)
            .Replace("-", string.Empty, StringComparison.Ordinal)
            .Trim()
            .ToUpperInvariant();
}
