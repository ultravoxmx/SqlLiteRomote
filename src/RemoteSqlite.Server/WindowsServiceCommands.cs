using System.ComponentModel;
using System.Diagnostics;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.ServiceProcess;
using Microsoft.Extensions.Configuration;
using Microsoft.Win32;

namespace RemoteSqlite.Server;

/// <summary>
/// Builds the command lines passed to <c>sc.exe</c>. The arguments are intentionally kept as a
/// single raw string: <c>sc.exe</c> does not accept the quoting produced by
/// <see cref="ProcessStartInfo.ArgumentList"/> for options such as <c>start= auto</c>.
/// </summary>
public static class ServiceCommandLine
{
    public const string ServiceName = "RemoteSqlite Server";
    public const string Description = "RemoteSqlite server with HTTPS admin console";

    public static string Create(string executablePath) =>
        $"create \"{ServiceName}\" binPath= \"{executablePath}\" start= auto DisplayName= \"{ServiceName}\"";

    public static string Configure(string executablePath) =>
        $"config \"{ServiceName}\" binPath= \"{executablePath}\" start= auto DisplayName= \"{ServiceName}\"";

    public static string SetDescription() => $"description \"{ServiceName}\" \"{Description}\"";

    public static string Delete() => $"delete \"{ServiceName}\"";
}

#pragma warning disable CA1416 // Every entry point checks OperatingSystem.IsWindows() first.

/// <summary>Implements the explicit Windows service commands exposed by the server executable.</summary>
internal static class WindowsServiceCommands
{
    private const string PasswordVariable = "REMOTESQLITE_CERTIFICATE_PASSWORD";
    private static readonly TimeSpan StartTimeout = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan StopTimeout = TimeSpan.FromSeconds(30);

    public static int Run(string[] args)
    {
        if (!OperatingSystem.IsWindows())
        {
            Console.Error.WriteLine("Windows service commands are available only on Windows.");
            return 1;
        }

        bool statusOnly = args.Contains("--service-status");
        if (!statusOnly && !IsAdministrator())
        {
            Console.Error.WriteLine("This command requires an elevated terminal (Run as administrator).");
            return 1;
        }

        try
        {
            if (args.Contains("--install-service"))
            {
                return Install();
            }

            if (args.Contains("--uninstall-service"))
            {
                return Uninstall();
            }

            if (args.Contains("--start-service"))
            {
                return Start();
            }

            if (args.Contains("--stop-service"))
            {
                return Stop();
            }

            if (statusOnly)
            {
                return Status();
            }

            Console.Error.WriteLine("Unknown service command.");
            return 1;
        }
        catch (Exception exception)
        {
            Console.Error.WriteLine($"Windows service command failed: {exception.Message}");
            return 1;
        }
    }

    private static int Install()
    {
        string executable = ResolveExecutable();
        string? existingImagePath = GetImagePath();

        if (existingImagePath is not null && !IsRemoteSqliteExecutable(existingImagePath))
        {
            throw new InvalidOperationException(
                $"A service named '{ServiceCommandLine.ServiceName}' already exists but belongs to "
                + $"another product (ImagePath: {existingImagePath}). Refusing to overwrite it.");
        }

        if (existingImagePath is not null)
        {
            if (!string.Equals(existingImagePath.Trim('"'), executable, StringComparison.OrdinalIgnoreCase))
            {
                Console.WriteLine($"Updating existing service to use {executable}");
            }

            StopIfRunning();
        }

        EnsureCertificateConfigured();
        EnsurePortsFree();

        string arguments = existingImagePath is null
            ? ServiceCommandLine.Create(executable)
            : ServiceCommandLine.Configure(executable);
        RunSc(arguments);

        try
        {
            RunSc(ServiceCommandLine.SetDescription());
        }
        catch (InvalidOperationException)
        {
            // The description is cosmetic; a failure here must not invalidate the installation.
        }

        PersistCertificatePassword();
        Start();

        Console.WriteLine($"Service '{ServiceCommandLine.ServiceName}' installed and running.");
        return 0;
    }

    private static int Uninstall()
    {
        if (GetImagePath() is null)
        {
            Console.WriteLine($"Service '{ServiceCommandLine.ServiceName}' is not installed.");
            return 0;
        }

        StopIfRunning();
        RunSc(ServiceCommandLine.Delete());
        Console.WriteLine(
            $"Service '{ServiceCommandLine.ServiceName}' removed. The certificate and files were left in place.");
        return 0;
    }

