using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Text.Json;
using IisOps.Core;

namespace IisOps.Desktop.Remote;

/// <summary>
/// 服务端执行模式下的站点操作。全部经 IisOps.Web 转给 IisOps.Service，数据也都落在服务端。
/// 本机压缩包先切片上传到 Web 的 StorageUrl，再由服务端解压部署。
/// </summary>
public sealed class RemoteSiteOperations : ISiteOperations
{
    private const int UploadRetries = 3;
    private static readonly TimeSpan RecoverWait = TimeSpan.FromMinutes(3);
    private readonly OpsWebClient _client;
    private readonly IDiagnosticLog _log;
    private readonly object _selfGate = new();
    private string? _selfName;
    private bool _selfKnown;

    public RemoteSiteOperations(OpsWebClient client, IDiagnosticLog log)
    {
        _client = client;
        _log = log;
    }

    public SiteChange Start(string siteName) => Change(siteName, "start");

    public SiteChange Stop(string siteName) => Change(siteName, "stop");

    public SiteChange Restart(string siteName) => Change(siteName, "restart");

    public string ResolveSite(string nameOrId) =>
        Call(() => _client.GetAsync<SiteBody>($"api/sites/{Escape(nameOrId)}/resolve", CancellationToken.None), null)?.Site ?? nameOrId;

    public IReadOnlyList<string> Inspect(string siteName)
    {
        try
        {
            return Sync(() => _client.GetAsync<LinesBody>($"api/sites/{Escape(siteName)}/inspect", CancellationToken.None)).Lines ?? [];
        }
        catch (RemoteException ex)
        {
            return [ex.Message];
        }
    }

    public string? RootPath(string siteName) =>
        Call(() => _client.GetAsync<PathBody>($"api/sites/{Escape(siteName)}/root", CancellationToken.None), null)?.Path;

    public IReadOnlyList<string> SiteNames() =>
        Call(() => _client.GetAsync<string[]>("api/site-names", CancellationToken.None), null) ?? [];

    public string? DeployPath(string siteName, bool frontend) =>
        Call(() => _client.GetAsync<PathBody>($"api/sites/{Escape(siteName)}/deploy-path?frontend={(frontend ? "true" : "false")}", CancellationToken.None), null)?.Path;

    public void SetDeployPath(string siteName, bool frontend, string path) =>
        Sync(() => _client.PutAsync($"api/sites/{Escape(siteName)}/deploy-path", new { frontend, path }, CancellationToken.None));

    public long SiteId(string siteName)
    {
        try
        {
            return Sync(() => _client.GetAsync<SiteIdBody>($"api/sites/{Escape(siteName)}/id", CancellationToken.None)).Id;
        }
        catch (RemoteException ex)
        {
            _log.Write("Error", "Remote", ex.Message);
            return 0;
        }
    }

    public IReadOnlyList<DeployTarget> Targets(long siteId)
    {
        try
        {
            var rows = Sync(() => _client.GetAsync<TargetRow[]>($"api/sites/{siteId.ToString(CultureInfo.InvariantCulture)}/targets", CancellationToken.None));
            return rows.Select(row => new DeployTarget(row.Name ?? "", row.Path, row.Restart, row.Sort, row.Id, row.VersionRule)).ToArray();
        }
        catch (RemoteException ex)
        {
            _log.Write("Error", "Remote", ex.Message);
            return [];
        }
    }

    public TargetSave SaveTarget(long siteId, DeployTarget target)
    {
        var body = new { name = target.Name, path = target.Path, restart = target.Restart, sort = target.Sort, versionRule = target.VersionRule };
        try
        {
            if (target.Id > 0)
            {
                Sync(() => _client.PutAsync($"api/targets/{target.Id.ToString(CultureInfo.InvariantCulture)}", body, CancellationToken.None));
                return new TargetSave(target.Id, null);
            }

            var created = Sync(() => _client.PostAsync<SiteIdBody>($"api/sites/{siteId.ToString(CultureInfo.InvariantCulture)}/targets", body, CancellationToken.None));
            return new TargetSave(created.Id, null);
        }
        catch (RemoteException ex)
        {
            return new TargetSave(0, ex.Message);
        }
    }

