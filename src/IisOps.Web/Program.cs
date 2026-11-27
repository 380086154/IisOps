using System.Reflection;
using IisOps.Core;
using IisOps.Data;
using IisOps.Infrastructure;
using IisOps.Web;
using Microsoft.AspNetCore.Authentication.Cookies;

var configured = Environment.GetEnvironmentVariable("ASPNETCORE_URLS");
if (string.IsNullOrWhiteSpace(configured))
{
    configured = ListenAddresses.DefaultUrl;
}

var urls = ListenAddresses.Parse(configured);
if (!ListenAddresses.TryValidate(urls, out var rejected))
{
    Console.Error.WriteLine($"拒绝启动。监听地址必须是环回地址：{rejected}");
    return 1;
}

var builder = WebApplication.CreateBuilder(args);
builder.WebHost.UseUrls(urls.ToArray());
builder.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme)
    .AddCookie(options =>
    {
        options.LoginPath = "/login";
        options.Cookie.Name = "iisops";
    });
builder.Services.AddAuthorization();
var app = builder.Build();
var log = new FileLog(Path.Combine(AppContext.BaseDirectory, "logs"));
StartupLog.Write(log, ProductVersion());
var database = OpsDatabase.Open();
if (database.InitialAdminFile is { } adminFile)
{
    log.Write("Information", "Auth", $"已创建管理员，初始密码写在 {adminFile}");
}

var provider = new IisStatusProvider(log);
var cache = new SnapshotCache(provider);
var sites = new IisSiteOperations(log, database, database);
var startedAt = DateTimeOffset.Now;

app.UseAuthentication();
app.UseAuthorization();
app.Use(async (context, next) =>
{
    var path = context.Request.Path.Value ?? "";
    var open = path.EqualsAnyIgnoreCase("/login", "/api/login")
        || path.StartsWith("/login.", StringComparison.OrdinalIgnoreCase)
        || path.EndsWith(".css", StringComparison.OrdinalIgnoreCase)
        || path.EndsWith(".js", StringComparison.OrdinalIgnoreCase);
    if (!open && context.User.Identity?.IsAuthenticated != true)
    {
        if (path.StartsWith("/api", StringComparison.OrdinalIgnoreCase))
        {
            context.Response.StatusCode = StatusCodes.Status401Unauthorized;
            return;
        }

        context.Response.Redirect("/login");
        return;
    }

    await next();
});
app.UseDefaultFiles();
app.UseStaticFiles();
app.MapOpsEndpoints(new OpsRuntime(database, cache, sites, log, startedAt, ProductVersion()));

app.Lifetime.ApplicationStopping.Register(log.Dispose);
app.Run();
return 0;

static string ProductVersion()
{
    var version = Assembly.GetExecutingAssembly()
        .GetCustomAttribute<AssemblyInformationalVersionAttribute>()
        ?.InformationalVersion;
    return string.IsNullOrWhiteSpace(version) ? "0.1.0" : version;
}
