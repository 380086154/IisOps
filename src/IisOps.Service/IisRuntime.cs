using System.Collections.Concurrent;
using System.Globalization;
using IisOps.Core;
using IisOps.Data;
using IisOps.Infrastructure;

namespace IisOps.Service;

/// <summary>
/// 服务端唯一的 IIS 与数据库入口。后台按 SnapshotSeconds 采集，页面和桌面端只读已经发布的缓存。
/// 站点目录和站点名仍按 SiteCacheSeconds 短期缓存。启停和部署会叫醒采集，不再由读取本身去打 IIS。
/// </summary>
public sealed class IisRuntime : IDisposable
{
    private readonly IisSiteOperations _sites;
    private readonly CachedDeployPaths _paths;
    private readonly TimeSpan _snapshotInterval;
    private readonly TimeSpan _siteLifetime;
    private readonly ConcurrentDictionary<string, (string? Path, DateTimeOffset At)> _roots = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _pulseGate = new();
    private readonly object _pathGate = new();
    private readonly CancellationTokenSource _stop = new();
    private readonly object _life = new();
    private Task? _collector;
    private TaskCompletionSource _pulse = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private StatusState _status = StatusState.Empty;
    private PathState _pathState = PathState.Empty;
    private long _requested;
    private long _published = -1;
    private long _pathToken;
    private int _pathsReady;
    private (IReadOnlyList<string> Names, DateTimeOffset At)? _names;
    private bool _disposed;

    public IisRuntime(FileLog log, OpsDatabase database, ServiceInfo info, TimeSpan snapshotInterval, TimeSpan siteLifetime)
    {
        Log = log;
        Database = database;
        Info = info;
        Provider = new IisStatusProvider(log);
        _snapshotInterval = snapshotInterval;
        _siteLifetime = siteLifetime;
        _paths = new CachedDeployPaths(database, siteLifetime);
        _sites = new IisSiteOperations(log, _paths, database);
    }

    /// <summary>
    /// 开始采集。必须等服务已经向系统报告运行后再调用，否则读取 IIS 会卡在启动握手里。
    /// </summary>
    public void Start()
    {
        lock (_life)
        {
            if (_disposed || _collector is not null)
            {
                return;
            }

            _collector = Task.Run(() => LoopAsync(_stop.Token));
        }
    }

    public FileLog Log { get; }

    public OpsDatabase Database { get; }

    public ServiceInfo Info { get; }

    public IisStatusProvider Provider { get; }

    public IisSiteOperations Sites => _sites;

    public TimeSpan SnapshotInterval => _snapshotInterval;

    /// <summary>已经发布的快照。不等待下一次采集，也不读取 IIS。</summary>
    public SnapshotResult Published()
    {
        var state = Volatile.Read(ref _status);
        return new SnapshotResult(state.Snapshot, state.Snapshot is null || state.Stale, state.Error);
    }

    /// <summary>force 和 maxAge 保留给旧调用方，不再据此触发采集。</summary>
    public async Task<SnapshotResult> SnapshotAsync(bool force, TimeSpan? maxAge, CancellationToken cancellationToken)
    {
        _ = force;
        _ = maxAge;
        await WaitAttemptedAsync(cancellationToken).ConfigureAwait(false);
        var state = Volatile.Read(ref _status);
        return new SnapshotResult(state.Snapshot, state.Stale, state.Error);
    }

    public async Task<StatusFeed> ReadStatusAsync(bool full, long since, CancellationToken cancellationToken)
    {
        if (full)
        {
            await WaitFreshAsync(cancellationToken).ConfigureAwait(false);
        }
        else
        {
            await WaitAttemptedAsync(cancellationToken).ConfigureAwait(false);
        }

        return ToFeed(Volatile.Read(ref _status), full, since);
    }

    public async Task<DeployPathFeed> ReadDeployPathsAsync(bool full, long since, CancellationToken cancellationToken)
    {
        await WaitPathsAsync(cancellationToken).ConfigureAwait(false);
        return ToPathFeed(Volatile.Read(ref _pathState), full, since);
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
        PublishPathsAfterWrite();
        Log.Write("Information", "Deploy", $"设置部署路径 {siteName} {(frontend ? "frontend" : "backend")} 操作人={actor ?? ""}");
    }

    public IReadOnlyList<DeployItem> DeployPaths() => _paths.All();

    public IReadOnlyList<DeployTarget> Targets(long siteId) => _sites.Targets(siteId);

    public TargetSave SaveTarget(long siteId, DeployTarget target, string? actor)
    {
        var saved = _sites.SaveTarget(siteId, target);
        if (saved.Error is null)
        {
            PublishPathsAfterWrite();
            Log.Write("Information", "Deploy", $"设置部署项 {saved.Id.ToString(CultureInfo.InvariantCulture)} {target.Name} 操作人={actor ?? ""}");
        }

        return saved;
    }

