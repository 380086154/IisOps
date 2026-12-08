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

    public static Uri Address(BindingChoice choice, string path)
    {
        var host = string.IsNullOrEmpty(choice.Host) ? "127.0.0.1" : choice.Host;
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
