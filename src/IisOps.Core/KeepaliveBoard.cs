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

public sealed record KeepalivePinState(
    long SiteId,
    string AppPath,
    string? Probe,
    bool Identified,
    int? IntervalSeconds,
    DateTimeOffset? NextDue);
