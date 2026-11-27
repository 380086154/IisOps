using System.Globalization;
using System.Text.RegularExpressions;

namespace IisOps.Core;

public static class ArchiveUrls
{
    private static readonly Regex Split = new(@"\.(zip|7z|rar)\.(\d+)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    public static bool IsRemote(string text) =>
        Uri.TryCreate(text, UriKind.Absolute, out var uri)
        && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps);

    public static bool TryPart(string url, int number, out string partUrl)
    {
        partUrl = url;
        if (number < 1 || !Uri.TryCreate(url, UriKind.Absolute, out var uri) || !IsRemote(url))
        {
            return false;
        }

        var match = Split.Match(uri.AbsolutePath);
        if (!match.Success)
        {
            return false;
        }

        var width = match.Groups[2].Length;
        var prefix = uri.AbsolutePath[..^match.Groups[2].Length];
        var builder = new UriBuilder(uri)
        {
            Path = prefix + number.ToString(new string('0', width), CultureInfo.InvariantCulture),
        };
        partUrl = builder.Uri.AbsoluteUri;
        return true;
    }
}
