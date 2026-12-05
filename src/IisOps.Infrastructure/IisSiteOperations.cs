using System.Diagnostics;
using System.Globalization;
using IisOps.Core;
using Microsoft.Web.Administration;

namespace IisOps.Infrastructure;

public sealed class IisSiteOperations : ISiteOperations
{
    private readonly IDiagnosticLog _log;
    private readonly IDeployPathStore _paths;
    private readonly IDeploymentStore? _deployments;

    public IisSiteOperations(IDiagnosticLog log, IDeployPathStore? paths = null, IDeploymentStore? deployments = null)
    {
        _log = log;
        _paths = paths ?? new MemoryDeployPaths();
        _deployments = deployments;
    }

    public SiteChange Start(string siteName) => Warm(siteName, StartSite(siteName));

    public SiteChange Restart(string siteName)
    {
        var stopped = Stop(siteName);
        if (!stopped.Ok)
        {
            return stopped;
        }

        var started = StartSite(siteName);
        return Warm(siteName, new SiteChange(started.Ok, [.. stopped.Lines, .. started.Lines]));
    }

    public string ResolveSite(string nameOrId)
    {
        if (!long.TryParse(nameOrId, NumberStyles.None, CultureInfo.InvariantCulture, out var id))
        {
            return nameOrId;
        }

        try
        {
            using var manager = new ServerManager();
            if (Find(manager, nameOrId) is not null)
            {
                return nameOrId;
            }

            return manager.Sites.FirstOrDefault(site => site.Id == id)?.Name ?? nameOrId;
        }
        catch (Exception ex)
        {
            _log.Write("Error", "Site", FailureClassification.Classify(ex).Code);
            return nameOrId;
        }
    }

    private SiteChange Warm(string siteName, SiteChange change)
    {
        if (!change.Ok)
        {
            return change;
        }

        WarmSite(siteName);
        return new SiteChange(true, [.. change.Lines, "已发起站点预热请求。"]);
    }

    private SiteChange StartSite(string siteName) => Run(siteName, static (manager, site, lines) =>
    {
        foreach (var poolName in PoolNames(site))
        {
            var pool = manager.ApplicationPools[poolName];
            if (pool is null || pool.State == ObjectState.Started)
            {
                continue;
            }

            pool.Start();
            lines.Add($"已启动应用程序池：{pool.Name}。");
        }

        if (site.State != ObjectState.Started)
        {
            site.Start();
        }

        lines.Add($"已启动站点：{site.Name}。");
    });

    public SiteChange Stop(string siteName) => Run(siteName, static (manager, site, lines) =>
    {
        var applications = AllApplications(manager);
        if (site.State != ObjectState.Stopped)
        {
            site.Stop();
            lines.Add($"已停止站点：{site.Name}。");
        }
        else
        {
            lines.Add($"站点已经停止：{site.Name}。");
        }

        foreach (var poolName in PoolNames(site))
        {
            if (!PoolOwnership.IsExclusive(site.Name, poolName, applications))
            {
                lines.Add($"应用程序池 {poolName} 还在给其他站点使用，没有停止。");
                continue;
            }

            var pool = manager.ApplicationPools[poolName];
            if (pool is null || pool.State == ObjectState.Stopped)
            {
                continue;
            }

            pool.Stop();
            lines.Add($"已停止应用程序池：{pool.Name}。");
        }
    });

    public IReadOnlyList<string> Inspect(string siteName)
    {
        try
        {
            using var manager = new ServerManager();
            var site = Find(manager, siteName);
            if (site is null)
            {
                return ["找不到这个站点。"];
            }

            var pools = new List<(string Name, ApplicationPool? Pool)>();
            foreach (var name in PoolNames(site))
            {
                pools.Add((name, manager.ApplicationPools[name]));
            }

            return IisInspect.Format(site, pools, ApplicationStatuses(site, manager)).Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        }
        catch (Exception ex)
        {
            _log.Write("Error", "Site", FailureClassification.Classify(ex).Code);
            _log.WriteException(ex);
            return [FailureClassification.Classify(ex).Message];
        }
    }

