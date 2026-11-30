using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using RemoteSqlite.Security;

const string ServiceName = "RemoteSqlite Server";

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
        RemoveService();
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

    UpdateAppSettings(installDirectory, report.Thumbprint);
    EnsureService(installDirectory);
    Console.WriteLine($"Certificate configured: {report.Thumbprint}");
    return 0;
}
catch (Exception exception)
{
    Console.Error.WriteLine($"Installer action failed: {exception.Message}");
    return 1;
}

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
    admin["CertificateThumbprint"] = thumbprint;
    admin["CertificatePath"] = string.Empty;

    File.WriteAllText(path, root!.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
}

static void EnsureService(string installDirectory)
{
    string executable = Path.Combine(installDirectory, "RemoteSqlite.Server.exe");
    if (!File.Exists(executable))
    {
        throw new FileNotFoundException("RemoteSqlite.Server.exe was not found.", executable);
    }

    int result;
    if (RunSc("query", ServiceName) == 0)
    {
        result = RunSc("config", ServiceName, $"binPath= \"{executable}\"", "start= auto");
    }
    else
    {
        result = RunSc("create", ServiceName, $"binPath= \"{executable}\"", "start= auto");
    }

    if (result != 0)
    {
        throw new InvalidOperationException($"sc.exe could not configure the service (exit code {result}).");
    }

    result = RunSc("start", ServiceName);
    if (result != 0)
    {
        Console.Error.WriteLine($"Warning: the service could not be started (exit code {result}).");
    }
}

static void RemoveService()
{
    if (RunSc("query", ServiceName) != 0)
    {
        return;
    }

    RunSc("stop", ServiceName);
    RunSc("delete", ServiceName);
}

static int RunSc(params string[] arguments)
{
    var start = new ProcessStartInfo
    {
        FileName = "sc.exe",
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
        ?? throw new InvalidOperationException("Could not start sc.exe.");
    string output = process.StandardOutput.ReadToEnd();
    string error = process.StandardError.ReadToEnd();
    process.WaitForExit();

    if (!string.IsNullOrWhiteSpace(output))
    {
        Console.WriteLine(output.Trim());
    }

    if (!string.IsNullOrWhiteSpace(error))
    {
        Console.Error.WriteLine(error.Trim());
    }

    return process.ExitCode;
}
