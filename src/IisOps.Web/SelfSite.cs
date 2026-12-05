using System.Globalization;
using IisOps.Core;

namespace IisOps.Web;

/// <summary>
/// 当前 IisOps.Web 进程第一次收到请求时记下端口和主机，用来标出承载自己的 IIS 站点。
/// 站点名不固定，不能靠程序集名称去对。
/// </summary>
public static class SelfSite
{
    private static ListenPoint? _point;

    public static void Remember(int port, string? host)
    {
        if (port <= 0)
            return;

        Interlocked.CompareExchange(ref _point, new ListenPoint(port, (host ?? "").Trim()), null);
    }

    public static bool Is(SiteModel site)
    {
        var point = _point;
        return point is not null
            && site.BindingsRead
            && site.Bindings.Any(binding => Matches(point.Port, point.Host, binding.Protocol, binding.Information));
    }

    public static bool Matches(int listenPort, string? requestHost, string? protocol, string? information)
    {
        if (listenPort <= 0 || !IsWeb(protocol) || !TryRead(information, out var port, out var host))
            return false;

        if (port != listenPort)
            return false;

        if (host.Length == 0)
            return true;

        var current = (requestHost ?? "").Trim();
        return host.Equals(current, StringComparison.OrdinalIgnoreCase)
            || (IsLoopback(host) && IsLoopback(current));
    }

    private static bool IsWeb(string? protocol) =>
        protocol is not null && protocol.EqualsAnyIgnoreCase("http", "https");

    private static bool TryRead(string? information, out int port, out string host)
    {
        port = 0;
        host = "";
        if (string.IsNullOrWhiteSpace(information))
            return false;

        var hostAt = information.LastIndexOf(':');
        var portAt = hostAt > 0 ? information.LastIndexOf(':', hostAt - 1) : -1;
        if (portAt < 0
            || !int.TryParse(information.AsSpan(portAt + 1, hostAt - portAt - 1), NumberStyles.None, CultureInfo.InvariantCulture, out port)
            || port <= 0)
        {
            return false;
        }

        host = information[(hostAt + 1)..];
        return true;
    }

    private static bool IsLoopback(string host) =>
        host.EqualsAnyIgnoreCase("localhost", "127.0.0.1", "::1", "[::1]");

    private sealed class ListenPoint(int port, string host)
    {
        public int Port { get; } = port;

        public string Host { get; } = host;
    }
}
