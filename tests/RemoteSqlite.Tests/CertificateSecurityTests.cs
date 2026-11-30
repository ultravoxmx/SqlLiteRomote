using System.Net;
using System.Security.Cryptography.X509Certificates;
using RemoteSqlite.Security;

namespace RemoteSqlite.Tests;

public sealed class CertificateSecurityTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 30, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void GeneratedLocalCertificateCoversLocalEndpoints()
    {
        using X509Certificate2 certificate =
            LocalCertificateFactory.CreateLocal(Now.AddDays(-1), TimeSpan.FromDays(30));

        CertificateValidationResult result = CertificateInspector.Validate(
            certificate, CertificateEndpoints.Local, requirePrivateKey: true, now: Now);

        Assert.True(result.IsValid);
        Assert.Empty(result.Errors);
        Assert.True(result.HasPrivateKey);
        Assert.Contains("DNS:localhost", result.SanNames);
        Assert.Contains($"IP:{IPAddress.Loopback}", result.SanNames);
        Assert.Contains($"IP:{IPAddress.IPv6Loopback}", result.SanNames);
    }

    [Fact]
    public void ExpiredCertificateIsRejected()
    {
        using X509Certificate2 certificate =
            LocalCertificateFactory.CreateLocal(Now.AddDays(-40), TimeSpan.FromDays(30));

        CertificateValidationResult result = CertificateInspector.Validate(
            certificate, CertificateEndpoints.Local, requirePrivateKey: true, now: Now);

        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, error => error.Contains("expired", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void WrongSanIsRejected()
    {
        using X509Certificate2 certificate = LocalCertificateFactory.Create(
            new CertificateEndpoints(new[] { "example.test" }, Array.Empty<IPAddress>()),
            "CN=RemoteSqlite Test",
            Now.AddDays(-1),
            TimeSpan.FromDays(30));

        CertificateValidationResult result = CertificateInspector.Validate(
            certificate, CertificateEndpoints.Local, requirePrivateKey: true, now: Now);

        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, error => error.Contains("localhost", StringComparison.Ordinal));
        Assert.Contains(result.Errors, error => error.Contains("127.0.0.1", StringComparison.Ordinal));
    }

    [Fact]
    public void PfxAndPublicCertificateCanBeExported()
    {
        using X509Certificate2 certificate =
            LocalCertificateFactory.CreateLocal(Now.AddDays(-1), TimeSpan.FromDays(30));

        byte[] pfx = LocalCertificateFactory.ExportPfx(certificate, "test-password");
        byte[] publicCertificate = LocalCertificateFactory.ExportPublicCertificate(certificate);

        Assert.NotEmpty(pfx);
        Assert.NotEmpty(publicCertificate);
        Assert.NotEqual(pfx, publicCertificate);
    }

    [Fact]
    public void ManagedThumbprintRoundTrips()
    {
        string directory = Path.Combine(Path.GetTempPath(), "rs-cert-registry-" + Guid.NewGuid().ToString("N"));
        try
        {
            var registry = new ManagedCertificateRegistry(directory);
            registry.Save("abcdef0123456789");

            var reopened = new ManagedCertificateRegistry(directory);
            reopened.Load();
            Assert.Equal("ABCDEF0123456789", reopened.Thumbprint);

            reopened.Clear();
            Assert.Null(reopened.Thumbprint);
        }
        finally
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }
}