    public string? RootPath(string siteName)
    {
        try
        {
            using var manager = new ServerManager();
            var site = Find(manager, siteName);
            var application = site?.Applications["/"];
            var path = application?.VirtualDirectories["/"]?.PhysicalPath;
            return string.IsNullOrWhiteSpace(path) ? null : Environment.ExpandEnvironmentVariables(path);
        }
        catch (Exception ex)
        {
            _log.Write("Error", "Site", FailureClassification.Classify(ex).Code);
            _log.WriteException(ex);
            return null;
        }
    }

    public long SiteId(string siteName)
    {
        try
        {
            using var manager = new ServerManager();
            return Find(manager, siteName)?.Id ?? 0;
        }
        catch (Exception ex)
        {
            _log.Write("Error", "Site", FailureClassification.Classify(ex).Code);
            return 0;
        }
    }

    public void SetDeployPath(string siteName, bool frontend, string path) => _paths.Set(siteName, RootPath(siteName), frontend, path);

    public IReadOnlyList<DeployPathEntry> DeployPaths() => _paths.All();

    public IReadOnlyList<string> SiteNames()
    {
        try
        {
            using var manager = new ServerManager();
            return manager.Sites.Select(site => site.Name).ToArray();
        }
        catch (Exception ex)
        {
            _log.Write("Error", "Site", FailureClassification.Classify(ex).Code);
            return [];
        }
    }

    public TimeSpan ShutdownLimit(string siteName)
    {
        try
        {
            using var manager = new ServerManager();
            var site = Find(manager, siteName);
            var poolName = site?.Applications["/"]?.ApplicationPoolName;
            var limit = string.IsNullOrWhiteSpace(poolName)
                ? TimeSpan.Zero
                : manager.ApplicationPools[poolName]?.ProcessModel.ShutdownTimeLimit ?? TimeSpan.Zero;
            return limit > TimeSpan.Zero ? limit : TimeSpan.FromSeconds(90);
        }
        catch (Exception)
        {
            return TimeSpan.FromSeconds(90);
        }
    }

