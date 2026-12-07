using System.Reflection;
using Microsoft.AspNetCore.SignalR;
using IisOps.Core;
using IisOps.Data;
using IisOps.Infrastructure;
using IisOps.Service;

var builder = WebApplication.CreateBuilder(new WebApplicationOptions
{
    Args = args,
    ContentRootPath = AppContext.BaseDirectory,
});
builder.Host.UseWindowsService(options => options.ServiceName = "IisOps.Service");
if (string.IsNullOrWhiteSpace(builder.Configuration["Urls"]) && string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("ASPNETCORE_URLS")))
{
    builder.WebHost.UseUrls("http://127.0.0.1:5090");
}

var log = new FileLog(Path.Combine(AppContext.BaseDirectory, "logs"));
StartupLog.Write(log, ProductVersion());
var key = ServiceKey.Resolve(builder.Configuration["Service:Key"], AppPaths.ServiceKeyFile, create: true);
if (key is null)
{
    log.Write("Error", "Startup", $"没有可用的服务密钥，也无法写入 {AppPaths.ServiceKeyFile}。");
    return 1;
}

var database = OpsDatabase.Open();
if (database.InitialAdminFile is { } adminFile)
{
    log.Write("Information", "Auth", $"已创建管理员，初始密码写在 {adminFile}");
}

var runtime = new IisRuntime(
    log,
    database,
    new ServiceInfo(ProductVersion(), Environment.MachineName, DateTimeOffset.Now),
    TimeSpan.FromSeconds(Seconds(builder.Configuration["Service:SnapshotSeconds"], 5)),
    TimeSpan.FromSeconds(Seconds(builder.Configuration["Service:SiteCacheSeconds"], 30)));
builder.Services.AddSingleton(runtime);
builder.Services.AddSingleton<HubExceptionLog>();
builder.Services.AddSignalR(options =>
{
    options.AddFilter<HubExceptionLog>();
    options.EnableDetailedErrors = false;
    options.MaximumReceiveMessageSize = 256 * 1024;
    options.ClientTimeoutInterval = TimeSpan.FromSeconds(60);
    options.KeepAliveInterval = TimeSpan.FromSeconds(15);
    // 一个 Web 站点只开一条连接，所有浏览器和桌面端的请求都走它，不能逐条排队。
    options.MaximumParallelInvocationsPerClient = 32;
});

var app = builder.Build();
app.Use(async (context, next) =>
{
    if (!ServiceKey.Matches(key, context.Request.Headers[ServiceHub.KeyHeader].ToString()))
    {
        context.Response.StatusCode = StatusCodes.Status401Unauthorized;
        return;
    }

    await next();
});
app.MapHub<IisHub>(ServiceHub.Path);
app.Lifetime.ApplicationStarted.Register(() => log.Write("Information", "Startup", $"已监听 {string.Join(", ", app.Urls)}"));
app.Lifetime.ApplicationStopping.Register(() =>
{
    runtime.Dispose();
    log.Dispose();
});
app.Run();
return 0;

static double Seconds(string? text, double fallback) =>
    double.TryParse(text, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var value) && value > 0
        ? value
        : fallback;

static string ProductVersion()
{
    var version = Assembly.GetExecutingAssembly()
        .GetCustomAttribute<AssemblyInformationalVersionAttribute>()
        ?.InformationalVersion;
    return string.IsNullOrWhiteSpace(version) ? "0.1.0" : version;
}
