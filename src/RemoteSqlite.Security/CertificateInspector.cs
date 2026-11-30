using System.Net;
using System.Security.Cryptography.X509Certificates;

namespace RemoteSqlite.Security;

/// <summary>Validates an X.509 certificate against the endpoints it must cover.</summary>
public static class CertificateInspector
{
    public static CertificateValidationResult Validate(
        X509Certificate2 certificate,
        CertificateEndpoints expected,
        bool requirePrivateKey = true,
        DateTimeOffset? now = null)
    {
        ArgumentNullException.ThrowIfNull(certificate);
        ArgumentNullException.ThrowIfNull(expected);

        var errors = new List<string>();
        DateTimeOffset moment = now ?? DateTimeOffset.UtcNow;

        if (moment < certificate.NotBefore)
        {
            errors.Add($"The certificate is not valid before {certificate.NotBefore:u}.");
        }

        if (moment > certificate.NotAfter)
        {
            errors.Add($"The certificate expired on {certificate.NotAfter:u}.");
        }

        bool hasPrivateKey = certificate.HasPrivateKey;
        if (requirePrivateKey && !hasPrivateKey)
        {
            errors.Add("The certificate has no private key.");
        }

        IReadOnlyList<string> sanNames = ReadSan(certificate);
        foreach (string dns in expected.DnsNames)
        {
            if (!sanNames.Contains($"DNS:{dns}", StringComparer.OrdinalIgnoreCase))
            {
                errors.Add($"The certificate SAN does not contain DNS name '{dns}'.");
            }
        }

        foreach (IPAddress address in expected.Addresses)
        {
            string entry = $"IP:{address}";
            if (!sanNames.Contains(entry, StringComparer.OrdinalIgnoreCase))
            {
                errors.Add($"The certificate SAN does not contain IP address '{address}'.");
            }
        }

        return new CertificateValidationResult(
            errors.Count == 0,
            errors,
            certificate.Thumbprint,
            certificate.Subject,
            certificate.NotAfter,
            hasPrivateKey,
            sanNames);
    }

    public static IReadOnlyList<string> ReadSan(X509Certificate2 certificate)
    {
        var names = new List<string>();
        foreach (X509Extension extension in certificate.Extensions)
        {
            if (extension is not X509SubjectAlternativeNameExtension san)
            {
                continue;
            }

            names.AddRange(san.EnumerateDnsNames().Select(name => $"DNS:{name}"));
            names.AddRange(san.EnumerateIPAddresses().Select(address => $"IP:{address}"));
        }

        return names;
    }
}