    public string? ReorderTargets(IReadOnlyList<TargetOrder> items, string? actor)
    {
        items ??= [];
        var error = _sites.ReorderTargets(items);
        if (error is null && items.Count > 0)
        {
            PublishPathsAfterWrite();
            Log.Write("Information", "Deploy", $"调整部署项顺序 {string.Join(",", items.Select(item => item.Id.ToString(CultureInfo.InvariantCulture)))} 操作人={actor ?? ""}");
        }

        return error;
    }

    public bool DeleteTarget(long id, string? actor)
    {
        var removed = _sites.DeleteTarget(id);
        if (removed)
        {
            PublishPathsAfterWrite();
            Log.Write("Information", "Deploy", $"删除部署项 {id.ToString(CultureInfo.InvariantCulture)} 操作人={actor ?? ""}");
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
                true,
                selected?.VersionRule),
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
        Interlocked.Increment(ref _requested);
        _roots.Clear();
        _names = null;
        _paths.Invalidate();
    }

    public void Dispose()
    {
        Task? collector;
        lock (_life)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            collector = _collector;
        }

        _stop.Cancel();
        lock (_pulseGate)
        {
            _published = _requested;
        }

        Volatile.Write(ref _pathsReady, 1);
        Pulse();
        try
        {
            collector?.Wait(TimeSpan.FromSeconds(2));
        }
        catch (AggregateException)
        {
        }

