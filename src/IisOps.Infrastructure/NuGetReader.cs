using Microsoft.Web.Administration;

namespace IisOps.Infrastructure;

internal static class NuGetReader
{
    public static (IReadOnlyList<RawPool> Pools, IReadOnlyList<RawSite> Sites) Read(CancellationToken cancellationToken = default)
    {
        using var manager = new ServerManager();
        return Read(manager, cancellationToken);
    }

    public static (IReadOnlyList<RawPool> Pools, IReadOnlyList<RawSite> Sites) Read(ServerManager manager, CancellationToken cancellationToken = default)
    {
        var pools = new List<RawPool>();
        foreach (ApplicationPool pool in manager.ApplicationPools)
        {
            cancellationToken.ThrowIfCancellationRequested();
            pools.Add(ReadPool(pool));
        }

        var sites = new List<RawSite>();
        foreach (Site site in manager.Sites)
        {
            cancellationToken.ThrowIfCancellationRequested();
            sites.Add(ReadSite(site));
        }

        return (pools, sites);
    }

    private static RawPool ReadPool(ApplicationPool pool)
    {
        var state = Try(() => pool.State.ToString(), out var stateFault);
        IReadOnlyList<RawWorker>? workers = null;
        ReadFault? workersFault = null;
        var workerFaults = new List<ReadFault>();
        var list = new List<RawWorker>();
        try
        {
            foreach (WorkerProcess worker in pool.WorkerProcesses)
            {
                if (!TryValue(() => worker.ProcessId, out var processId, out var processFault))
                {
                    workerFaults.Add(processFault!.Value);
                    continue;
                }

                var processGuid = Try(() => worker.ProcessGuid, out var guidFault);
                if (guidFault is not null)
                {
                    workerFaults.Add(guidFault.Value);
                }

                var workerState = Try(() => worker.State.ToString(), out var workerStateFault);
                if (workerStateFault is not null)
                {
                    workerFaults.Add(workerStateFault.Value);
                }

                list.Add(new RawWorker(processId, processGuid, workerState));
            }

            workers = list;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            workersFault = FailureClassification.ToFault(ex);
            workers = list.Count == 0 ? null : list;
        }

        TimeSpan? idle = null;
        try
        {
            idle = pool.ProcessModel.IdleTimeout;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
        }

        return new RawPool(pool.Name, state, stateFault, workers, workersFault, workerFaults, idle);
    }

    private static RawSite ReadSite(Site site)
    {
        var state = Try(() => site.State.ToString(), out var stateFault);
        IReadOnlyList<RawBinding>? bindings = null;
        ReadFault? bindingFault = null;
        try
        {
            var list = new List<RawBinding>();
            foreach (Binding binding in site.Bindings)
            {
                list.Add(new RawBinding(binding.Protocol ?? "", binding.BindingInformation ?? ""));
            }

            bindings = list;
        }
        catch (Exception ex)
        {
            bindingFault = FailureClassification.ToFault(ex);
        }

        var apps = new List<RawApp>();
        foreach (Application application in site.Applications)
        {
            apps.Add(new RawApp(application.Path ?? "", application.ApplicationPoolName ?? ""));
        }

        return new RawSite(site.Id, site.Name, state, stateFault, apps, bindings, bindingFault);
    }

    private static string? Try(Func<string?> read, out ReadFault? fault)
    {
        try
        {
            fault = null;
            return read();
        }
        catch (Exception ex)
        {
            fault = FailureClassification.ToFault(ex);
            return null;
        }
    }

    private static bool TryValue<T>(Func<T> read, out T value, out ReadFault? fault)
        where T : struct
    {
        try
        {
            value = read();
            fault = null;
            return true;
        }
        catch (Exception ex)
        {
            value = default;
            fault = FailureClassification.ToFault(ex);
            return false;
        }
    }
}
