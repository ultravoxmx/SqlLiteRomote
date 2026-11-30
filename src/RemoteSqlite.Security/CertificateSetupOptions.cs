namespace RemoteSqlite.Security;

/// <summary>Options for the privileged certificate setup command.</summary>
public sealed class CertificateSetupOptions
{
    /// <summary>Directory containing the exported PFX and public certificate.</summary>
    public string OutputDirectory { get; set; } = string.Empty;

    public string PfxFileName { get; set; } = "remotesqlite-server.pfx";

    public string PublicFileName { get; set; } = "remotesqlite-server.crt";

    /// <summary>Never read from a distributed appsettings.json; supplied by the caller.</summary>
    public string PfxPassword { get; set; } = string.Empty;

    public CertificateEndpoints Endpoints { get; set; } = CertificateEndpoints.Local;

    public string Subject { get; set; } = LocalCertificateFactory.ManagedSubjectPrefix;

    public TimeSpan Validity { get; set; } = TimeSpan.FromDays(365);

    /// <summary>Local profile imports trust; remote profile only exports the public certificate.</summary>
    public bool InstallLocalTrust { get; set; } = true;

    /// <summary>Windows account that will read the private key from the store.</summary>
    public string? ServiceAccount { get; set; }

    public string PfxPath => Path.Combine(OutputDirectory, PfxFileName);

    public string PublicCertificatePath => Path.Combine(OutputDirectory, PublicFileName);

    public void Validate()
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(OutputDirectory);
        ArgumentException.ThrowIfNullOrEmpty(PfxPassword);
        if (Validity <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(Validity), "Validity must be positive.");
        }
    }
}