    private static int Start()
    {
        if (GetImagePath() is null)
        {
            throw new InvalidOperationException(
                $"Service '{ServiceCommandLine.ServiceName}' is not installed. Run --install-service first.");
        }

        using var controller = new ServiceController(ServiceCommandLine.ServiceName);
        if (controller.Status == ServiceControllerStatus.Running)
        {
            Console.WriteLine($"Service '{ServiceCommandLine.ServiceName}' is already running.");
            return 0;
        }

        EnsurePortsFree();

        try
        {
            controller.Start();
        }
        catch (InvalidOperationException exception)
        {
            string detail = exception.InnerException is Win32Exception win32
                ? $"Win32 error {win32.NativeErrorCode}: {win32.Message}"
                : exception.Message;
            throw new InvalidOperationException(
                $"Cannot start service '{ServiceCommandLine.ServiceName}': {detail}. "
                + "Check Event Viewer → Windows Logs → Application. Another RemoteSqlite.Server "
                + "instance may already be listening on the configured TCP/HTTPS ports.",
                exception);
        }

        try
        {
            controller.WaitForStatus(ServiceControllerStatus.Running, StartTimeout);
        }
        catch (System.ServiceProcess.TimeoutException)
        {
            throw new InvalidOperationException(
                $"Service '{ServiceCommandLine.ServiceName}' did not reach the Running state within "
                + $"{StartTimeout.TotalSeconds:0} seconds. Check Event Viewer → Windows Logs → Application "
                + "for RemoteSqlite.Server errors (missing HTTPS certificate or password).");
        }

        Console.WriteLine($"Service '{ServiceCommandLine.ServiceName}' started.");
        return 0;
    }

    private static int Stop()
    {
        if (GetImagePath() is null)
        {
            Console.WriteLine($"Service '{ServiceCommandLine.ServiceName}' is not installed.");
            return 0;
        }

        StopIfRunning();
        Console.WriteLine($"Service '{ServiceCommandLine.ServiceName}' is stopped.");
        return 0;
    }

