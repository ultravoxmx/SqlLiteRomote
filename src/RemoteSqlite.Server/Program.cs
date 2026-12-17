using System.Net;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Hosting.WindowsServices;
using RemoteSqlite.Security;
using RemoteSqlite.Server;

// Service management runs before any configuration is loaded: installing or removing the
// service must work even when appsettings.json is not complete yet.
if (args.Any(argument => argument is "--install-service" or "--uninstall-service"
    or "--start-service" or "--stop-service" or "--service-status"))
{
    return WindowsServiceCommands.Run(args);
}

var builder = WebApplication.CreateBuilder(new WebApplicationOptions
{
    Args = args,
    ContentRootPath = AppContext.BaseDirectory
});

if (OperatingSystem.IsWindows())
{
    builder.Host.UseWindowsService(options => options.ServiceName = "RemoteSqlite Server");
}

ServerOptions options = ServerOptions.FromConfiguration(builder.Configuration);
AdminOptions admin = AdminOptions.FromConfiguration(builder.Configuration);

string systemPath = Path.IsPathRooted(options.SystemDatabasePath)
    ? options.SystemDatabasePath
    : Path.Combine(options.DatabaseDirectory, options.SystemDatabasePath);
systemPath = Path.GetFullPath(systemPath);
options.SystemDatabasePath = systemPath;

if (args.Any(argument => argument is "--setup-certificate" or "--certificate-info" or "--remove-certificate"))
{
    return RunCertificateCommand(args, options, admin, systemPath);
}

var settingsStore = new SqliteSettingsStore(systemPath, RuntimeSettings.FromServerOptions(options));

builder.Services.AddSingleton(options);
builder.Services.AddSingleton(admin);
builder.Services.AddSingleton<ISettingsStore>(settingsStore);
builder.Services.AddSingleton<IAdminUserStore>(settingsStore);
builder.Services.AddSingleton(sp => new WriteQueueRegistry(
    TimeSpan.FromSeconds(options.ManagerIdleTimeoutSeconds),
    sp.GetRequiredService<ISettingsStore>()));
builder.Services.AddSingleton<DatabaseCatalog>();
builder.Services.AddSingleton<StatsNotifier>();
builder.Services.AddScoped<RemoteSqlite.Server.Components.Services.ConsoleStatsService>();
builder.Services.AddSingleton<RemoteSqliteListener>();
builder.Services.AddHostedService<SettingsCoordinator>();
builder.Services.AddHostedService<StatsBroadcaster>();
builder.Services.AddHostedService<Worker>();

builder.Services.AddRazorComponents().AddInteractiveServerComponents();
builder.Services.AddCascadingAuthenticationState();
builder.Services.AddHttpContextAccessor();
builder.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme)
    .AddCookie(cookie =>
    {
        cookie.LoginPath = "/login";
        cookie.LogoutPath = "/account/logout";
        cookie.Cookie.HttpOnly = true;
        cookie.Cookie.SecurePolicy = CookieSecurePolicy.Always;
        cookie.Cookie.SameSite = SameSiteMode.Strict;
        cookie.ExpireTimeSpan = TimeSpan.FromHours(8);
        cookie.SlidingExpiration = true;
    });
builder.Services.AddAuthorization();
builder.Services.AddAntiforgery();

// Needed when running straight from the build output instead of a published folder:
// Blazor's _framework assets come from the SDK manifest, not from wwwroot.
builder.WebHost.UseStaticWebAssets();

ServerCertificateLoadResult? certificateResult = null;
if (admin.UseDevelopmentCertificate)
{
    Console.WriteLine("HTTPS: using the ASP.NET Core development certificate (development only).");
}
else
{
    CertificateEndpoints endpoints = CertificateEndpoints.FromBindAddress(admin.BindAddress);
    certificateResult = ServerCertificateLoader.Load(
        admin.CertificateThumbprint,
        admin.CertificatePath,
        admin.CertificatePassword,
        endpoints);

    if (!certificateResult.Success)
    {
        Console.Error.WriteLine($"HTTPS certificate error: {certificateResult.Error}");
        return 1;
    }
}

builder.WebHost.ConfigureKestrel(kestrel =>
{
    kestrel.Listen(IPAddress.Parse(admin.BindAddress), admin.Port, listen =>
    {
        if (certificateResult?.Certificate is not null)
        {
            listen.UseHttps(certificateResult.Certificate);
        }
        else
        {
            listen.UseHttps();
        }
    });
});

var app = builder.Build();

if (certificateResult?.Validation is not null)
{
    CertificateValidationResult certificateInfo = certificateResult.Validation;
    app.Logger.LogInformation(
        "HTTPS certificate loaded: thumbprint={Thumbprint}, subject={Subject}, expires={Expires}, SAN={San}",
        certificateInfo.Thumbprint,
        certificateInfo.Subject,
        certificateInfo.NotAfter,
        string.Join(", ", certificateInfo.SanNames));
}

string seedUser = admin.Username ?? "admin";
string seedPassword;
if (!string.IsNullOrEmpty(admin.Password))
{
    seedPassword = admin.Password;
}
else
{
    seedPassword = Convert.ToBase64String(RandomNumberGenerator.GetBytes(18));
    app.Logger.LogWarning(
        "Admin console credentials generated: user={User} password={Password}. "
        + "Change them in the system database.",
        seedUser,
        seedPassword);
}

settingsStore.EnsureSeeded(seedUser, seedPassword);

app.UseStaticFiles();
app.UseAntiforgery();
app.UseAuthentication();
app.UseAuthorization();

app.MapRazorComponents<RemoteSqlite.Server.Components.App>().AddInteractiveServerRenderMode();

