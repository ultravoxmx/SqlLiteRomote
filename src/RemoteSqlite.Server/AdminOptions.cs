using Microsoft.Extensions.Configuration;

namespace RemoteSqlite.Server;

public sealed class AdminOptions
{
    public string BindAddress { get; set; } = "127.0.0.1";

    public int Port { get; set; } = 5599;

    public string CertificatePath { get; set; } = string.Empty;

    public string CertificatePassword { get; set; } = string.Empty;

    public string? Username { get; set; }

    public string? Password { get; set; }

    public static AdminOptions FromConfiguration(IConfiguration configuration)
    {
        IConfigurationSection section = configuration.GetSection("Admin");
        var options = new AdminOptions();

        options.BindAddress = section["BindAddress"] ?? options.BindAddress;
        options.CertificatePath = section["CertificatePath"] ?? options.CertificatePath;
        options.CertificatePassword = section["CertificatePassword"] ?? options.CertificatePassword;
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
    }
}
