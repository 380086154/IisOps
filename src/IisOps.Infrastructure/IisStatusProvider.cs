using IisOps.Core;

namespace IisOps.Infrastructure;

public sealed class IisStatusProvider : IIisStatusProvider
{
    private readonly IDiagnosticLog? _log;

    public IisStatusProvider(IDiagnosticLog? log = null)
    {
        _log = log;
    }

    public string Source { get; private set; } = "NuGet";

    public async Task<IisSnapshot> GetSnapshotAsync(CancellationToken cancellationToken = default)
    {
        // The scan walks every site and worker. Keep it off the UI thread and stop between items so Ctrl+C can finish.
        try
        {
            return await Task.Run(() => Collect(cancellationToken), cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (IisCollectionException)
        {
            throw;
        }
        catch (Exception ex)
        {
            throw new IisCollectionException(FailureClassification.Classify(ex), ex);
        }
    }

    private IisSnapshot Collect(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Source = "NuGet";
        try
        {
            var read = NuGetReader.Read(cancellationToken);
            return Finish(read.Pools, read.Sites, cancellationToken);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (ex is not IisCollectionException && FailureClassification.IsAssemblyIncompatible(ex))
        {
            _log?.Write("Warning", "Assembly", "NuGet 包中的 Microsoft.Web.Administration 无法在当前运行时使用，改为尝试本机 DLL。");
            _log?.WriteException(ex);
            var path = IisPaths.LocalWebAdministrationDll;
            if (!File.Exists(path))
            {
                throw;
            }

            using var session = LocalMwaSession.Open(path);
            Source = "LocalDll";
            _log?.Write("Information", "Assembly", $"改用本机 DLL {path}");
            var read = ReflectionReader.Read(session.Manager, cancellationToken);
            return Finish(read.Pools, read.Sites, cancellationToken);
        }
    }

    private static IisSnapshot Finish(IReadOnlyList<RawPool> pools, IReadOnlyList<RawSite> sites, CancellationToken cancellationToken)
    {
        var attempts = 0;
        var successes = 0;
        var sawAccessDenied = false;
        var sawWasNotRunning = false;
        var poolObservations = new List<PoolObservation>(pools.Count);
        foreach (var pool in pools)
        {
            cancellationToken.ThrowIfCancellationRequested();
            poolObservations.Add(MapPool(pool, ref attempts, ref successes, ref sawAccessDenied, ref sawWasNotRunning, cancellationToken));
        }

        var siteObservations = new List<SiteObservation>(sites.Count);
        foreach (var site in sites)
        {
            cancellationToken.ThrowIfCancellationRequested();
            siteObservations.Add(MapSite(site, ref attempts, ref successes, ref sawAccessDenied, ref sawWasNotRunning));
        }
        var snapshot = SnapshotComposer.Compose(Environment.MachineName, DateTimeOffset.UtcNow, poolObservations, siteObservations);
        var failure = CollectionResult.HardFailure(attempts, successes, sawAccessDenied, sawWasNotRunning);
        if (failure is IisFailure hardFailure)
        {
            throw new IisCollectionException(hardFailure, partial: snapshot);
        }

        return snapshot;
    }

    private static PoolObservation MapPool(
        RawPool pool,
        ref int attempts,
        ref int successes,
        ref bool sawAccessDenied,
        ref bool sawWasNotRunning,
        CancellationToken cancellationToken)
    {
        Note(pool.StateFault, ref attempts, ref successes, ref sawAccessDenied, ref sawWasNotRunning);
        var notices = new List<string>();
        foreach (var fault in pool.WorkerFaults)
        {
            notices.Add($"应用程序池 {pool.Name} 跳过了一个工作进程。类型={fault.TypeName} HResult=0x{fault.HResult:X8}");
        }

        var workersReadable = pool.Workers is not null && (pool.WorkersFault is null || pool.Workers.Count > 0);
        if (!workersReadable)
        {
            var fault = pool.WorkersFault ?? new ReadFault("MissingWorkerList", 0, IisErrorCodes.Unexpected);
            Note(fault, ref attempts, ref successes, ref sawAccessDenied, ref sawWasNotRunning);
            notices.Add($"应用程序池 {pool.Name} 的工作进程未能枚举。类型={fault.TypeName} HResult=0x{fault.HResult:X8}");
        }
        else
        {
            attempts++;
            successes++;
            if (pool.WorkersFault is { } fault)
            {
                notices.Add($"应用程序池 {pool.Name} 的工作进程枚举不完整。类型={fault.TypeName} HResult=0x{fault.HResult:X8}");
            }
        }

        var workers = new List<WorkerObservation>((pool.Workers ?? []).Count);
        foreach (var worker in pool.Workers ?? [])
        {
            cancellationToken.ThrowIfCancellationRequested();
            workers.Add(MapWorker(worker));
        }
        return new PoolObservation(pool.Name, pool.State, workersReadable, workers, notices, pool.IdleTimeout);
    }

    private static SiteObservation MapSite(
        RawSite site,
        ref int attempts,
        ref int successes,
        ref bool sawAccessDenied,
        ref bool sawWasNotRunning)
    {
        Note(site.StateFault, ref attempts, ref successes, ref sawAccessDenied, ref sawWasNotRunning);
        var apps = site.Apps.Select(app => new ApplicationObservation(app.Path, app.PoolName)).ToArray();
        var bindings = (site.Bindings ?? []).Select(binding => new BindingObservation(binding.Protocol, binding.Information)).ToArray();
        return new SiteObservation(site.Id, site.Name, site.State, apps, site.BindingFault is null && site.Bindings is not null, bindings);
    }

    private static WorkerObservation MapWorker(RawWorker worker)
    {
        var metrics = ProcessRead.Read(worker.Pid);
        return new WorkerObservation(
            worker.Pid,
            worker.ProcessGuid,
            worker.State,
            metrics.StartTime.Ok ? metrics.StartTime.Value : null,
            metrics.WorkingSet.Ok ? metrics.WorkingSet.Value : null,
            metrics.PrivateBytes.Ok ? metrics.PrivateBytes.Value : null,
            ErrorCode(metrics.StartTime),
            ErrorCode(metrics.WorkingSet),
            ErrorCode(metrics.PrivateBytes),
            metrics.Threads.Ok ? metrics.Threads.Value : null,
            metrics.Cpu.Ok ? metrics.Cpu.Value : null);
    }

    private static int? ErrorCode<T>(Metric<T> metric)
        where T : struct
    {
        if (metric.Ok)
        {
            return null;
        }

        return metric.Win32 ?? metric.HResult;
    }

    private static void Note(
        ReadFault? fault,
        ref int attempts,
        ref int successes,
        ref bool sawAccessDenied,
        ref bool sawWasNotRunning)
    {
        attempts++;
        if (fault is null)
        {
            successes++;
            return;
        }

        if (fault.Value.KindCode == IisErrorCodes.AccessDenied)
        {
            sawAccessDenied = true;
        }

        if (fault.Value.KindCode == IisErrorCodes.WasNotRunning)
        {
            sawWasNotRunning = true;
        }
    }
}