app.MapPost("/account/login", async (
    HttpContext context,
    IAdminUserStore users,
    IAntiforgery antiforgery) =>
{
    await antiforgery.ValidateRequestAsync(context);

    string username = context.Request.Form["username"].ToString();
    string password = context.Request.Form["password"].ToString();
    if (!users.ValidateCredentials(username, password))
    {
        context.Response.Redirect("/login?error=1");
        return;
    }

    ConsoleUser user = users.GetUser(username.Trim())!;
    var identity = new ClaimsIdentity(
        new[]
        {
            new Claim(ClaimTypes.Name, user.UserName),
            new Claim(ClaimTypes.Role, user.IsAdmin ? "Admin" : "User")
        },
        CookieAuthenticationDefaults.AuthenticationScheme);
    var principal = new ClaimsPrincipal(identity);
    await context.SignInAsync(CookieAuthenticationDefaults.AuthenticationScheme, principal);
    context.Response.Redirect("/");
});

app.MapPost("/account/logout", async (HttpContext context) =>
{
    await context.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
    context.Response.Redirect("/login");
});

try
{
    await app.RunAsync();
}
catch (OperationCanceledException) when (app.Lifetime.ApplicationStopping.IsCancellationRequested)
{
    // WindowsServiceLifetime can surface the SCM shutdown cancellation here. It is a normal stop.
}
return 0;

static int RunCertificateCommand(
    string[] args,
    ServerOptions options,
    AdminOptions admin,
    string systemPath)
{
    string dataDirectory = Path.GetDirectoryName(systemPath) ?? AppContext.BaseDirectory;
    string outputDirectory = GetArg(args, "--output-dir")
        ?? Path.Combine(dataDirectory, "certificates");

    var dnsNames = new List<string>();
    var addresses = new List<System.Net.IPAddress>();
    foreach (string endpoint in GetArgs(args, "--endpoint"))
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

    var setupOptions = new CertificateSetupOptions
    {
        OutputDirectory = outputDirectory,
        PfxPassword = Environment.GetEnvironmentVariable("REMOTESQLITE_CERTIFICATE_PASSWORD") ?? string.Empty,
        Endpoints = dnsNames.Count == 0 && addresses.Count == 0
            ? CertificateEndpoints.FromBindAddress(admin.BindAddress)
            : new CertificateEndpoints(dnsNames, addresses),
        InstallLocalTrust = !args.Contains("--no-trust"),
        ServiceAccount = GetArg(args, "--service-account")
    };

    try
    {
        var registry = new ManagedCertificateRegistry(Path.Combine(dataDirectory, "certificates"));
        var service = new CertificateSetupService(registry);

        CertificateSetupReport report;
        if (args.Contains("--setup-certificate"))
        {
            report = service.Setup(setupOptions);
        }
        else if (args.Contains("--remove-certificate"))
        {
            report = service.Remove(setupOptions);
        }
        else
        {
            report = service.Describe(setupOptions);
        }

        Console.WriteLine($"Thumbprint : {report.Thumbprint ?? "(none)"}");
        Console.WriteLine($"Created new: {report.CreatedNewCertificate}");
        Console.WriteLine($"Trust set  : {report.TrustInstalled}");
        foreach (string warning in report.Warnings)
        {
            Console.WriteLine($"Note       : {warning}");
        }

        if (report.Validation is not null)
        {
            Console.WriteLine($"Valid      : {report.Validation.IsValid}");
            Console.WriteLine($"Subject    : {report.Validation.Subject}");
            Console.WriteLine($"Expires    : {report.Validation.NotAfter:u}");
            Console.WriteLine($"SAN        : {string.Join(", ", report.Validation.SanNames)}");
            foreach (string error in report.Validation.Errors)
            {
                Console.Error.WriteLine($"Error      : {error}");
            }
        }

        if (report.Validation?.IsValid != false)
        {
            if (args.Contains("--setup-certificate"))
            {
                // The MSI does the same; without it a manually installed server has no way to
                // find the exported PFX, and the service never reaches the Running state.
                WindowsServiceCommands.PersistCertificatePassword();
                UpdateCertificateConfiguration(setupOptions.PfxPath);
            }
            else if (args.Contains("--remove-certificate"))
            {
                UpdateCertificateConfiguration(null);
            }
        }

        return report.Validation?.IsValid == false ? 1 : 0;
    }
    catch (Exception exception)
    {
        Console.Error.WriteLine($"Certificate command failed: {exception.Message}");
        return 1;
    }
}

static void UpdateCertificateConfiguration(string? certificatePath)
{
    string path = Path.Combine(AppContext.BaseDirectory, "appsettings.json");
    if (!File.Exists(path))
    {
        Console.Error.WriteLine($"Warning: appsettings.json was not found at '{path}'.");
        return;
    }

    JsonNode? root = JsonNode.Parse(File.ReadAllText(path));
    JsonObject admin = root?["Admin"] as JsonObject ?? new JsonObject();
    admin["CertificatePath"] = certificatePath ?? string.Empty;
    if (certificatePath is not null)
    {
        admin["CertificateThumbprint"] = string.Empty;
    }

    root ??= new JsonObject();
    root["Admin"] = admin;
    File.WriteAllText(path, root.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
}

static string? GetArg(string[] args, string name)
{
    IReadOnlyList<string> values = GetArgs(args, name);
    return values.Count == 0 ? null : values[0];
}

static IReadOnlyList<string> GetArgs(string[] args, string name)
{
    var values = new List<string>();
    for (int index = 0; index < args.Length - 1; index++)
    {
        if (args[index].Equals(name, StringComparison.OrdinalIgnoreCase))
        {
            values.Add(args[index + 1]);
        }
    }

    return values;
}
