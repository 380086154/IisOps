using System.Security.Cryptography;
using System.Text;

namespace IisOps.Core;

public static class DeployPathKey
{
    public static string Create(string siteName, string? sitePath)
    {
        var site = siteName.Trim().ToUpperInvariant();
        var path = Normalize(sitePath);
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(site + "\n" + path));
        return Convert.ToHexString(bytes);
    }

    public static string Normalize(string? sitePath)
    {
        if (string.IsNullOrWhiteSpace(sitePath))
        {
            return "";
        }

        var full = Path.GetFullPath(sitePath.Trim());
        return full.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar).ToUpperInvariant();
    }
}

public sealed record DeployPathEntry(string SiteName, string SitePath, string PathKey, string? Frontend, string? Backend);

public interface IDeployPathStore
{
    string? Get(string siteName, string? sitePath, bool frontend);

    void Set(string siteName, string? sitePath, bool frontend, string path);

    IReadOnlyList<DeployPathEntry> All();
}

public sealed record DeploymentNote(
    string SiteName,
    string Target,
    string Destination,
    string Archive,
    bool Succeeded,
    int FileCount,
    double Seconds,
    string? Actor,
    IReadOnlyList<string> Lines);

public sealed record DeploymentRow(
    long Id,
    string? Actor,
    string SiteName,
    string Target,
    string Destination,
    string Archive,
    bool Succeeded,
    int FileCount,
    double Seconds,
    DateTimeOffset CreatedAt);

public interface IDeploymentStore
{
    void Save(DeploymentNote note);

    IReadOnlyList<DeploymentRow> Recent(int take);

    string? ReadTranscript(long id);
}
