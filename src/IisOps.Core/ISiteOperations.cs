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
    string? Actor = null,
    IReadOnlyList<DeployFile>? Files = null,
    string? Terminal = null,
    long DeploymentId = 0,
    bool AppendLog = false,
    string? VersionRule = null);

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

    long SiteId(string siteName) => 0;

    string? DeployPath(string siteName, bool frontend);

    void SetDeployPath(string siteName, bool frontend, string path);

    IReadOnlyList<DeployItem> DeployPaths();

    /// <summary>按 IIS 站点 Id 返回已经写入的部署项。没有记录时为空。</summary>
    IReadOnlyList<DeployTarget> Targets(long siteId) => [];

    /// <summary>保存当前这一条。target.Id 为 0 时新增，否则按主键更新。</summary>
    TargetSave SaveTarget(long siteId, DeployTarget target) => new(0, "找不到这个站点。");

    /// <summary>一次更新这些部署项的顺序。成功时返回 null。</summary>
    string? ReorderTargets(IReadOnlyList<TargetOrder> items) => null;

    bool DeleteTarget(long id) => false;

    Task<IReadOnlyList<string>> DeployAsync(DeployCall call, CancellationToken cancellationToken = default);
}
