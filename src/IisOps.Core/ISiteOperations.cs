namespace IisOps.Core;

public readonly record struct SiteChange(bool Ok, IReadOnlyList<string> Lines);

public sealed record DeployCall(
    string SiteName,
    string ArchivePath,
    string Destination,
    bool StopSite,
    bool WarnDll,
    Func<bool>? ConfirmDll,
    string? Target = null,
    Action<string, bool>? Progress = null,
    string? Actor = null);

public interface ISiteOperations
{
    SiteChange Start(string siteName);

    SiteChange Stop(string siteName);

    SiteChange Restart(string siteName);

    /// <summary>Maps a site name or numeric IIS site ID to the site name. A real site name wins over an ID.</summary>
    string ResolveSite(string nameOrId) => nameOrId;

    IReadOnlyList<string> Inspect(string siteName);

    string? RootPath(string siteName);

    IReadOnlyList<string> SiteNames();

    string? DeployPath(string siteName, bool frontend);

    void SetDeployPath(string siteName, bool frontend, string path);

    IReadOnlyList<DeployPathEntry> DeployPaths();

    Task<IReadOnlyList<string>> DeployAsync(DeployCall call, CancellationToken cancellationToken = default);
}
