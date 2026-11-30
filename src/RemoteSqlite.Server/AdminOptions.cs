using Microsoft.Extensions.Configuration;

namespace RemoteSqlite.Server;

public sealed class AdminOptions
{
    public string BindAddress { get; set; } = "127.0.0.1";

    public int Port { get; set; } = 5599;

    public string CertificatePath { get; set; } = string.Empty;

    /// <summary>Thumbprint of a certificate in LocalMachine\My; preferred over a PFX file.</summary>
    public string CertificateThumbprint { get; set; } = string.Empty;

    /// <summary>PFX password, read only from the environment, never from appsettings.json.</summary>
    public string CertificatePassword { get; set; } = string.Empty;

    /// <summary>Development only: fall back to the ASP.NET Core development certificate.</summary>
    public bool UseDevelopmentCertificate { get; set; }

    public string? Username { get; set; }

    public string? Password { get; set; }

    public static AdminOptions FromConfiguration(IConfiguration configuration)
    {
        IConfigurationSection section = configuration.GetSection("Admin");
        var options = new AdminOptions();

        options.BindAddress = section["BindAddress"] ?? options.BindAddress;
        options.CertificatePath = section["CertificatePath"] ?? options.CertificatePath;
        options.CertificateThumbprint = section["CertificateThumbprint"] ?? options.CertificateThumbprint;
        options.CertificatePassword =
            Environment.GetEnvironmentVariable("REMOTESQLITE_CERTIFICATE_PASSWORD") ?? string.Empty;
        options.UseDevelopmentCertificate =
            bool.TryParse(section["UseDevelopmentCertificate"], out bool useDev) && useDev;
        string? username = section["Username"];
        string? password = section["Password"];
        options.Username = string.IsNullOrWhiteSpace(username) ? null : username;
        options.Password = string.IsNullOrEmpty(password) ? null : password;

        if (int.TryParse(section["Port"], out int port))
        {
            options.Port = port;
        }

        Validate(options);
        return options;
    }

    public static void Validate(AdminOptions options)
    {
        if (options.Port is < 1 or > 65535)
        {
            throw new ArgumentOutOfRangeException(nameof(options.Port), "Admin port must be between 1 and 65535.");
        }

        if (string.IsNullOrWhiteSpace(options.BindAddress))
        {
            throw new ArgumentException("Admin BindAddress is required.", nameof(options));
        }

        if (!string.IsNullOrWhiteSpace(options.CertificatePath) && !File.Exists(options.CertificatePath))
        {
            throw new FileNotFoundException("The admin HTTPS certificate was not found.", options.CertificatePath);
        }

        if (!string.IsNullOrWhiteSpace(options.CertificatePath)
            && !string.IsNullOrWhiteSpace(options.CertificateThumbprint))
        {
            throw new ArgumentException(
                "Configure either Admin:CertificateThumbprint or Admin:CertificatePath, not both.",
                nameof(options));
        }
    }
}
