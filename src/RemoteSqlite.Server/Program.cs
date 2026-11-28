using System.Net;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Hosting.WindowsServices;
using RemoteSqlite.Server;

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

var settingsStore = new SqliteSettingsStore(systemPath, RuntimeSettings.FromServerOptions(options));

builder.Services.AddSingleton(options);
builder.Services.AddSingleton(admin);
builder.Services.AddSingleton<ISettingsStore>(settingsStore);
builder.Services.AddSingleton<IAdminUserStore>(settingsStore);
builder.Services.AddSingleton(sp => new WriteQueueRegistry(
    TimeSpan.FromSeconds(options.ManagerIdleTimeoutSeconds),
    sp.GetRequiredService<ISettingsStore>()));
builder.Services.AddSingleton<DatabaseCatalog>();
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

builder.WebHost.ConfigureKestrel(kestrel =>
{
    kestrel.Listen(IPAddress.Parse(admin.BindAddress), admin.Port, listen =>
    {
        if (!string.IsNullOrWhiteSpace(admin.CertificatePath))
        {
            var certificate = X509CertificateLoader.LoadPkcs12FromFile(
                admin.CertificatePath, admin.CertificatePassword);
            listen.UseHttps(certificate);
        }
        else
        {
            listen.UseHttps();
        }
    });
});

var app = builder.Build();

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
app.MapHub<StatsHub>("/hubs/stats");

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

    var identity = new ClaimsIdentity(
        new[] { new Claim(ClaimTypes.Name, username.Trim()) },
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

await app.RunAsync();
