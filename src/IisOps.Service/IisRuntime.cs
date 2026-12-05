using System.Collections.Concurrent;
using IisOps.Core;
using IisOps.Data;
using IisOps.Infrastructure;

namespace IisOps.Service;

/// <summary>
/// 服务端唯一的 IIS 与数据库入口。所有连接进来的 Web 站点和桌面端共用这里的缓存：
/// 快照按单次采集合并请求，站点目录和站点名短期缓存，部署路径整表缓存，启停和部署后立即失效。
/// </summary>
public sealed class IisRuntime
{
    private readonly IisSiteOperations _sites;
    private readonly CachedDeployPaths _paths;
    private readonly TimeSpan _siteLifetime;
    private readonly ConcurrentDictionary<string, (string? Path, DateTimeOffset At)> _roots = new(StringComparer.OrdinalIgnoreCase);
    private (IReadOnlyList<string> Names, DateTimeOffset At)? _names;

    public IisRuntime(FileLog log, OpsDatabase database, ServiceInfo info, TimeSpan snapshotInterval, TimeSpan siteLifetime)
    {
        Log = log;
        Database = database;
        Info = info;
        Provider = new IisStatusProvider(log);
        Cache = new SnapshotCache(Provider, snapshotInterval);
        _siteLifetime = siteLifetime;
        _paths = new CachedDeployPaths(database, siteLifetime);
        _sites = new IisSiteOperations(log, _paths, database);
    }

    public FileLog Log { get; }

    public OpsDatabase Database { get; }

    public ServiceInfo Info { get; }

    public IisStatusProvider Provider { get; }

    public SnapshotCache Cache { get; }

    public IisSiteOperations Sites => _sites;

    public async Task<SnapshotResult> SnapshotAsync(bool force, TimeSpan? maxAge, CancellationToken cancellationToken)
    {
        var read = await Cache.ReadAsync(force, maxAge, cancellationToken).ConfigureAwait(false);
        if (!read.FromCache)
        {
            //if (read.Snapshot is not null && !read.Stale)
            //{
            //    SnapshotLog.Write(Log, read.Snapshot);
            //}

            if (read.Error is IisFailure failure)
            {
                Log.Write("Error", "Collection", $"硬性失败 {failure.Code}");
            }
        }

        return new SnapshotResult(read.Snapshot, read.Stale, read.Error);
    }

    public SiteChange Change(string action, string nameOrId, string? actor, string? terminal)
    {
        var site = _sites.ResolveSite(nameOrId);
        var change = action switch
        {
            "start" => _sites.Start(site),
            "stop" => _sites.Stop(site),
            _ => _sites.Restart(site),
        };
        Invalidate();
        Log.Write("Information", "Site", $"{action} {site} 结果={(change.Ok ? "成功" : "失败")} 操作人={actor ?? ""} 终端={terminal ?? ""}");
        try
        {
            Database.Save(new DeploymentNote(site, action, RootPath(site) ?? "", "", change.Ok, 0, 0, actor, change.Lines, terminal, SiteId: _sites.SiteId(site)));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.WriteException(ex);
        }

        return change;
    }

    public string? RootPath(string siteName)
    {
        var now = DateTimeOffset.UtcNow;
        if (_roots.TryGetValue(siteName, out var hit) && now - hit.At < _siteLifetime)
        {
            return hit.Path;
        }

        var path = _sites.RootPath(siteName);
        _roots[siteName] = (path, now);
        return path;
    }

    public IReadOnlyList<string> SiteNames()
    {
        var now = DateTimeOffset.UtcNow;
        if (_names is { } hit && now - hit.At < _siteLifetime)
        {
            return hit.Names;
        }

        var names = _sites.SiteNames();
        _names = (names, now);
        return names;
    }

    public string? DeployPath(string siteName, bool frontend) => _sites.DeployPath(siteName, frontend);

    public void SetDeployPath(string siteName, bool frontend, string path, string? actor)
    {
        _sites.SetDeployPath(siteName, frontend, path);
        Log.Write("Information", "Deploy", $"设置部署路径 {siteName} {(frontend ? "frontend" : "backend")} 操作人={actor ?? ""}");
    }

