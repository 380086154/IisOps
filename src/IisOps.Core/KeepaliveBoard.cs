namespace IisOps.Core;

public sealed record KeepaliveObservation(
    DateTimeOffset At,
    string Url,
    int? Status,
    long Milliseconds,
    bool Ok,
    string? Error,
    string? Body);

public sealed record KeepaliveRow(
    long SiteId,
    string SiteName,
    string AppPath,
    string Pool,
    string SiteStatus,
    string? Url,
    string? Host,
    bool Identified,
    int IntervalSeconds,
    int EffectiveSeconds,
    bool Shortened,
    int? IdleSeconds,
    DateTimeOffset? NextDue,
    string Phase,
    KeepaliveObservation? Last);

public sealed record KeepaliveBoard(
    bool Enabled,
    int DefaultIntervalSeconds,
    DateTimeOffset ServerNow,
    IReadOnlyList<string> Paths,
    IReadOnlyList<KeepaliveRow> Rows);

public sealed record KeepaliveChangeRow(string Change, long Revision, KeepaliveRow Row);

public sealed record KeepaliveFeed(
    long Revision,
    bool Full,
    bool Enabled,
    int DefaultIntervalSeconds,
    DateTimeOffset ServerNow,
    IReadOnlyList<string>? Paths,
    IReadOnlyList<KeepaliveChangeRow> Rows);

public sealed record KeepalivePinState(
    long SiteId,
    string AppPath,
    string? Probe,
    bool Identified,
    int? IntervalSeconds,
    DateTimeOffset? NextDue,
    string? Via = null);
