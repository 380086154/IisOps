using System.Globalization;

namespace IisOps.Core;

public readonly record struct BindingChoice(string Scheme, int Port, string? Host);

public static class KeepaliveRules
{
    public static readonly string[] DefaultPaths =
    [
        //"/api/HealthCheck/ping",
        "/api/HealthCheck",
        //"/api/v1/xxx/health",
    ];

    public const int DefaultIntervalSeconds = 600;

    public const int RequestTimeoutSeconds = 10;

    public static readonly TimeSpan WakeWindow = TimeSpan.FromMinutes(3);

    /// <summary>
    /// 服务刚启动的这一小段时间里，站点第一次变得可保活时要马上发请求。
    /// 已经排过一次的不再提前，窗口过后恢复原来的下次时间。
    /// </summary>
    public static bool WakeOnStart(DateTimeOffset startedAt, DateTimeOffset now, bool alreadySeen)
    {
        if (alreadySeen)
        {
            return false;
        }

        var elapsed = now - startedAt;
        return elapsed >= TimeSpan.Zero && elapsed <= WakeWindow;
    }

    public static int EffectiveSeconds(int configured, TimeSpan? idle)
    {
        var chosen = Math.Clamp(configured, 30, 24 * 60 * 60);
        if (idle is TimeSpan timeout && timeout > TimeSpan.FromMinutes(1))
        {
            var cap = (int)Math.Floor((timeout - TimeSpan.FromMinutes(1)).TotalSeconds);
            if (cap >= 30)
            {
                chosen = Math.Min(chosen, cap);
            }
        }

        return chosen;
    }

    public static bool Succeeded(int status) => status is >= 200 and < 300;

    public static string? NormalizePath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return null;
        }

        var text = path.Trim().Replace('\\', '/');
        if (!text.StartsWith('/'))
        {
            text = "/" + text;
        }

        if (text.Contains("..", StringComparison.Ordinal) || text.Contains('?') || text.Contains('#') || text.Length > 200)
        {
            return null;
        }

        return text.Length > 1 ? text.TrimEnd('/') : text;
    }

    public static string JoinPath(string? appPath, string? probe)
    {
        var app = string.IsNullOrWhiteSpace(appPath) || appPath == "/"
            ? ""
            : "/" + appPath.Trim().Trim('/');
        var extra = NormalizePath(probe) ?? "/";
        if (app.Length == 0)
        {
            return extra;
        }

        return extra == "/" ? app + "/" : app + extra;
    }

    public static BindingChoice? Choose(IEnumerable<(string Protocol, string Information)> bindings)
    {
        BindingChoice? best = null;
        var rank = int.MaxValue;
        foreach (var (protocol, information) in bindings)
        {
            if (!TryParse(protocol, information, out var choice, out var score) || score >= rank)
            {
                continue;
            }

            best = choice;
            rank = score;
        }

        return best;
    }

    public const string LoopbackHost = "127.0.0.1";

    /// <summary>
    /// 绑定没有指定主机名时，先试 127.0.0.1，再试本机网卡上的 IP。绑定写了主机名就只用那个名字。
    /// </summary>
    public static IReadOnlyList<string> HostAttempts(string? boundHost, IEnumerable<string> localAddresses)
    {
        if (!string.IsNullOrEmpty(boundHost))
        {
            return [boundHost];
        }

        var hosts = new List<string> { LoopbackHost };
        foreach (var address in localAddresses)
        {
            if (!string.IsNullOrWhiteSpace(address)
                && !address.Equals(LoopbackHost, StringComparison.OrdinalIgnoreCase)
                && !hosts.Contains(address, StringComparer.OrdinalIgnoreCase))
            {
                hosts.Add(address);
            }
        }

        return hosts;
    }

    /// <summary>
    /// HTTP.sys 在请求还没进工作进程时回的「主机名无效」。这种 400 不会把应用程序池拉起来。
    /// </summary>
    public static bool RejectedByHostname(int? status, string? body)
    {
        if (status != 400 || string.IsNullOrEmpty(body))
        {
            return false;
        }

        return body.Contains("Invalid Hostname", StringComparison.OrdinalIgnoreCase)
            || body.Contains("hostname is invalid", StringComparison.OrdinalIgnoreCase)
            || body.Contains("无效的主机名", StringComparison.Ordinal)
            || body.Contains("主机名无效", StringComparison.Ordinal);
    }

    /// <summary>
    /// 响应已经由站点进程写出。400、404、500 都算，保活要的是把应用程序池拉起来。
    /// 连接失败，以及 HTTP.sys 因主机名无效在门口拒绝的 400，不算。
    /// </summary>
    public static bool ReachedApplication(bool ok, int? status, string? body) =>
        ok && status is not null && !RejectedByHostname(status, body);

    public static Uri Address(BindingChoice choice, string path, string? via = null)
    {
        var host = !string.IsNullOrEmpty(choice.Host) ? choice.Host : string.IsNullOrEmpty(via) ? LoopbackHost : via;
        return new UriBuilder(choice.Scheme, host, choice.Port, path).Uri;
    }

    private static bool TryParse(string? protocol, string? information, out BindingChoice choice, out int score)
    {
        choice = default;
        score = int.MaxValue;
        if (protocol is null)
        {
            return false;
        }

        var scheme = protocol.Equals("http", StringComparison.OrdinalIgnoreCase)
            ? "http"
            : protocol.Equals("https", StringComparison.OrdinalIgnoreCase) ? "https" : null;
        if (scheme is null || string.IsNullOrEmpty(information))
        {
            return false;
        }

        var hostAt = information.LastIndexOf(':');
        var portAt = hostAt > 0 ? information.LastIndexOf(':', hostAt - 1) : -1;
        if (portAt < 0 || !int.TryParse(information[(portAt + 1)..hostAt], NumberStyles.None, CultureInfo.InvariantCulture, out var port))
        {
            return false;
        }

        var host = information[(hostAt + 1)..];
        choice = new BindingChoice(scheme, port, host.Length == 0 ? null : host);
        score = scheme == "http"
            ? host.Length == 0 ? 1 : 0
            : host.Length == 0 ? 3 : 2;
        return true;
    }
}
