namespace IisOps.Core;

/// <summary>数据库里的一条部署项。一个站点可以有多条，按 SiteId 归组。</summary>
public sealed record DeployItem(
    long Id,
    long SiteId,
    string SiteName,
    string Name,
    string? Path,
    bool Restart,
    int Sort,
    string? VersionRule = null)
{
    public DeployTarget Target => new(Name, string.IsNullOrWhiteSpace(Path) ? null : Path, Restart, Sort, Id, VersionRule);
}

/// <summary>保存一条部署项的结果。Id 为 0 且 Error 有值时表示没有写入。</summary>
public sealed record TargetSave(long Id, string? Error);

/// <summary>只调整一条部署项的顺序，不改名称和目录。</summary>
public sealed record TargetOrder(long Id, int Sort);

public interface IDeployPathStore
{
    IReadOnlyList<DeployItem> All();

    IReadOnlyList<DeployItem> ForSite(long siteId);

    DeployItem? FindItem(long id);

    /// <summary>id 为 0 时新增，否则按主键更新这一行。</summary>
    TargetSave Save(long id, long siteId, string siteName, DeployTarget target);

    /// <summary>一次改多条的顺序。成功时返回 null。</summary>
    string? Reorder(IReadOnlyList<TargetOrder> items);

    bool Delete(long id);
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
    IReadOnlyList<string> Lines,
    string? Terminal = null,
    long Id = 0,
    bool Append = false,
    long SiteId = 0);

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
    DateTimeOffset CreatedAt,
    string? Terminal = null,
    long SiteId = 0);

public sealed record DeploymentPage(IReadOnlyList<DeploymentRow> Items, int Total, long MaxId);

public interface IDeploymentStore
{
    void Save(DeploymentNote note);

    IReadOnlyList<DeploymentRow> Recent(int take);

    DeploymentPage Page(int skip, int take);

    DeploymentRow? Latest(long siteId);

    string? ReadTranscript(long id);
}
