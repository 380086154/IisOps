using System.Net;

namespace IisOps.Web;

public static class ListenAddresses
{
    public const string DefaultUrl = "http://127.0.0.1:5080";

    public static IReadOnlyList<string> Parse(string? configured)
    {
        var text = string.IsNullOrWhiteSpace(configured) ? DefaultUrl : configured.Trim();
        return text.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    }

    public static bool TryValidate(IReadOnlyList<string> urls, out string? rejected)
    {
        if (urls.Count == 0)
        {
            rejected = "";
            return false;
        }

        foreach (var url in urls)
        {
            if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || !IsLoopback(uri.Host))
            {
                rejected = url;
                return false;
            }
        }

        rejected = null;
        return true;
    }

    private static bool IsLoopback(string host)
    {
        if (host.EqualsIgnoreCase("localhost"))
        {
            return true;
        }

        var trimmed = host.Trim('[', ']');
        return IPAddress.TryParse(trimmed, out var address) && IPAddress.IsLoopback(address);
    }
}
