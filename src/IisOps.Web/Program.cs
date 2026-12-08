using System.Globalization;
using System.Numerics;
using System.Reflection;
using IisOps.Core;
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

var log = new FileLog(Path.Combine(AppContext.BaseDirectory, "logs"));
log.Write("Information", "Startup", $"产品版本 {ProductVersion()}");
log.Write("Information", "Startup", $"运行时 {System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription}");

var serviceUrl = builder.Configuration["IisOpsService:Url"];
if (string.IsNullOrWhiteSpace(serviceUrl))
{
    serviceUrl = "http://127.0.0.1:5090";
}

var serviceKey = ServiceKey.Resolve(builder.Configuration["IisOpsService:Key"], AppPaths.ServiceKeyFile, create: false);
if (serviceKey is null)
{
    log.Write("Warning", "Service", $"没有配置 IisOpsService:Key，也读不到 {AppPaths.ServiceKeyFile}。连接服务端会被拒绝。");
}

var storage = builder.Configuration["StorageUrl"];
var uploads = new UploadStore(
    string.IsNullOrWhiteSpace(storage) ? AppPaths.DeployFilesDirectory : storage,
    Number(builder.Configuration["Upload:ChunkBytes"], 1024 * 1024),
    Number(builder.Configuration["Upload:MaxBytes"], 4L * 1024 * 1024 * 1024),
    TimeSpan.FromDays(Math.Max(14, Number(builder.Configuration["Upload:RetentionDays"], 14))),
    log);
log.Write("Information", "Upload", $"存储目录 {uploads.Root} 切片字节={uploads.ChunkBytes.ToString(CultureInfo.InvariantCulture)}");
var client = new ServiceClient(serviceUrl, serviceKey, log);
builder.Services.AddSingleton(uploads);
builder.Services.AddSingleton(new LanguageStore(
    Path.Combine(AppPaths.DataDirectory, "languages"),
    Path.Combine(builder.Environment.WebRootPath, "locales")));
builder.Services.AddHostedService<UploadSweeper>();

var app = builder.Build();
var startedAt = DateTimeOffset.UtcNow;

app.UseAuthentication();
app.UseAuthorization();
app.Use(async (context, next) =>
{
    var port = context.Request.Host.Port ?? 0;
    if (port <= 0)
    {
        port = context.Connection.LocalPort;
    }

    SelfSite.Remember(port, context.Request.Host.Host);
    var path = context.Request.Path.Value ?? "";
    var open = path.EqualsAnyIgnoreCase("/login", "/api/login")
        || path.StartsWith("/login.", StringComparison.OrdinalIgnoreCase)
        || path.EndsWith(".css", StringComparison.OrdinalIgnoreCase)
        || path.EndsWith(".js", StringComparison.OrdinalIgnoreCase)
        || path.StartsWith("/locales/", StringComparison.OrdinalIgnoreCase);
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
app.MapOpsEndpoints(new OpsRuntime(new IisService(client), uploads, log, startedAt, ProductVersion()));

app.Lifetime.ApplicationStopping.Register(() =>
{
    client.DisposeAsync().AsTask().GetAwaiter().GetResult();
    log.Dispose();
});
app.Run();
return 0;

static T Number<T>(string? text, T fallback)
    where T : struct, INumber<T> =>
    T.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) && value > T.Zero ? value : fallback;

static string ProductVersion()
{
    var version = Assembly.GetExecutingAssembly()
        .GetCustomAttribute<AssemblyInformationalVersionAttribute>()
        ?.InformationalVersion;
    return string.IsNullOrWhiteSpace(version) ? "0.1.0" : version;
}
