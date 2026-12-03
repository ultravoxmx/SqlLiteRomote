using System.Diagnostics;
using System.Security.Principal;
using System.Security.Cryptography.X509Certificates;

namespace RemoteSqlite.Security;

/// <summary>Outcome of a privileged certificate setup or removal.</summary>
public sealed record CertificateSetupReport(
    string? Thumbprint,
    bool CreatedNewCertificate,
    bool TrustInstalled,
    IReadOnlyList<string> Warnings,
    CertificateValidationResult? Validation);

/// <summary>
/// Performs the privileged certificate operations. Intended to be invoked explicitly by the
/// setup command, never by the ordinary server startup path.
/// </summary>
public sealed class CertificateSetupService
{
    private const string AdministratorsSid = "*S-1-5-32-544";

    private readonly ManagedCertificateRegistry _registry;

    public CertificateSetupService(ManagedCertificateRegistry registry)
    {
        _registry = registry;
    }

    public CertificateSetupReport Setup(CertificateSetupOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        options.Validate();
        EnsureWindowsAdministrator();

        _registry.Load();
        var warnings = new List<string>();

        X509Certificate2? certificate = LoadManagedCertificate();
        bool created = false;

        if (certificate is not null)
        {
            CertificateValidationResult existing = CertificateInspector.Validate(
                certificate, options.Endpoints, requirePrivateKey: true);
            if (!existing.IsValid)
            {
                warnings.Add("The managed certificate is no longer valid; a replacement will be created.");
                certificate.Dispose();
                certificate = null;
            }
        }

        byte[]? pfx = null;
        if (certificate is null)
        {
            certificate = LocalCertificateFactory.Create(
                options.Endpoints, options.Subject, DateTimeOffset.UtcNow.AddDays(-1), options.Validity);
            pfx = LocalCertificateFactory.ExportPfx(certificate, options.PfxPassword);

            // CreateSelfSigned uses an ephemeral key on Windows. Importing from the PFX with
            // MachineKeySet | PersistKeySet makes the private key available to LocalSystem.
#pragma warning disable SYSLIB0057
            using X509Certificate2 persisted = new(
                pfx,
                options.PfxPassword,
                X509KeyStorageFlags.MachineKeySet
                    | X509KeyStorageFlags.PersistKeySet
                    | X509KeyStorageFlags.Exportable);
#pragma warning restore SYSLIB0057
            InstallInMachineStore(persisted);
            _registry.Save(certificate.Thumbprint);
            created = true;
        }

        Directory.CreateDirectory(options.OutputDirectory);
        pfx ??= LocalCertificateFactory.ExportPfx(certificate, options.PfxPassword);
        File.WriteAllBytes(options.PfxPath, pfx);
        File.WriteAllBytes(
            options.PublicCertificatePath,
            LocalCertificateFactory.ExportPublicCertificate(certificate));
        ApplyRestrictiveAcl(options.OutputDirectory, options.ServiceAccount);

        bool trustInstalled = false;
        if (options.InstallLocalTrust)
        {
            trustInstalled = InstallLocalTrust(certificate.Thumbprint);
        }

        using X509Certificate2? stored = LoadManagedCertificate();
        CertificateValidationResult validation = CertificateInspector.Validate(
            stored ?? certificate, options.Endpoints, requirePrivateKey: true);

        return new CertificateSetupReport(
            certificate.Thumbprint, created, trustInstalled, warnings, validation);
    }

    public CertificateSetupReport Describe(CertificateSetupOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        EnsureWindowsAdministrator();
        _registry.Load();

        using X509Certificate2? certificate = LoadManagedCertificate();
        CertificateValidationResult? validation = certificate is null
            ? null
            : CertificateInspector.Validate(certificate, options.Endpoints, requirePrivateKey: true);

        return new CertificateSetupReport(
            certificate?.Thumbprint, false, false, Array.Empty<string>(), validation);
    }

    public CertificateSetupReport Remove(CertificateSetupOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        EnsureWindowsAdministrator();
        _registry.Load();

        string? thumbprint = _registry.Thumbprint;
        if (thumbprint is null)
        {
            return new CertificateSetupReport(null, false, false,
                new[] { "No RemoteSqlite-managed certificate is registered." }, null);
        }

        RemoveFromStore(StoreName.My, thumbprint);
        RemoveFromStore(StoreName.Root, thumbprint);

        DeleteIfExists(options.PfxPath);
        DeleteIfExists(options.PublicCertificatePath);
        _registry.Clear();

        return new CertificateSetupReport(thumbprint, false, false,
            new[] { "Managed certificate removed." }, null);
    }

