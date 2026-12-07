namespace IisOps.Core;

public sealed record SiteChangeRow(string Change, long Revision, SiteModel Site);

/// <summary>状态接口的读取结果。Full 为 false 时 Sites 只含修订号大于 since 的站点，没有变化就是空列表。</summary>
public sealed record StatusFeed(
    long Revision,
    bool Full,
    bool Ready,
    string ServerName,
    DateTimeOffset CollectedAt,
    long WorkingSetBytes,
    IReadOnlyList<string> Warnings,
    bool Stale,
    IisFailure? Error,
    IReadOnlyList<PoolModel> ApplicationPools,
    IReadOnlyList<SiteChangeRow> Sites);

public sealed record DeployPathChange(string Change, long Revision, DeployPathGroupData Group);

public sealed record DeployPathFeed(long Revision, bool Full, IReadOnlyList<DeployPathChange> Sites);
