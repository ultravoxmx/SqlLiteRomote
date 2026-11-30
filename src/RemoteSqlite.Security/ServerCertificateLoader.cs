using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace RemoteSqlite.Security;

/// <summary>Result of resolving the certificate used by Kestrel.</summary>
public sealed record ServerCertificateLoadResult(
    X509Certificate2? Certificate,
    CertificateValidationResult? Validation,
    string? Error)
{
    public bool Success => Certificate is not null && Validation?.IsValid == true;
}

/// <summary>
/// Loads and validates the server certificate without privileged operations. The private key
/// must already be accessible to the account running the service.
/// </summary>
public static class ServerCertificateLoader
{
    public static ServerCertificateLoadResult Load(
        string? thumbprint,
        string? pfxPath,
        string? password,
        CertificateEndpoints expected)
    {
        ArgumentNullException.ThrowIfNull(expected);

        X509Certificate2? certificate;
        string source;

        if (!string.IsNullOrWhiteSpace(thumbprint))
        {
            certificate = LoadFromStore(thumbprint, out string? storeError);
            source = "LocalMachine\\My";
            if (certificate is null)
            {
                return new ServerCertificateLoadResult(null, null,
                    $"No certificate with thumbprint '{thumbprint}' was found in {source}. {storeError}");
            }
        }
        else if (!string.IsNullOrWhiteSpace(pfxPath))
        {
            if (!File.Exists(pfxPath))
            {
                return new ServerCertificateLoadResult(null, null,
                    $"The configured certificate file was not found: '{pfxPath}'.");
            }

#pragma warning disable SYSLIB0057
            certificate = X509CertificateLoader.LoadPkcs12FromFile(pfxPath, password ?? string.Empty);
#pragma warning restore SYSLIB0057
            source = pfxPath;
        }
        else
        {
            return new ServerCertificateLoadResult(null, null,
                "No HTTPS certificate is configured. Run 'remotesqlite-server --setup-certificate' first, "
                + "or set Admin:CertificateThumbprint / Admin:CertificatePath.");
        }

        CertificateValidationResult validation =
            CertificateInspector.Validate(certificate, expected, requirePrivateKey: true);
        if (!validation.IsValid)
        {
            string details = string.Join(" ", validation.Errors);
            certificate.Dispose();
            return new ServerCertificateLoadResult(null, validation,
                $"The certificate from {source} is not valid for the configured endpoint: {details}");
        }

        return new ServerCertificateLoadResult(certificate, validation, null);
    }

    private static X509Certificate2? LoadFromStore(string thumbprint, out string? error)
    {
        error = null;
        try
        {
            using var store = new X509Store(StoreName.My, StoreLocation.LocalMachine);
            store.Open(OpenFlags.ReadOnly);
            X509Certificate2Collection found = store.Certificates.Find(
                X509FindType.FindByThumbprint, thumbprint.Trim().ToUpperInvariant(), validOnly: false);
            return found.Count == 0 ? null : new X509Certificate2(found[0]);
        }
        catch (Exception exception) when (exception is CryptographicException or InvalidOperationException)
        {
            error = exception.Message;
            return null;
        }
    }
}
