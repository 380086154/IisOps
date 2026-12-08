namespace IisOps.Core;

public sealed record WorkerObservation(
    int ProcessId,
    string? ProcessGuid,
    string? RawState,
    DateTimeOffset? StartedAt,
    long? WorkingSetBytes,
    long? PrivateBytes,
    int? StartTimeError,
    int? WorkingSetError,
    int? PrivateBytesError,
    int? ThreadCount = null,
    TimeSpan? CpuTime = null);

public sealed record PoolObservation(
    string Name,
    string? RawState,
    bool WorkersRead,
    IReadOnlyList<WorkerObservation> Workers,
    IReadOnlyList<string> Notices,
    TimeSpan? IdleTimeout = null);

public sealed record BindingObservation(string Protocol, string Information);

public sealed record ApplicationObservation(string Path, string PoolName);

public sealed record SiteObservation(
    long Id,
    string Name,
    string? RawState,
    IReadOnlyList<ApplicationObservation> Applications,
    bool BindingsRead,
    IReadOnlyList<BindingObservation> Bindings);

public sealed class WorkerModel
{
    public required int ProcessId { get; init; }

    public required string? ProcessGuid { get; init; }

    public required string? RawState { get; init; }

    public required DateTimeOffset? StartedAt { get; init; }

    public required long? WorkingSetBytes { get; init; }

    public required long? PrivateBytes { get; init; }

    public required string Uptime { get; init; }

    public required int? StartTimeError { get; init; }

    public required int? WorkingSetError { get; init; }

    public required int? PrivateBytesError { get; init; }

    public int? ThreadCount { get; init; }

    public TimeSpan? CpuTime { get; init; }

    public string IdentityKey
    {
        get
        {
            if (!string.IsNullOrWhiteSpace(ProcessGuid))
            {
                return "g:" + ProcessGuid;
            }

            if (StartedAt is DateTimeOffset started)
            {
                return $"p:{ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture)}:{started.UtcDateTime:o}";
            }

            return $"p:{ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture)}";
        }
    }
}

public sealed class ApplicationModel
{
    public required string Path { get; init; }

    public required string PoolName { get; init; }

    public required DisplayStatus Status { get; init; }
}

public sealed class BindingModel
{
    public required string Protocol { get; init; }

    public required string Information { get; init; }
}

public sealed class PoolModel
{
    public required string Name { get; init; }

    public required string? RawState { get; init; }

    public required bool WorkersRead { get; init; }

    public required IReadOnlyList<WorkerModel> Workers { get; init; }

    public TimeSpan? IdleTimeout { get; init; }
}

public sealed class SiteModel
{
    public required long Id { get; init; }

    public required string Name { get; init; }

    public required string? RawState { get; init; }

    public required DisplayStatus Status { get; init; }

    public required bool BindingsRead { get; init; }

    public required IReadOnlyList<BindingModel> Bindings { get; init; }

    public required IReadOnlyList<ApplicationModel> Applications { get; init; }

    public required IReadOnlyList<WorkerModel> AttachedWorkers { get; init; }

    public required long? WorkingSetBytes { get; init; }
}

public sealed class IisSnapshot
{
    public required string ServerName { get; init; }

    public required DateTimeOffset CollectedAt { get; init; }

    public required IReadOnlyList<string> Warnings { get; init; }

    public required IReadOnlyList<SiteModel> Sites { get; init; }

    public required IReadOnlyList<PoolModel> ApplicationPools { get; init; }

    public required long WorkingSetBytes { get; init; }
}

public interface IIisStatusProvider
{
    Task<IisSnapshot> GetSnapshotAsync(CancellationToken cancellationToken = default);
}