    public async Task<IReadOnlyList<string>> DeployAsync(DeployCall call, CancellationToken cancellationToken = default)
    {
        var lines = new List<string>();
        var watch = Stopwatch.StartNew();
        var restart = false;
        var succeeded = false;
        var fileCount = 0;
        void Emit(string text, bool replace = false)
        {
            var line = DeployText.At(DateTimeOffset.Now, text);
            if (replace && lines.Count > 0)
            {
                lines[^1] = line;
            }
            else
            {
                lines.Add(line);
            }

            call.Progress?.Invoke(line, replace);
        }

        void EmitChange(SiteChange change)
        {
            foreach (var line in change.Lines)
            {
                Emit(line);
            }
        }

        var target = string.IsNullOrWhiteSpace(call.Target)
            ? call.StopSite ? "backend" : "frontend"
            : call.Target;

        IReadOnlyList<string> Finish(bool warm = false)
        {
            if (warm)
            {
                Emit("已发起站点预热请求。");
                WarmSite(call.SiteName);
            }

            Emit(DeployText.Duration(watch.Elapsed));
            try
            {
                _deployments?.Save(new DeploymentNote(
                    call.SiteName,
                    target,
                    call.Destination,
                    call.ArchivePath,
                    succeeded,
                    fileCount,
                    watch.Elapsed.TotalSeconds,
                    call.Actor,
                    lines.ToArray()));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _log.WriteException(ex);
            }

            return lines;
        }

        _log.Write("Information", "Deploy", "开始");
        Emit(DeployText.Command(call.SiteName, call.ArchivePath, target, call.Destination));
        Emit($"已定位站点目录：{call.Destination}。");
        var archivePath = call.ArchivePath;
        try
        {
            if (ArchiveUrls.IsRemote(archivePath))
            {
                try
                {
                    var downloaded = await ArchiveDownload.SaveAsync(archivePath, message => Emit(message), cancellationToken).ConfigureAwait(false);
                    archivePath = downloaded.FirstPath;
                    if (downloaded.Parts > 1)
                    {
                        Emit($"已下载 {downloaded.Parts.ToString(CultureInfo.InvariantCulture)} 卷。");
                    }
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex) when (ex is IOException or HttpRequestException or InvalidOperationException or TaskCanceledException)
                {
                    _log.WriteException(ex);
                    Emit("下载没有完成。");
                    return Finish();
                }
            }

            ArchivePackage package;
            try
            {
                package = ArchivePackage.Open(archivePath);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or NotSupportedException)
            {
                _log.WriteException(ex);
                Emit("压缩包打不开。");
                return Finish();
            }

            var length = new FileInfo(archivePath).Length;
            Emit($"正在验证部署压缩包：{archivePath}，大小 {MemoryText.Format(length)}，内含 {package.Files.Count.ToString(CultureInfo.InvariantCulture)} 个文件。");
            if (package.HasWrapper)
            {
                Emit("压缩包套了一层目录，将覆盖里面的内容。");
            }

            if (package.Files.Count == 0)
            {
                Emit("压缩包里没有文件。");
                return Finish();
            }

            if (call.WarnDll && package.HasDll && call.ConfirmDll?.Invoke() != true)
            {
                Emit("已取消。压缩包含有 dll，目标是 Frontend。");
                return Finish();
            }

            if (call.StopSite)
            {
                var stopped = Stop(call.SiteName);
                EmitChange(stopped);
                if (!stopped.Ok)
                {
                    return Finish();
                }

                restart = true;
            }

            var unlocked = await WaitUntilUnlocked(
                call.Destination,
                package.Files,
                ShutdownLimit(call.SiteName),
                Emit,
                cancellationToken).ConfigureAwait(false);
            if (!unlocked)
            {
                Emit("文件仍被锁定，已超过 Shutdown Time Limit。");
                if (restart)
                {
                    EmitChange(StartSite(call.SiteName));
                    restart = false;
                }

                return Finish();
            }

            try
            {
                Emit("正在执行解压覆盖：");
                var written = package.ExtractTo(call.Destination, cancellationToken);
                foreach (var file in written)
                {
                    Emit($"覆盖文件：{file}");
                }

                fileCount = written.Count;
                succeeded = true;
                Emit($"部署完成，共覆盖 {written.Count.ToString(CultureInfo.InvariantCulture)} 个文件。");
                _log.Write("Information", "Deploy", $"完成 文件数={written.Count.ToString(CultureInfo.InvariantCulture)}");
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
            {
                _log.WriteException(ex);
                Emit("覆盖没有完成。");
            }

            if (restart)
            {
                EmitChange(StartSite(call.SiteName));
                restart = false;
            }

            return Finish(succeeded);
        }
        catch (OperationCanceledException)
        {
            if (restart)
            {
                try
                {
                    EmitChange(StartSite(call.SiteName));
                }
                catch (Exception ex)
                {
                    _log.WriteException(ex);
                }
            }

            throw;
        }
    }

    private void WarmSite(string siteName)
    {
        (string Url, string? Host)[] targets;
        try
        {
            targets = WarmTargets(siteName);
        }
        catch (Exception ex)
        {
            _log.WriteException(ex);
            return;
        }

        foreach (var target in targets)
        {
            _ = Task.Run(() => WarmOnce(target.Url, target.Host));
        }
    }

    private static async Task WarmOnce(string url, string? host)
    {
        using var client = new HttpClient(new HttpClientHandler
        {
            ServerCertificateCustomValidationCallback = static (_, _, _, _) => true,
        })
        {
            Timeout = TimeSpan.FromSeconds(20),
        };

        // The pool may still be starting right after Start; HTTP.sys answers 503 until it is up.
        for (var attempt = 0; attempt < 5; attempt++)
        {
            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, url);
                if (!string.IsNullOrEmpty(host))
                {
                    request.Headers.Host = host;
                }

                using var response = await client.SendAsync(request).ConfigureAwait(false);
                if (response.StatusCode != System.Net.HttpStatusCode.ServiceUnavailable)
                {
                    return;
                }
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException)
            {
            }

            await Task.Delay(TimeSpan.FromSeconds(2)).ConfigureAwait(false);
        }
    }

    private static (string Url, string? Host)[] WarmTargets(string siteName)
    {
        using var manager = new ServerManager();
        var site = Find(manager, siteName);
        if (site is null)
        {
            return [];
        }

        var targets = new List<(string Url, string? Host)>();
        foreach (Binding binding in site.Bindings)
        {
            var protocol = binding.Protocol ?? "";
            if (!protocol.EqualsAnyIgnoreCase("http", "https"))
            {
                continue;
            }

            var information = binding.BindingInformation ?? "";
            var hostAt = information.LastIndexOf(':');
            var portAt = hostAt > 0 ? information.LastIndexOf(':', hostAt - 1) : -1;
            if (portAt < 0 || !int.TryParse(information[(portAt + 1)..hostAt], NumberStyles.None, CultureInfo.InvariantCulture, out var port))
            {
                continue;
            }

            var address = information[..portAt];
            var host = information[(hostAt + 1)..];
            var server = address is "" or "*" ? "127.0.0.1" : address;
            var url = $"{protocol.ToLowerInvariant()}://{server}:{port.ToString(CultureInfo.InvariantCulture)}/";
            targets.Add((url, host.Length == 0 ? null : host));
        }

        return targets.Distinct().ToArray();
    }

    private SiteChange Run(string siteName, Action<ServerManager, Site, List<string>> change)
    {
        var lines = new List<string>();
        try
        {
            using var manager = new ServerManager();
            var site = Find(manager, siteName);
            if (site is null)
            {
                lines.Add("找不到这个站点。");
                return new SiteChange(false, lines);
            }

            change(manager, site, lines);
            try
            {
                manager.CommitChanges();
            }
            catch (Exception ex)
            {
                _log.WriteException(ex);
            }

            return new SiteChange(true, lines);
        }
        catch (Exception ex)
        {
            _log.WriteException(ex);
            lines.Add(FailureClassification.Classify(ex).Message);
            return new SiteChange(false, lines);
        }
    }

    private async Task<(bool Ok, int Count)> CopyFilesAsync(
        DeployCall call,
        Action<string, bool> emit,
        CancellationToken cancellationToken)
    {
        var files = call.Files ?? [];
        if (files.Any(file => DeployFiles.IsArchive(file.RelativePath)))
        {
            emit("这些文件按原样覆盖，不会解压其中的压缩包。", false);
        }

        if (call.WarnDll
            && files.Any(file => file.RelativePath.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
            && call.ConfirmDll?.Invoke() != true)
        {
            emit("已取消。包含 dll，这个部署项不重启站点。", false);
            return (false, 0);
        }

        var relative = new List<string>();
        var skipped = 0;
        foreach (var file in files)
        {
            if (DeployFiles.IsPreservedConfig(file.RelativePath))
            {
                emit($"已跳过配置文件：{file.RelativePath}", false);
                skipped++;
                continue;
            }

            var safe = DeployFiles.SafeRelative(file.RelativePath);
            if (safe is null || string.IsNullOrWhiteSpace(file.SourcePath) || !File.Exists(file.SourcePath))
            {
                emit($"找不到文件：{file.RelativePath}", false);
                return (false, 0);
            }

            relative.Add(safe);
        }

        if (relative.Count == 0)
        {
            emit(skipped > 0 ? "没有需要覆盖的文件，配置文件已保留。" : "没有可覆盖的文件。", false);
            return (skipped > 0, 0);
        }

        var restart = false;
        if (call.StopSite)
        {
            var stopped = Stop(call.SiteName);
            foreach (var line in stopped.Lines)
            {
                emit(line, false);
            }

            if (!stopped.Ok)
            {
                return (false, 0);
            }

            if (!WaitUntilStopped(call.SiteName, ShutdownLimit(call.SiteName)))
            {
                emit("等待停止超时，仍会尝试覆盖并启动。", false);
            }

            restart = true;
        }

        var unlocked = await WaitUntilUnlocked(
            call.Destination,
            relative,
            ShutdownLimit(call.SiteName),
            emit,
            cancellationToken).ConfigureAwait(false);
        if (!unlocked)
        {
            emit("文件仍被锁定，已超过 Shutdown Time Limit。", false);
            if (restart)
            {
                foreach (var line in StartSite(call.SiteName).Lines)
                {
                    emit(line, false);
                }
            }

            return (false, 0);
        }

        var written = 0;
        try
        {
            foreach (var file in files)
            {
                if (DeployFiles.IsPreservedConfig(file.RelativePath))
                {
                    continue;
                }

                var safe = DeployFiles.SafeRelative(file.RelativePath)!;
                var destinationFile = Path.Combine(call.Destination, safe.Replace('/', Path.DirectorySeparatorChar));
                var folder = Path.GetDirectoryName(destinationFile);
                if (!string.IsNullOrEmpty(folder))
                {
                    Directory.CreateDirectory(folder);
                }

                cancellationToken.ThrowIfCancellationRequested();
                File.Copy(file.SourcePath, destinationFile, overwrite: true);
                emit($"覆盖文件：{safe}", false);
                written++;
            }

            emit($"部署完成，共覆盖 {written.ToString(CultureInfo.InvariantCulture)} 个文件。", false);
            _log.Write("Information", "Deploy", $"完成 文件数={written.ToString(CultureInfo.InvariantCulture)}");
        }
        catch (OperationCanceledException)
        {
            if (restart)
            {
                foreach (var line in StartSite(call.SiteName).Lines)
                {
                    emit(line, false);
                }
            }

            throw;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _log.WriteException(ex);
            emit("覆盖没有完成。", false);
            if (restart)
            {
                foreach (var line in StartSite(call.SiteName).Lines)
                {
                    emit(line, false);
                }
            }

            return (false, written);
        }

        if (restart)
        {
            var started = StartSite(call.SiteName);
            foreach (var line in started.Lines)
            {
                emit(line, false);
            }

            if (!started.Ok)
            {
                return (false, written);
            }
        }

        return (true, written);
    }

    private bool WaitUntilStopped(string siteName, TimeSpan limit)
    {
        var deadline = DateTime.UtcNow + limit;
        while (true)
        {
            if (IsFullyStopped(siteName))
            {
                return true;
            }

            if (DateTime.UtcNow >= deadline)
            {
                return false;
            }

            Thread.Sleep(300);
        }
    }

    private bool IsFullyStopped(string siteName)
    {
        try
        {
            using var manager = new ServerManager();
            var site = Find(manager, siteName);
            if (site is null || ReadState(() => site.State) != ObjectState.Stopped)
            {
                return false;
            }

            var applications = AllApplications(manager).ToArray();
            foreach (var poolName in PoolNames(site))
            {
                if (!PoolOwnership.IsExclusive(site.Name, poolName, applications))
                {
                    continue;
                }

                var pool = manager.ApplicationPools[poolName];
                if (pool is null)
                {
                    continue;
                }

                if (ReadState(() => pool.State) != ObjectState.Stopped)
                {
                    return false;
                }
            }

            return true;
        }
        catch (Exception ex)
        {
            _log.WriteException(ex);
            return false;
        }
    }

    private static bool BecomeStarted(Func<ObjectState> read, Action start)
    {
        var deadline = DateTime.UtcNow.AddSeconds(20);
        Exception? last = null;
        while (true)
        {
            ObjectState? state = null;
            var readable = false;
            try
            {
                state = read();
                readable = true;
            }
            catch (Exception ex) when (ex is COMException or InvalidOperationException or TimeoutException)
            {
                last = ex;
            }

            if (readable && state == ObjectState.Started)
            {
                return false;
            }

            if (!readable || state is ObjectState.Stopped or ObjectState.Unknown)
            {
                try
                {
                    start();
                    return true;
                }
                catch (Exception ex) when (ex is COMException or InvalidOperationException or TimeoutException)
                {
                    last = ex;
                }
            }

            if (DateTime.UtcNow >= deadline)
            {
                throw last ?? new InvalidOperationException("启动没有在限定时间内完成。");
            }

            Thread.Sleep(250);
        }
    }

    private static ObjectState? ReadState(Func<ObjectState> read)
    {
        try
        {
            return read();
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException or TimeoutException)
        {
            return null;
        }
    }

    private static Site? Find(ServerManager manager, string siteName) =>
        manager.Sites.FirstOrDefault(site => site.Name.EqualsIgnoreCase(siteName));

    private static List<(string Path, string Status)> ApplicationStatuses(Site site, ServerManager manager)
    {
        string? siteState = null;
        try
        {
            siteState = site.State.ToString();
        }
        catch (Exception) { }

        var rows = new List<(string Path, string Status)>();
        foreach (Application application in site.Applications)
        {
            var poolName = application.ApplicationPoolName;
            var pool = string.IsNullOrWhiteSpace(poolName) ? null : manager.ApplicationPools[poolName];
            string? poolState = null;
            int? workers = null;
            if (pool is not null)
            {
                try
                {
                    poolState = pool.State.ToString();
                }
                catch (Exception) { }

                try
                {
                    workers = pool.WorkerProcesses.Count;
                }
                catch (Exception) { }
            }

            rows.Add((application.Path ?? "", DisplayStatusRules.ForApplication(siteState, poolState, workers).ToString()));
        }

        return rows;
    }

    private static IEnumerable<string> PoolNames(Site site) =>
        site.Applications
            .Select(application => application.ApplicationPoolName)
            .Where(name => !string.IsNullOrWhiteSpace(name))
            .Distinct(StringComparer.OrdinalIgnoreCase)!;

    private static IEnumerable<(string Site, string Pool)> AllApplications(ServerManager manager)
    {
        foreach (Site site in manager.Sites)
        {
            foreach (Application application in site.Applications)
            {
                if (!string.IsNullOrWhiteSpace(application.ApplicationPoolName))
                {
                    yield return (site.Name, application.ApplicationPoolName);
                }
            }
        }
    }

    private static async Task<bool> WaitUntilUnlocked(
        string destination,
        IReadOnlyList<string> files,
        TimeSpan limit,
        Action<string, bool> emit,
        CancellationToken cancellationToken)
    {
        var wait = Stopwatch.StartNew();
        var dots = 3;
        emit(DeployText.Waiting(wait.Elapsed, dots), false);
        var deadline = DateTime.UtcNow + limit;
        while (!cancellationToken.IsCancellationRequested)
        {
            if (CanWrite(destination, files))
            {
                emit(DeployText.Waiting(wait.Elapsed, 3), true);
                return true;
            }

            if (DateTime.UtcNow >= deadline)
            {
                emit(DeployText.Waiting(wait.Elapsed, 3), true);
                return false;
            }

            dots = dots % 3 + 1;
            emit(DeployText.Waiting(wait.Elapsed, dots), true);
            await Task.Delay(400, cancellationToken).ConfigureAwait(false);
        }

        cancellationToken.ThrowIfCancellationRequested();
        return false;
    }

    private static bool CanWrite(string destination, IReadOnlyList<string> files)
    {
        foreach (var file in files)
        {
            var path = Path.Combine(destination, file.Replace('/', Path.DirectorySeparatorChar));
            if (!File.Exists(path))
            {
                continue;
            }

            try
            {
                using var stream = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return false;
            }
        }

        return true;
    }
}
