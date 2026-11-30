using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace RemoteSqlite.Security;

/// <summary>Creates and exports the local self-signed server certificate.</summary>
public static class LocalCertificateFactory
{
    public const string ManagedSubjectPrefix = "CN=RemoteSqlite Local";

    public static X509Certificate2 Create(
        CertificateEndpoints endpoints,
        string subject,
        DateTimeOffset notBefore,
        TimeSpan validity)
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        ArgumentException.ThrowIfNullOrWhiteSpace(subject);
        if (validity <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(validity), "Validity must be positive.");
        }

        using RSA key = RSA.Create(2048);
        var request = new CertificateRequest(
            subject,
            key,
            HashAlgorithmName.SHA256,
            RSASignaturePadding.Pkcs1);

        var san = new SubjectAlternativeNameBuilder();
        foreach (string dns in endpoints.DnsNames)
        {
            san.AddDnsName(dns);
        }

        foreach (IPAddress address in endpoints.Addresses)
        {
            san.AddIpAddress(address);
        }

        request.CertificateExtensions.Add(san.Build());
        request.CertificateExtensions.Add(
            new X509BasicConstraintsExtension(false, false, 0, false));
        request.CertificateExtensions.Add(
            new X509KeyUsageExtension(
                X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.KeyEncipherment,
                false));
        request.CertificateExtensions.Add(
            new X509EnhancedKeyUsageExtension(
                new OidCollection { new Oid("1.3.6.1.5.5.7.3.1") },
                false));

        return request.CreateSelfSigned(notBefore, notBefore.Add(validity));
    }

    public static X509Certificate2 CreateLocal(DateTimeOffset notBefore, TimeSpan validity) =>
        Create(CertificateEndpoints.Local, ManagedSubjectPrefix, notBefore, validity);

    public static byte[] ExportPfx(X509Certificate2 certificate, string password)
    {
        ArgumentNullException.ThrowIfNull(certificate);
        ArgumentNullException.ThrowIfNull(password);

#pragma warning disable SYSLIB0057 // Pfx export API is obsolete; store-based loading is preferred.
        return certificate.Export(X509ContentType.Pfx, password);
#pragma warning restore SYSLIB0057
    }

    public static byte[] ExportPublicCertificate(X509Certificate2 certificate)
    {
        ArgumentNullException.ThrowIfNull(certificate);
        return certificate.Export(X509ContentType.Cert);
    }
}