    public IReadOnlyList<DeployItem> DeployPaths() => _paths.All();

    public IReadOnlyList<DeployTarget> Targets(long siteId) => _sites.Targets(siteId);

    public TargetSave SaveTarget(long siteId, DeployTarget target, string? actor)
    {
        var saved = _sites.SaveTarget(siteId, target);
        if (saved.Error is null)
        {
            Log.Write("Information", "Deploy", $"设置部署项 {saved.Id.ToString(System.Globalization.CultureInfo.InvariantCulture)} {target.Name} 操作人={actor ?? ""}");
        }

        return saved;
    }

    public string? ReorderTargets(IReadOnlyList<TargetOrder> items, string? actor)
    {
        items ??= [];
        var error = _sites.ReorderTargets(items);
        if (error is null && items.Count > 0)
        {
            Log.Write("Information", "Deploy", $"调整部署项顺序 {string.Join(",", items.Select(item => item.Id.ToString(System.Globalization.CultureInfo.InvariantCulture)))} 操作人={actor ?? ""}");
        }

        return error;
    }

    public bool DeleteTarget(long id, string? actor)
    {
        var removed = _sites.DeleteTarget(id);
        if (removed)
        {
            Log.Write("Information", "Deploy", $"删除部署项 {id.ToString(System.Globalization.CultureInfo.InvariantCulture)} 操作人={actor ?? ""}");
        }

        return removed;
    }

    public async Task<SiteChange> RedeployAsync(long id, string? actor, string? terminal)
    {
        var found = Database.Find(id);
        if (found is null)
        {
            return new SiteChange(false, ["没有这条部署记录。"]);
        }

        var row = found.Value.Row;
        if (string.IsNullOrWhiteSpace(row.Archive))
        {
            return Remember(row, actor, terminal, "这条记录没有部署文件，不能重新部署。");
        }

        var archive = row.Archive;
        IReadOnlyList<DeployFile>? files = null;
        if (!ArchiveUrls.IsRemote(archive) && Directory.Exists(archive))
        {
            files = UploadBatch.Read(archive);
            if (files.Count == 0)
            {
                return Remember(row, actor, terminal, "部署文件已经不在，无法重新部署。");
            }

            archive = "";
        }
        else if (!ArchiveUrls.IsRemote(archive) && !File.Exists(archive))
        {
            return Remember(row, actor, terminal, "部署文件已经不在，无法重新部署。");
        }

        var siteName = row.SiteId > 0 ? Sites.ResolveSite(row.SiteId.ToString(System.Globalization.CultureInfo.InvariantCulture)) : row.SiteName;
        var selected = DeployTargetRules.Find(Targets(Sites.SiteId(siteName)), row.Target);
        var destination = !string.IsNullOrWhiteSpace(row.Destination) ? row.Destination : selected?.Path ?? "";
        if (string.IsNullOrWhiteSpace(destination))
        {
            return Remember(row, actor, terminal, "这条记录没有部署目录，不能重新部署。");
        }

        var result = await Sites.DeployAsync(
            new DeployCall(
                siteName,
                archive,
                destination,
                selected?.Restart == true,
                false,
                null,
                row.Target,
                null,
                actor,
                files,
                terminal,
                row.Id,
                true),
            CancellationToken.None).ConfigureAwait(false);
        Invalidate();
        var ok = result.Any(line => line.Contains("部署完成", StringComparison.Ordinal) || line.Contains("配置文件已保留", StringComparison.Ordinal));
        return new SiteChange(ok, result);
    }

    private SiteChange Remember(DeploymentRow row, string? actor, string? terminal, string message)
    {
        var lines = new[] { message };
        try
        {
            Database.Save(new DeploymentNote(row.SiteName, row.Target, row.Destination, row.Archive, false, 0, 0, actor, lines, terminal, row.Id, true, row.SiteId));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.WriteException(ex);
        }

        return new SiteChange(false, lines);
    }

    public void Invalidate()
    {
        Cache.Invalidate();
        _roots.Clear();
        _names = null;
        _paths.Invalidate();
    }
}
