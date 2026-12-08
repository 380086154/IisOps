namespace IisOps.Infrastructure;

internal sealed record RawWorker(int Pid, string? ProcessGuid, string? State);

internal sealed record RawPool(
    string Name,
    string? State,
    ReadFault? StateFault,
    IReadOnlyList<RawWorker>? Workers,
    ReadFault? WorkersFault,
    IReadOnlyList<ReadFault> WorkerFaults,
    TimeSpan? IdleTimeout = null);

internal sealed record RawApp(string Path, string PoolName);

internal sealed record RawBinding(string Protocol, string Information);

internal sealed record RawSite(
    long Id,
    string Name,
    string? State,
    ReadFault? StateFault,
    IReadOnlyList<RawApp> Apps,
    IReadOnlyList<RawBinding>? Bindings,
    ReadFault? BindingFault);
