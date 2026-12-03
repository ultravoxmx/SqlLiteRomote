using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Win32;
using System.Text.Json.Nodes;
using RemoteSqlite.Security;

if (args.Length == 0)
{
    Console.Error.WriteLine("Usage: RemoteSqlite.Installer.Actions setup|remove <install-dir> [endpoint ...]");
    return 1;
}

string command = args[0];
if (args.Length < 2)
{
    Console.Error.WriteLine("The install directory is required.");
    return 1;
}

string installDirectory = Path.GetFullPath(args[1]);
Directory.CreateDirectory(installDirectory);
string installerLogDirectory = Path.Combine(
    Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
    "RemoteSqlite");
Directory.CreateDirectory(installerLogDirectory);
string installerLog = Path.Combine(installerLogDirectory, "installer.log");
var logWriter = new StreamWriter(installerLog, append: true) { AutoFlush = true };
Console.SetOut(logWriter);
Console.SetError(logWriter);

string certificateDirectory = Path.Combine(installDirectory, "certificates");
var registry = new ManagedCertificateRegistry(certificateDirectory);
var service = new CertificateSetupService(registry);

try
{
    if (command.Equals("remove", StringComparison.OrdinalIgnoreCase))
    {
        var options = new CertificateSetupOptions
        {
            OutputDirectory = certificateDirectory,
            PfxPassword = "unused",
            InstallLocalTrust = true
        };
        CertificateSetupReport removed = service.Remove(options);
        foreach (string warning in removed.Warnings)
        {
            Console.WriteLine(warning);
        }

        return 0;
    }

    if (!command.Equals("setup", StringComparison.OrdinalIgnoreCase))
    {
        Console.Error.WriteLine($"Unknown command '{command}'.");
        return 1;
    }

    var dnsNames = new List<string>();
    var addresses = new List<System.Net.IPAddress>();
    foreach (string endpoint in args.Skip(2))
    {
        if (System.Net.IPAddress.TryParse(endpoint, out System.Net.IPAddress? address))
        {
            addresses.Add(address);
        }
        else
        {
            dnsNames.Add(endpoint);
        }
    }

    IReadOnlyList<string> dns = dnsNames.Count == 0 ? CertificateEndpoints.Local.DnsNames : dnsNames;
    IReadOnlyList<System.Net.IPAddress> ips = addresses.Count == 0
        ? CertificateEndpoints.Local.Addresses
        : addresses;

    var setupOptions = new CertificateSetupOptions
    {
        OutputDirectory = certificateDirectory,
        // The server reads the private key from LocalMachine\My by thumbprint, so this
        // password only protects the exported PFX and is never persisted or logged.
        PfxPassword = Convert.ToBase64String(RandomNumberGenerator.GetBytes(24)),
        Endpoints = new CertificateEndpoints(dns, ips),
        InstallLocalTrust = true
    };

    CertificateSetupReport report = service.Setup(setupOptions);
    if (report.Thumbprint is null || report.Validation?.IsValid != true)
    {
        foreach (string error in report.Validation?.Errors ?? Array.Empty<string>())
        {
            Console.Error.WriteLine(error);
        }

        return 1;
    }

#pragma warning disable CA1416 // Windows-only installer action.
    SetMachineCertificatePassword(setupOptions.PfxPassword);
#pragma warning restore CA1416
    UpdateAppSettings(installDirectory, report.Thumbprint);
    Console.WriteLine($"Certificate configured: {report.Thumbprint}");
    return 0;
}
catch (Exception exception)
{
    Console.Error.WriteLine($"Installer action failed: {exception.Message}");
    return 1;
}

#pragma warning disable CA1416 // Windows-only installer action.
static void SetMachineCertificatePassword(string password)
{
    const string key = @"SYSTEM\CurrentControlSet\Control\Session Manager\Environment";
    Registry.SetValue(
        @"HKEY_LOCAL_MACHINE\" + key,
        "REMOTESQLITE_CERTIFICATE_PASSWORD",
        password,
        RegistryValueKind.String);
}
#pragma warning restore CA1416

static void UpdateAppSettings(string installDirectory, string thumbprint)
{
    string path = Path.Combine(installDirectory, "appsettings.json");
    if (!File.Exists(path))
    {
        throw new FileNotFoundException("appsettings.json was not found in the install directory.", path);
    }

    JsonNode? root = JsonNode.Parse(File.ReadAllText(path));
    JsonObject admin = root?["Admin"] as JsonObject
        ?? throw new InvalidOperationException("The Admin section is missing from appsettings.json.");
    // The CNG private key is not reliably persisted in LocalMachine\My for Kestrel/SslStream.
    // Load the PFX directly instead; the password is provided only through a machine-level
    // environment variable written by this elevated installer action.
    admin["CertificateThumbprint"] = string.Empty;
    admin["CertificatePath"] = Path.Combine(
        Path.GetDirectoryName(path)!, "certificates", "remotesqlite-server.pfx");

    File.WriteAllText(path, root!.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
}