        _stop.Dispose();
    }

    private async Task LoopAsync(CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            long target;
            lock (_pulseGate)
            {
                target = _requested;
            }

            try
            {
                await CycleAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                MarkPublished(target);
                break;
            }
            catch (Exception ex)
            {
                Log.WriteException(ex);
                PublishStatusFailure(IisFailure.For(IisErrorCodes.Unexpected));
            }

            MarkPublished(target);
            if (Volatile.Read(ref _requested) > target)
            {
                continue;
            }

            try
            {
                await WaitIntervalAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                break;
            }
        }
    }

    private async Task CycleAsync(CancellationToken cancellationToken)
    {
        var status = CollectStatusAsync(cancellationToken);
        var paths = Task.Run(RefreshPaths, cancellationToken);
        await Task.WhenAll(status, paths).ConfigureAwait(false);
    }

    private async Task CollectStatusAsync(CancellationToken cancellationToken)
    {
        try
        {
            var snapshot = await Provider.GetSnapshotAsync(cancellationToken).ConfigureAwait(false);
            PublishStatus(snapshot);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (IisCollectionException ex)
        {
            Log.Write("Error", "Collection", $"硬性失败 {ex.Failure.Code}");
            PublishStatusFailure(ex.Failure);
        }
    }

    private void PublishStatus(IisSnapshot snapshot)
    {
        var current = Volatile.Read(ref _status);
        var incoming = new List<(string Key, SiteModel Value, string Fingerprint)>(snapshot.Sites.Count);
        foreach (var site in snapshot.Sites)
        {
            incoming.Add((site.Id.ToString(CultureInfo.InvariantCulture), site, SiteChangeFingerprint.Of(site)));
        }

        var board = ChangeBoard<SiteModel>.Diff(current.Board, incoming, SiteChangeFingerprint.MemoryChanged);
        if (!current.Ready)
        {
            Log.Write("Information", "Collection", $"已采集 {snapshot.Sites.Count.ToString(CultureInfo.InvariantCulture)} 个站点");
        }

        Volatile.Write(ref _status, new StatusState(board, snapshot, false, null));
        Pulse();
    }

    private void PublishStatusFailure(IisFailure failure)
    {
        var current = Volatile.Read(ref _status);
        Volatile.Write(ref _status, new StatusState(current.Board, current.Snapshot, current.Snapshot is not null, failure));
        Pulse();
    }

    private void RefreshPaths()
    {
        long token;
        lock (_pathGate)
        {
            token = _pathToken;
        }

        IReadOnlyList<DeployItem> items;
        try
        {
            items = _paths.Reload();
        }
        catch (Exception ex)
        {
            Log.WriteException(ex);
            Volatile.Write(ref _pathsReady, 1);
            Pulse();
            return;
        }

        PublishPathItems(items, token, fromCollector: true);
        Volatile.Write(ref _pathsReady, 1);
        Pulse();
    }

    private void PublishPathsAfterWrite()
    {
        IReadOnlyList<DeployItem> items;
        try
        {
            items = _paths.All();
        }
        catch (Exception ex)
        {
            Log.WriteException(ex);
            return;
        }

        lock (_pathGate)
        {
            _pathToken++;
            var board = DiffPaths(_pathState.Board, items);
            Volatile.Write(ref _pathState, new PathState(board));
        }

        Volatile.Write(ref _pathsReady, 1);
        Pulse();
    }

    private void PublishPathItems(IReadOnlyList<DeployItem> items, long token, bool fromCollector)
    {
        lock (_pathGate)
        {
            if (fromCollector && token != _pathToken)
            {
                return;
            }

            var board = DiffPaths(_pathState.Board, items);
            Volatile.Write(ref _pathState, new PathState(board));
        }
    }

    private static ChangeBoard<DeployPathGroupData> DiffPaths(ChangeBoard<DeployPathGroupData> previous, IReadOnlyList<DeployItem> items)
    {
        var incoming = new List<(string Key, DeployPathGroupData Value, string Fingerprint)>();
        foreach (var group in DeployPathGroups.Group(items))
        {
            incoming.Add((group.SiteId.ToString(CultureInfo.InvariantCulture), group, DeployPathGroups.Fingerprint(group)));
        }

        return ChangeBoard<DeployPathGroupData>.Diff(previous, incoming);
    }

    private async Task WaitFreshAsync(CancellationToken cancellationToken)
    {
        while (true)
        {
            Task wait;
            lock (_pulseGate)
            {
                if (Volatile.Read(ref _published) >= Volatile.Read(ref _requested))
                {
                    return;
                }

                wait = _pulse.Task;
            }

            await wait.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task WaitAttemptedAsync(CancellationToken cancellationToken)
    {
        while (Volatile.Read(ref _published) < 0)
        {
            Task wait;
            lock (_pulseGate)
            {
                if (Volatile.Read(ref _published) >= 0)
                {
                    return;
                }

                wait = _pulse.Task;
            }

            await wait.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task WaitPathsAsync(CancellationToken cancellationToken)
    {
        while (Volatile.Read(ref _pathsReady) == 0)
        {
            Task wait;
            lock (_pulseGate)
            {
                if (Volatile.Read(ref _pathsReady) != 0)
                {
                    return;
                }

                wait = _pulse.Task;
            }

            await wait.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task WaitIntervalAsync(CancellationToken cancellationToken)
    {
        var due = DateTimeOffset.UtcNow + _snapshotInterval;
        while (DateTimeOffset.UtcNow < due)
        {
            if (Volatile.Read(ref _requested) > Volatile.Read(ref _published))
            {
                return;
            }

            var slice = due - DateTimeOffset.UtcNow;
            if (slice > TimeSpan.FromMilliseconds(200))
            {
                slice = TimeSpan.FromMilliseconds(200);
            }

            if (slice <= TimeSpan.Zero)
            {
                return;
            }

            await Task.Delay(slice, cancellationToken).ConfigureAwait(false);
        }
    }

    private void MarkPublished(long target)
    {
        lock (_pulseGate)
        {
            if (_published < target)
            {
                _published = target;
            }
        }

        Pulse();
    }

    private void Pulse()
    {
        TaskCompletionSource current;
        lock (_pulseGate)
        {
            current = _pulse;
            _pulse = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        }

        current.TrySetResult();
    }

    private static StatusFeed ToFeed(StatusState state, bool full, long since)
    {
        var snapshot = state.Snapshot;
        var rows = new List<SiteChangeRow>();
        foreach (var entry in state.Board.Select(full, since)
            .OrderBy(item => item.Value.Id))
        {
            rows.Add(new SiteChangeRow(full ? ChangeKind.Current : entry.Kind, entry.Revision, entry.Value));
        }

        return new StatusFeed(
            state.Board.Revision,
            full,
            state.Ready,
            snapshot?.ServerName ?? "",
            snapshot?.CollectedAt ?? default,
            full ? snapshot?.WorkingSetBytes ?? 0 : 0,
            snapshot?.Warnings ?? [],
            state.Stale,
            state.Error,
            full ? snapshot?.ApplicationPools ?? [] : [],
            rows);
    }

    private static DeployPathFeed ToPathFeed(PathState state, bool full, long since)
    {
        var rows = new List<DeployPathChange>();
        foreach (var entry in state.Board.Select(full, since).OrderBy(item => item.Value.SiteId))
        {
            rows.Add(new DeployPathChange(full ? ChangeKind.Current : entry.Kind, entry.Revision, entry.Value));
        }

        return new DeployPathFeed(state.Board.Revision, full, rows);
    }

    private sealed class StatusState
    {
        public static readonly StatusState Empty = new(ChangeBoard<SiteModel>.Empty, null, false, null);

        public StatusState(ChangeBoard<SiteModel> board, IisSnapshot? snapshot, bool stale, IisFailure? error)
        {
            Board = board;
            Snapshot = snapshot;
            Stale = stale;
            Error = error;
        }

        public ChangeBoard<SiteModel> Board { get; }

        public IisSnapshot? Snapshot { get; }

        public bool Stale { get; }

        public IisFailure? Error { get; }

        public bool Ready => Snapshot is not null;
    }

    private sealed class PathState
    {
        public static readonly PathState Empty = new(ChangeBoard<DeployPathGroupData>.Empty);

        public PathState(ChangeBoard<DeployPathGroupData> board) => Board = board;

        public ChangeBoard<DeployPathGroupData> Board { get; }
    }
}