    private static int Status()
    {
        string? imagePath = GetImagePath();
        if (imagePath is null)
        {
            Console.WriteLine($"Service '{ServiceCommandLine.ServiceName}': not installed.");
            return 0;
        }

        using var controller = new ServiceController(ServiceCommandLine.ServiceName);
        Console.WriteLine($"Service : {ServiceCommandLine.ServiceName}");
        Console.WriteLine($"Status  : {controller.Status}");
        Console.WriteLine($"Startup : {controller.StartType}");
        Console.WriteLine($"Path    : {imagePath.Trim('"')}");
        return 0;
    }

    private static void StopIfRunning()
    {
        using var controller = new ServiceController(ServiceCommandLine.ServiceName);
        if (controller.Status == ServiceControllerStatus.Stopped)
        {
            return;
        }

        controller.Stop();
        try
        {
            controller.WaitForStatus(ServiceControllerStatus.Stopped, StopTimeout);
        }
        catch (System.ServiceProcess.TimeoutException)
        {
            throw new InvalidOperationException(
                $"Service '{ServiceCommandLine.ServiceName}' did not stop within "
                + $"{StopTimeout.TotalSeconds:0} seconds.");
        }
    }

    private static void EnsureCertificateConfigured()
    {
        IConfiguration configuration = new ConfigurationBuilder()
            .SetBasePath(AppContext.BaseDirectory)
            .AddJsonFile("appsettings.json", optional: true)
            .Build();

        bool useDevelopmentCertificate = bool.TryParse(configuration["Admin:UseDevelopmentCertificate"], out bool useDev) && useDev;
        string? thumbprint = configuration["Admin:CertificateThumbprint"];
        string? certificatePath = configuration["Admin:CertificatePath"];

        if (useDevelopmentCertificate
            || !string.IsNullOrWhiteSpace(thumbprint)
            || (!string.IsNullOrWhiteSpace(certificatePath) && File.Exists(certificatePath)))
        {
            return;
        }

        throw new InvalidOperationException(
            "The HTTPS certificate is not configured on this machine. Run "
            + "'RemoteSqlite.Server.exe --setup-certificate' from an elevated terminal with "
            + "REMOTESQLITE_CERTIFICATE_PASSWORD set, then retry --install-service.");
    }

    private static void EnsurePortsFree()
    {
        (int tcpPort, int adminPort) = ReadConfiguredPorts();
        int[] occupied = IPGlobalProperties.GetIPGlobalProperties()
            .GetActiveTcpListeners()
            .Where(listener => listener.Port == tcpPort || listener.Port == adminPort)
            .Select(listener => listener.Port)
            .Distinct()
            .ToArray();

        if (occupied.Length > 0)
        {
            throw new InvalidOperationException(
                $"Port(s) {string.Join(", ", occupied)} are already in use. Close the other "
                + "RemoteSqlite.Server instance (console or service) or change the ports in "
                + "appsettings.json, then retry.");
        }
    }

    private static (int TcpPort, int AdminPort) ReadConfiguredPorts()
    {
        try
        {
            IConfiguration configuration = new ConfigurationBuilder()
                .SetBasePath(AppContext.BaseDirectory)
                .AddJsonFile("appsettings.json", optional: true)
                .Build();
            int tcpPort = int.TryParse(configuration["RemoteSqlite:Port"], out int tcp) ? tcp : 5555;
            int adminPort = int.TryParse(configuration["Admin:Port"], out int admin) ? admin : 5599;
            return (tcpPort, adminPort);
        }
        catch (Exception)
        {
            return (5555, 5599);
        }
    }

    private static string ResolveExecutable()
    {
        string? processPath = Environment.ProcessPath;
        if (!string.IsNullOrEmpty(processPath)
            && string.Equals(
                Path.GetFileName(processPath), "RemoteSqlite.Server.exe", StringComparison.OrdinalIgnoreCase)
            && File.Exists(processPath))
        {
            return processPath;
        }

        string candidate = Path.Combine(AppContext.BaseDirectory, "RemoteSqlite.Server.exe");
        if (File.Exists(candidate))
        {
            return candidate;
        }

        throw new InvalidOperationException(
            "RemoteSqlite.Server.exe was not found. Publish the server and run the published executable "
            + "before installing the service ('dotnet run' cannot be registered as a service).");
    }

    private static string? GetImagePath()
    {
        using RegistryKey? key = Registry.LocalMachine.OpenSubKey(
            $@"SYSTEM\CurrentControlSet\Services\{ServiceCommandLine.ServiceName}");
        return key?.GetValue("ImagePath") as string;
    }

    private static bool IsRemoteSqliteExecutable(string imagePath) =>
        imagePath.Contains("RemoteSqlite", StringComparison.OrdinalIgnoreCase);

    private static bool IsAdministrator()
    {
        using WindowsIdentity identity = WindowsIdentity.GetCurrent();
        return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
    }

    internal static void PersistCertificatePassword()
    {
        string? password = Environment.GetEnvironmentVariable(PasswordVariable);
        if (!string.IsNullOrEmpty(password))
        {
            const string key = @"HKEY_LOCAL_MACHINE\SYSTEM\CurrentControlSet\Control\Session Manager\Environment";
            Registry.SetValue(key, PasswordVariable, password, RegistryValueKind.String);
            BroadcastEnvironmentChange();
            return;
        }

        string? machinePassword = Registry.GetValue(
            @"HKEY_LOCAL_MACHINE\SYSTEM\CurrentControlSet\Control\Session Manager\Environment",
            PasswordVariable,
            null) as string;
        if (string.IsNullOrEmpty(machinePassword))
        {
            Console.WriteLine(
                $"Note: {PasswordVariable} is not set. The service may not be able to load the HTTPS "
                + "certificate. Run --setup-certificate with the variable set first.");
        }
    }

    private static void RunSc(string arguments)
    {
        var start = new ProcessStartInfo
        {
            FileName = "sc.exe",
            Arguments = arguments,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };

        using Process process = Process.Start(start)
            ?? throw new InvalidOperationException("Could not start sc.exe.");
        string output = process.StandardOutput.ReadToEnd();
        string error = process.StandardError.ReadToEnd();
        process.WaitForExit();

        if (process.ExitCode != 0)
        {
            throw new InvalidOperationException(
                $"sc.exe failed with exit code {process.ExitCode}: {error.Trim()} {output.Trim()}");
        }
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr SendMessageTimeout(
        IntPtr hWnd, uint msg, UIntPtr wParam, string lParam, uint flags, uint timeout, out UIntPtr result);

    private static void BroadcastEnvironmentChange()
    {
        try
        {
            SendMessageTimeout(
                new IntPtr(0xffff), 0x001A, UIntPtr.Zero, "Environment", 0x0002, 2000, out _);
        }
        catch (Exception exception)
        {
            Console.WriteLine(
                $"Note: running processes were not notified about the environment change: {exception.Message}");
        }
    }
}

#pragma warning restore CA1416
