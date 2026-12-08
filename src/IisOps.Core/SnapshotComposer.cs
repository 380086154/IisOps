using System.Globalization;

namespace IisOps.Core;

public static class SnapshotComposer
{
    public static IisSnapshot Compose(
        string serverName,
        DateTimeOffset collectedAt,
        IReadOnlyList<PoolObservation> pools,
        IReadOnlyList<SiteObservation> sites)
    {
        var warnings = new List<string>();
        var builtPools = new Dictionary<string, PoolModel>(StringComparer.OrdinalIgnoreCase);
        var poolModels = new List<PoolModel>(pools.Count);
        foreach (var pool in pools)
        {
            var model = BuildPool(collectedAt, pool, warnings);
            poolModels.Add(model);
            builtPools[model.Name] = model;
        }

        var siteModels = new List<SiteModel>(sites.Count);
        foreach (var site in sites)
        {
            siteModels.Add(BuildSite(site, builtPools, warnings));
        }

        return new IisSnapshot
        {
            ServerName = serverName,
            CollectedAt = collectedAt,
            Warnings = warnings,
            Sites = siteModels,
            ApplicationPools = poolModels,
            WorkingSetBytes = SumDistinct(poolModels.SelectMany(pool => pool.Workers)),
        };
    }

    private static PoolModel BuildPool(DateTimeOffset collectedAt, PoolObservation pool, List<string> warnings)
    {
        if (pool.RawState is null)
        {
            warnings.Add($"应用程序池 {pool.Name} 的状态未读取。");
        }

        if (!pool.WorkersRead && pool.Notices.Count == 0)
        {
            warnings.Add($"应用程序池 {pool.Name} 的工作进程未能枚举。");
        }

        foreach (var notice in pool.Notices)
        {
            warnings.Add(notice);
        }

        var workers = new List<WorkerModel>(pool.Workers.Count);
        foreach (var worker in pool.Workers)
        {
            var model = new WorkerModel
            {
                ProcessId = worker.ProcessId,
                ProcessGuid = worker.ProcessGuid,
                RawState = worker.RawState,
                StartedAt = worker.StartedAt,
                WorkingSetBytes = worker.WorkingSetBytes,
                PrivateBytes = worker.PrivateBytes,
                Uptime = UptimeText.Format(collectedAt, worker.StartedAt),
                StartTimeError = worker.StartTimeError,
                WorkingSetError = worker.WorkingSetError,
                PrivateBytesError = worker.PrivateBytesError,
                ThreadCount = worker.ThreadCount,
                CpuTime = worker.CpuTime,
            };
            workers.Add(model);
            AddMetricWarning(warnings, model.ProcessId, "启动时间", model.StartedAt is null, model.StartTimeError);
            AddMetricWarning(warnings, model.ProcessId, "工作集", model.WorkingSetBytes is null, model.WorkingSetError);
            AddMetricWarning(warnings, model.ProcessId, "私有字节", model.PrivateBytes is null, model.PrivateBytesError);
        }

        return new PoolModel
        {
            Name = pool.Name,
            RawState = pool.RawState,
            WorkersRead = pool.WorkersRead,
            Workers = workers,
            IdleTimeout = pool.IdleTimeout,
        };
    }

    private static SiteModel BuildSite(
        SiteObservation site,
        IReadOnlyDictionary<string, PoolModel> pools,
        List<string> warnings)
    {
        if (site.RawState is null)
        {
            warnings.Add($"站点 {site.Id.ToString(CultureInfo.InvariantCulture)} 的状态未读取。");
        }

        if (!site.BindingsRead)
        {
            warnings.Add($"站点 {site.Id.ToString(CultureInfo.InvariantCulture)} 的绑定未能枚举。");
        }

        var applications = new List<ApplicationModel>(site.Applications.Count);
        var attached = new List<WorkerModel>();
        foreach (var application in site.Applications)
        {
            pools.TryGetValue(application.PoolName, out var pool);
            if (pool is null)
            {
                warnings.Add($"站点 {site.Id.ToString(CultureInfo.InvariantCulture)} 的路径 {application.Path} 引用了不存在的应用程序池 {application.PoolName}");
            }

            int? workerCount = pool is { WorkersRead: true } ? pool.Workers.Count : null;
            var status = DisplayStatusRules.ForApplication(site.RawState, pool?.RawState, workerCount);
            applications.Add(new ApplicationModel
            {
                Path = application.Path,
                PoolName = application.PoolName,
                Status = status,
            });
            if (status == DisplayStatus.Running && pool is not null)
            {
                attached.AddRange(pool.Workers);
            }
        }

        var ordered = DistinctByIdentity(attached)
            .OrderBy(worker => worker.StartedAt ?? DateTimeOffset.MaxValue)
            .ThenBy(worker => worker.ProcessId)
            .ToArray();
        long? memory = ordered.Length == 0 ? null : SumOrNull(ordered);

        return new SiteModel
        {
            Id = site.Id,
            Name = site.Name,
            RawState = site.RawState,
            Status = DisplayStatusRules.ForSite(applications.Select(application => application.Status).ToArray()),
            BindingsRead = site.BindingsRead,
            Bindings = site.Bindings.Select(binding => new BindingModel
            {
                Protocol = binding.Protocol,
                Information = binding.Information,
            }).ToArray(),
            Applications = applications,
            AttachedWorkers = ordered,
            WorkingSetBytes = memory,
        };
    }

    private static IEnumerable<WorkerModel> DistinctByIdentity(IEnumerable<WorkerModel> workers)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var worker in workers)
        {
            if (seen.Add(worker.IdentityKey))
            {
                yield return worker;
            }
        }
    }

    private static long SumDistinct(IEnumerable<WorkerModel> workers)
    {
        long total = 0;
        foreach (var worker in DistinctByIdentity(workers))
        {
            if (worker.WorkingSetBytes is long bytes)
            {
                total += bytes;
            }
        }

        return total;
    }

    private static long? SumOrNull(IReadOnlyList<WorkerModel> workers)
    {
        long total = 0;
        var any = false;
        foreach (var worker in workers)
        {
            if (worker.WorkingSetBytes is long bytes)
            {
                total += bytes;
                any = true;
            }
        }

        return any ? total : null;
    }

    private static void AddMetricWarning(List<string> warnings, int processId, string label, bool missing, int? win32)
    {
        if (!missing)
        {
            return;
        }

        var reason = win32 is int code
            ? $"Win32={code.ToString(CultureInfo.InvariantCulture)}"
            : "原因未知";
        warnings.Add($"PID {processId.ToString(CultureInfo.InvariantCulture)} 的{label}未读取。{reason}");
    }
}