    private X509Certificate2? LoadManagedCertificate()
    {
        string? thumbprint = _registry.Thumbprint;
        if (thumbprint is null)
        {
            return null;
        }

        using var store = new X509Store(StoreName.My, StoreLocation.LocalMachine);
        store.Open(OpenFlags.ReadOnly);
        X509Certificate2Collection found = store.Certificates.Find(
            X509FindType.FindByThumbprint, thumbprint, validOnly: false);
        return found.Count == 0 ? null : new X509Certificate2(found[0]);
    }

    private static void InstallInMachineStore(X509Certificate2 certificate)
    {
        using var store = new X509Store(StoreName.My, StoreLocation.LocalMachine);
        store.Open(OpenFlags.ReadWrite);
        store.Add(certificate);
    }

    private static bool InstallLocalTrust(string thumbprint)
    {
        using var source = new X509Store(StoreName.My, StoreLocation.LocalMachine);
        source.Open(OpenFlags.ReadOnly);
        X509Certificate2Collection found = source.Certificates.Find(
            X509FindType.FindByThumbprint, thumbprint, validOnly: false);
        if (found.Count == 0)
        {
            throw new InvalidOperationException(
                "The managed certificate was not found in LocalMachine\\My after installation.");
        }

        using var root = new X509Store(StoreName.Root, StoreLocation.LocalMachine);
        root.Open(OpenFlags.ReadWrite);
        X509Certificate2Collection existing = root.Certificates.Find(
            X509FindType.FindByThumbprint, thumbprint, validOnly: false);
        if (existing.Count > 0)
        {
            return false;
        }

#pragma warning disable SYSLIB0057
        using var publicOnly = new X509Certificate2(found[0].Export(X509ContentType.Cert));
#pragma warning restore SYSLIB0057
        root.Add(publicOnly);
        return true;
    }

    private static void RemoveFromStore(StoreName storeName, string thumbprint)
    {
        using var store = new X509Store(storeName, StoreLocation.LocalMachine);
        store.Open(OpenFlags.ReadWrite);
        X509Certificate2Collection found = store.Certificates.Find(
            X509FindType.FindByThumbprint, thumbprint, validOnly: false);
        if (found.Count > 0)
        {
            store.RemoveRange(found);
        }
    }

    private static void ApplyRestrictiveAcl(string directory, string? serviceAccount)
    {
        var arguments = new List<string> { directory, "/inheritance:r", "/grant:r", AdministratorsSid + ":(OI)(CI)F" };
        if (!string.IsNullOrWhiteSpace(serviceAccount))
        {
            arguments.Add($"{serviceAccount}:(OI)(CI)F");
        }

        RunIcacls(arguments);
        foreach (string file in Directory.GetFiles(directory))
        {
            RunIcacls(new List<string> { file, "/inheritance:r", "/grant:r", AdministratorsSid + ":F" });
        }
    }

    private static void RunIcacls(IReadOnlyList<string> arguments)
    {
        var start = new ProcessStartInfo
        {
            FileName = "icacls.exe",
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };

        foreach (string argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }

        using Process process = Process.Start(start)
            ?? throw new InvalidOperationException("Could not start icacls.exe to protect the certificate files.");
        string output = process.StandardOutput.ReadToEnd();
        string error = process.StandardError.ReadToEnd();
        process.WaitForExit();

        if (process.ExitCode != 0)
        {
            throw new InvalidOperationException(
                $"icacls.exe failed with exit code {process.ExitCode}: {error.Trim()}\n{output.Trim()}");
        }
    }

    private static void EnsureWindowsAdministrator()
    {
        if (!OperatingSystem.IsWindows())
        {
            throw new PlatformNotSupportedException(
                "Certificate setup is only supported on Windows.");
        }

        using var identity = WindowsIdentity.GetCurrent();
        var principal = new WindowsPrincipal(identity);
        if (!principal.IsInRole(WindowsBuiltInRole.Administrator))
        {
            throw new InvalidOperationException(
                "Certificate setup requires an elevated terminal (Run as administrator).");
        }
    }

    private static void DeleteIfExists(string path)
    {
        if (File.Exists(path))
        {
            File.Delete(path);
        }
    }
}
