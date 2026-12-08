using System.Globalization;
using System.Text.Json;
using IisOps.Core;

namespace IisOps.Web;

public static class StatusMapper
{
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public static object Document(IisSnapshot snapshot, bool stale, IisFailure? error) => new
    {
        serverName = snapshot.ServerName,
        collectedAt = snapshot.CollectedAt,
        workingSetBytes = snapshot.WorkingSetBytes,
        stale,
        warnings = snapshot.Warnings,
        serverNow = DateTimeOffset.UtcNow,
        error = error is null ? null : new { code = error.Value.Code, message = error.Value.Message },
        sites = snapshot.Sites.Select(site => Site(site)).ToArray(),
        applicationPools = snapshot.ApplicationPools.Select(Pool).ToArray(),
    };

    public static object FromFeed(StatusFeed feed) => new
    {
        revision = feed.Revision,
        full = feed.Full,
        serverName = feed.ServerName,
        collectedAt = feed.CollectedAt,
        workingSetBytes = feed.WorkingSetBytes,
        stale = feed.Stale,
        warnings = feed.Warnings,
        serverNow = DateTimeOffset.UtcNow,
        error = feed.Error is null ? null : new { code = feed.Error.Value.Code, message = feed.Error.Value.Message },
        sites = feed.Sites.Select(row => Site(row.Site, row.Change)).ToArray(),
        applicationPools = feed.ApplicationPools.Select(Pool).ToArray(),
    };

    public static object ErrorBody(IisFailure failure) => new
    {
        code = failure.Code,
        message = failure.Message,
    };

    public static object One(SiteModel site) => Site(site);

    private static object Site(SiteModel site, string? change = null) => new
    {
        change,
        id = site.Id,
        name = site.Name,
        rawState = site.RawState,
        status = site.Status.ToString(),
        uptime = Join(site.AttachedWorkers.Select(worker => worker.Uptime)),
        appPool = Pools(site),
        pid = Join(site.AttachedWorkers.Select(worker => worker.ProcessId.ToString(CultureInfo.InvariantCulture))),
        startedAt = Join(site.AttachedWorkers.Select(worker => worker.StartedAt?.ToUniversalTime().ToString("yyyy-MM-dd HH:mm:ss'Z'", CultureInfo.InvariantCulture) ?? DisplayStatusRules.Missing)),
        ports = StatusTable.Ports(site),
        memory = MemoryText.Format(site.WorkingSetBytes),
        workingSetBytes = site.WorkingSetBytes,
        applications = site.Applications.Select(app => new
        {
            path = app.Path,
            poolName = app.PoolName,
            status = app.Status.ToString(),
        }).ToArray(),
        bindings = site.BindingsRead
            ? site.Bindings.Select(binding => new { protocol = binding.Protocol, information = binding.Information }).ToArray()
            : null,
        self = SelfSite.Is(site),
        workers = site.AttachedWorkers.Select(Worker).ToArray(),
    };

    private static object Pool(PoolModel pool) => new
    {
        name = pool.Name,
        rawState = pool.RawState,
        workersRead = pool.WorkersRead,
        workers = pool.Workers.Select(Worker).ToArray(),
    };

    private static object Worker(WorkerModel worker) => new
    {
        processId = worker.ProcessId,
        processGuid = worker.ProcessGuid,
        rawState = worker.RawState,
        startedAt = worker.StartedAt,
        uptime = worker.Uptime,
        workingSetBytes = worker.WorkingSetBytes,
        privateBytes = worker.PrivateBytes,
        memory = MemoryText.Format(worker.WorkingSetBytes),
        privateMemory = MemoryText.Format(worker.PrivateBytes),
    };

    private static string Pools(SiteModel site)
    {
        var names = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var application in site.Applications)
        {
            if (application.Status == DisplayStatus.Running && seen.Add(application.PoolName))
            {
                names.Add(application.PoolName);
            }
        }

        return names.Count == 0 ? DisplayStatusRules.Missing : string.Join(", ", names);
    }

    private static string Join(IEnumerable<string> values)
    {
        var list = values.ToArray();
        return list.Length == 0 ? DisplayStatusRules.Missing : string.Join(", ", list);
    }
}