    public string? ReorderTargets(IReadOnlyList<TargetOrder> items)
    {
        try
        {
            Sync(() => _client.PutAsync("api/targets/sort", items.Select(item => new { id = item.Id, sort = item.Sort }), CancellationToken.None));
            return null;
        }
        catch (RemoteException ex)
        {
            return ex.Message;
        }
    }

    public bool DeleteTarget(long id)
    {
        Sync(() => _client.DeleteAsync($"api/targets/{id.ToString(CultureInfo.InvariantCulture)}", CancellationToken.None));
        return true;
    }

    public IReadOnlyList<DeployItem> DeployPaths()
    {
        var body = Call(() => _client.GetAsync<PathsBody>("api/deploy-paths?full=true", CancellationToken.None), null);
        if (body is null)
        {
            return [];
        }

        if (body.Sites is not null)
        {
            return body.Sites
                .Where(group => !string.Equals(group.Change, "deleted", StringComparison.Ordinal))
                .SelectMany(group => (group.Paths ?? []).Select(row => new DeployItem(row.Id, group.SiteId, group.Site ?? "", row.Name ?? "", row.Path, row.Restart, row.Sort, row.VersionRule)))
                .ToArray();
        }

        return body.Items?.Select(row => new DeployItem(row.Id, row.SiteId, row.Site ?? "", row.Name ?? "", row.Path, row.Restart, row.Sort, row.VersionRule)).ToArray() ?? [];
    }

    public async Task<IReadOnlyList<string>> DeployAsync(DeployCall call, CancellationToken cancellationToken = default)
    {
        var lines = new List<string>();
        void Emit(string line, bool replace)
        {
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

        void Say(string text, bool replace = false) => Emit(DeployText.At(DateTimeOffset.Now, text), replace);

        var target = string.IsNullOrWhiteSpace(call.Target) ? call.StopSite ? "backend" : "frontend" : call.Target;
        var self = call.StopSite && await IsCurrentSiteAsync(call.SiteName, cancellationToken).ConfigureAwait(false);
        var started = DateTimeOffset.Now;
        string? deploymentId = null;
        var startedDeploy = false;
        try
        {
            string? uploadId = null;
            string? archive = null;
            object[]? files = null;
            var warnDll = call.WarnDll;
            if (call.Files is { Count: > 0 } staged)
            {
                if (call.WarnDll
                    && staged.Any(file => file.RelativePath.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
                    && call.ConfirmDll?.Invoke() != true)
                {
                    Say("已取消。包含 dll，这个部署项不重启站点。");
                    return lines;
                }

                deploymentId = await BeginBatchAsync(cancellationToken).ConfigureAwait(false);
                var ids = await UploadBatchAsync(
                    staged.Select(file => (file.SourcePath, file.RelativePath)).ToArray(),
                    deploymentId,
                    Say,
                    cancellationToken).ConfigureAwait(false);
                files = staged.Select((file, index) => (object)new { uploadId = ids[index], path = file.RelativePath }).ToArray();
                warnDll = false;
            }
            else if (ArchiveUrls.IsRemote(call.ArchivePath))
            {
                archive = call.ArchivePath;
            }
            else if (File.Exists(call.ArchivePath))
            {
                if (call.WarnDll)
                {
                    if (HasDll(call.ArchivePath) && call.ConfirmDll?.Invoke() != true)
                    {
                        Say("已取消。压缩包含有 dll，目标是 Frontend。");
                        return lines;
                    }

                    warnDll = false;
                }

                deploymentId = await BeginBatchAsync(cancellationToken).ConfigureAwait(false);
                var ids = await UploadBatchAsync(
                    [(call.ArchivePath, Path.GetFileName(call.ArchivePath))],
                    deploymentId,
                    Say,
                    cancellationToken).ConfigureAwait(false);
                uploadId = ids[0];
            }
            else
            {
                Say($"找不到压缩包：{call.ArchivePath}");
                return lines;
            }

            startedDeploy = true;
            using var response = await _client.StreamAsync(
                $"api/sites/{Escape(call.SiteName)}/deploy",
                new
                {
                    archive,
                    uploadId,
                    target,
                    warnDll,
                    destination = target == "path" ? call.Destination : null,
                    files,
                    deploymentId,
                },
                cancellationToken).ConfigureAwait(false);
            await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
            using var reader = new StreamReader(stream);
            while (await reader.ReadLineAsync(cancellationToken).ConfigureAwait(false) is { } text)
            {
                if (string.IsNullOrWhiteSpace(text))
                {
                    continue;
                }

                var item = JsonSerializer.Deserialize<DeployEvent>(text, OpsWebClient.Json);
                if (item is not null)
                {
                    Emit(item.Line, item.Replace);
                }
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (self && startedDeploy && IsDropped(ex))
        {
            _log.WriteException(ex);
            if (lines.Any(line => line.Contains("部署耗时：", StringComparison.Ordinal)))
            {
                return lines;
            }

            Say("连接已中断。本站点正在重启，正在等待部署结果。");
            var recovered = await RecoverAsync(call.SiteName, deploymentId, started, cancellationToken).ConfigureAwait(false);
            if (recovered is null)
            {
                Say(ex is RemoteException ? ex.Message : "部署没有完成：" + ex.Message);
            }
            else
            {
                lines.Clear();
                foreach (var line in recovered)
                {
                    Emit(line, false);
                }
            }
        }
        catch (Exception ex) when (ex is RemoteException or IOException or HttpRequestException or JsonException or InvalidDataException or UnauthorizedAccessException)
        {
            _log.WriteException(ex);
            Say(ex is RemoteException ? ex.Message : "部署没有完成：" + ex.Message);
        }

        return lines;
    }

    private async Task<string> BeginBatchAsync(CancellationToken cancellationToken)
    {
        var created = await _client.PostAsync<JsonElement>("api/uploads/batch", new { }, cancellationToken).ConfigureAwait(false);
        return created.GetProperty("id").GetString() ?? throw new InvalidDataException("没有拿到上传批次。");
    }

    private const int UploadSlots = 4;

    private async Task<string[]> UploadBatchAsync(
        (string Source, string Relative)[] files,
        string batchId,
        Action<string, bool> say,
        CancellationToken cancellationToken)
    {
        var slots = new UploadSlot[files.Length];
        long total = 0;
        for (var index = 0; index < files.Length; index++)
        {
            var (source, relative) = files[index];
            var info = new FileInfo(source);
            var ticket = await _client.PostAsync<UploadTicket>(
                "api/uploads",
                new { fileName = info.Name, size = info.Length, batchId, path = relative },
                cancellationToken).ConfigureAwait(false);
            slots[index] = new UploadSlot(source, ticket.Id, info.Length, ticket.ChunkBytes, ticket.Chunks);
            total += info.Length;
        }

        say($"正在上传 {MemoryText.Format(total)}。", false);
        say(UploadedPercent(0), false);
        await SendChunksAsync(slots, total, say, cancellationToken).ConfigureAwait(false);
        foreach (var slot in slots)
        {
            await _client.PostAsync<JsonElement>($"api/uploads/{slot.TicketId}/complete", null, cancellationToken).ConfigureAwait(false);
        }

        say("上传完成，交给服务端部署。", false);
        return slots.Select(slot => slot.TicketId).ToArray();
    }

    private async Task SendChunksAsync(UploadSlot[] slots, long total, Action<string, bool> say, CancellationToken cancellationToken)
    {
        long uploaded = 0;
        var gate = new object();
        using var fail = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var pending = new List<Task>();
        while (true)
        {
            List<Task> wave;
            lock (gate)
            {
                while (pending.Count < UploadSlots)
                {
                    var slot = NextSlot(slots);
                    if (slot is null)
                    {
                        break;
                    }

                    var index = slot.Scheduled++;
                    slot.Inflight++;
                    pending.Add(SendChunkAsync(slot, index, fail.Token, gate, () =>
                    {
                        uploaded += ChunkLength(slot, index);
                        say(UploadedPercent(total == 0 ? 100 : uploaded * 100 / total), true);
                    }));
                }

                if (pending.Count == 0)
                {
                    return;
                }

                wave = pending.ToList();
            }

            var finished = await Task.WhenAny(wave).ConfigureAwait(false);
            lock (gate)
            {
                pending.Remove(finished);
            }

            try
            {
                await finished.ConfigureAwait(false);
            }
            catch
            {
                fail.Cancel();
                try
                {
                    await Task.WhenAll(pending).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                }
                catch (RemoteException)
                {
                }

                throw;
            }
        }
    }

    private async Task SendChunkAsync(UploadSlot slot, int index, CancellationToken cancellationToken, object gate, Action committed)
    {
        var count = ChunkLength(slot, index);
        var buffer = new byte[count];
        await using (var input = new FileStream(slot.Source, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, FileOptions.Asynchronous))
        {
            input.Seek((long)index * slot.ChunkBytes, SeekOrigin.Begin);
            await input.ReadExactlyAsync(buffer, cancellationToken).ConfigureAwait(false);
        }

        for (var attempt = 1; ; attempt++)
        {
            try
            {
                await _client.PutBytesAsync(
                    $"api/uploads/{slot.TicketId}/chunks/{index.ToString(CultureInfo.InvariantCulture)}",
                    buffer,
                    count,
                    cancellationToken).ConfigureAwait(false);
                lock (gate)
                {
                    slot.Inflight--;
                    slot.Done++;
                    committed();
                }

                return;
            }
            catch (RemoteException) when (attempt < UploadRetries && !cancellationToken.IsCancellationRequested)
            {
                await Task.Delay(TimeSpan.FromSeconds(attempt), cancellationToken).ConfigureAwait(false);
            }
        }
    }

    private static UploadSlot? NextSlot(UploadSlot[] slots)
    {
        UploadSlot? best = null;
        foreach (var slot in slots)
        {
            if (slot.Scheduled >= slot.Chunks)
            {
                continue;
            }

            if (best is null)
            {
                best = slot;
                continue;
            }

            var left = (long)slot.Done * best.Chunks;
            var right = (long)best.Done * slot.Chunks;
            if (left < right || (left == right && slot.Inflight < best.Inflight))
            {
                best = slot;
            }
        }

        return best;
    }

    private static int ChunkLength(UploadSlot slot, int index)
    {
        var offset = (long)index * slot.ChunkBytes;
        return (int)Math.Min(slot.ChunkBytes, slot.Size - offset);
    }

    private static string UploadedPercent(long percent) =>
        $"已上传 {percent.ToString(CultureInfo.InvariantCulture)}%";

    private sealed class UploadSlot
    {
        public UploadSlot(string source, string ticketId, long size, int chunkBytes, int chunks)
        {
            Source = source;
            TicketId = ticketId;
            Size = size;
            ChunkBytes = chunkBytes;
            Chunks = chunks;
        }

        public string Source { get; }

        public string TicketId { get; }

        public long Size { get; }

        public int ChunkBytes { get; }

        public int Chunks { get; }

        public int Scheduled { get; set; }

        public int Done { get; set; }

        public int Inflight { get; set; }
    }

    private bool HasDll(string path)
    {
        try
        {
            return ArchivePackage.Open(path).HasDll;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or NotSupportedException)
        {
            _log.WriteException(ex);
            return false;
        }
    }

    private SiteChange Change(string siteName, string action)
    {
        try
        {
            var body = Sync(() => _client.PostAsync<ChangeBody>($"api/sites/{Escape(siteName)}/{action}", null, CancellationToken.None));
            return new SiteChange(body.Ok, body.Lines ?? []);
        }
        catch (RemoteException ex)
        {
            return new SiteChange(false, [ex.Message]);
        }
    }

    private T? Call<T>(Func<Task<T>> work, T? fallback)
        where T : class
    {
        try
        {
            return Sync(work);
        }
        catch (RemoteException ex)
        {
            _log.Write("Error", "Remote", ex.Message);
            return fallback;
        }
    }

    // 接口是同步的。放到线程池上等，避免在界面线程的同步上下文里死锁。
    private static T Sync<T>(Func<Task<T>> work) => Task.Run(work).GetAwaiter().GetResult();

    private static void Sync(Func<Task> work) => Task.Run(work).GetAwaiter().GetResult();

    private static string Escape(string value) => Uri.EscapeDataString(value);

    private async Task<bool> IsCurrentSiteAsync(string siteName, CancellationToken cancellationToken)
    {
        string? name;
        lock (_selfGate)
        {
            if (_selfKnown)
            {
                return SameSite(_selfName, siteName);
            }

            name = null;
        }

        try
        {
            var body = await _client.GetAsync<SelfBody>("api/self", cancellationToken).ConfigureAwait(false);
            name = body.Name;
        }
        catch (RemoteException ex)
        {
            _log.Write("Warning", "Deploy", ex.Message);
        }

        lock (_selfGate)
        {
            _selfName = name;
            _selfKnown = true;
            return SameSite(_selfName, siteName);
        }
    }

    private async Task<IReadOnlyList<string>?> RecoverAsync(string siteName, string? deploymentId, DateTimeOffset started, CancellationToken cancellationToken)
    {
        var deadline = DateTimeOffset.UtcNow + RecoverWait;
        while (DateTimeOffset.UtcNow < deadline)
        {
            cancellationToken.ThrowIfCancellationRequested();
            await Task.Delay(TimeSpan.FromSeconds(2), cancellationToken).ConfigureAwait(false);
            try
            {
                var text = await ReadOutcomeAsync(siteName, deploymentId, started, cancellationToken).ConfigureAwait(false);
                if (!string.IsNullOrWhiteSpace(text))
                {
                    return text.Replace("\r", "", StringComparison.Ordinal).Split('\n');
                }
            }
            catch (RemoteException ex)
            {
                _log.Write("Information", "Deploy", ex.Message);
            }
        }

        return null;
    }

    private async Task<string?> ReadOutcomeAsync(string siteName, string? deploymentId, DateTimeOffset started, CancellationToken cancellationToken)
    {
        if (long.TryParse(deploymentId, NumberStyles.None, CultureInfo.InvariantCulture, out var id) && id > 0)
        {
            return await _client.GetTextIfPresentAsync($"api/deployments/{id.ToString(CultureInfo.InvariantCulture)}/log", cancellationToken).ConfigureAwait(false);
        }

        var page = await _client.GetAsync<DeploymentList>("api/deployments?take=20", cancellationToken).ConfigureAwait(false);
        var match = page.Items?.FirstOrDefault(item =>
            item.SiteName is not null
            && item.SiteName.Equals(siteName, StringComparison.OrdinalIgnoreCase)
            && item.CreatedAt >= started.AddSeconds(-2));
        if (match?.Id is null)
        {
            return null;
        }

        return await _client.GetTextIfPresentAsync($"api/deployments/{match.Id}/log", cancellationToken).ConfigureAwait(false);
    }

    private static bool SameSite(string? self, string site) =>
        !string.IsNullOrWhiteSpace(self) && self.Equals(site, StringComparison.OrdinalIgnoreCase);

    private static bool IsDropped(Exception ex) =>
        ex is IOException or HttpRequestException
        || (ex is RemoteException && ex.InnerException is IOException or HttpRequestException);

    private sealed record SiteBody(string? Site);

    private sealed record SelfBody(string? Name);

    private sealed record DeploymentList(DeploymentItem[]? Items);

    private sealed record DeploymentItem(string? Id, string? SiteName, DateTimeOffset CreatedAt);

    private sealed record PathBody(string? Path);

    private sealed record LinesBody(string[]? Lines);

    private sealed record ChangeBody(bool Ok, string[]? Lines);

    private sealed record SiteIdBody(long Id);

    private sealed record PathsBody(PathGroup[]? Sites, PathItem[]? Items);

    private sealed record PathGroup(long SiteId, string? Site, string? Change, PathEntry[]? Paths);

    private sealed record PathEntry(long Id, string? Name, string? Path, bool Restart, int Sort, string? VersionRule = null);

    private sealed record PathItem(long Id, long SiteId, string? Site, string? Name, string? Path, bool Restart, int Sort, string? VersionRule = null);

    private sealed record TargetRow(long Id, string? Name, string? Path, bool Restart, int Sort, string? VersionRule = null);
}
