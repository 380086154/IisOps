using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using IisOps.Core;

namespace IisOps.Web;

/// <summary>
/// 切片上传。一次部署共用一个雪花编号目录：文件直接落在该目录下，upload.json 记录这一批的全部文件。
/// StorageUrl 也可以是局域网共享路径，只要 IisOps.Service 能读到同一个位置。
/// </summary>
public sealed partial class UploadStore
{
    private const string MetaFile = "upload.json";
    private const string ChunkRoot = "chunks";
    private readonly FileLog _log;
    private readonly Lock _gate = new();

    public UploadStore(string root, int chunkBytes, long maxBytes, TimeSpan retention, FileLog log)
    {
        Root = Path.GetFullPath(root);
        ChunkBytes = Math.Clamp(chunkBytes, 64 * 1024, 64 * 1024 * 1024);
        MaxBytes = maxBytes > 0 ? maxBytes : 4L * 1024 * 1024 * 1024;
        Retention = retention > TimeSpan.Zero ? retention : TimeSpan.FromDays(3);
        _log = log;
    }

    public string Root { get; }

    public int ChunkBytes { get; }

    public long MaxBytes { get; }

    public TimeSpan Retention { get; }

    public long NewBatch() => Snowflake.Next();

    public UploadTicket Create(string? fileName, long size, string actor, string? batchId, string? relative, out string? error)
    {
        error = null;
        var name = SafeName(fileName);
        if (name is null)
        {
            error = "文件名无效。";
            return new UploadTicket("", ChunkBytes, 0);
        }

        if (size <= 0 || size > MaxBytes)
        {
            error = $"文件大小需要在 1 字节到 {MemoryText.Format(MaxBytes)} 之间。";
            return new UploadTicket("", ChunkBytes, 0);
        }

        var path = DeployFiles.SafeRelative(relative) ?? name;
        if (Reserved(path))
        {
            error = "文件名无效。";
            return new UploadTicket("", ChunkBytes, 0);
        }

        if (!long.TryParse(batchId, NumberStyles.None, CultureInfo.InvariantCulture, out var batch) || batch <= 0)
        {
            batch = NewBatch();
        }

        var batchFolder = Path.Combine(Root, batch.ToString(CultureInfo.InvariantCulture));
        if (PlacedPath(batchFolder, path) is null)
        {
            error = "文件名无效。";
            return new UploadTicket("", ChunkBytes, 0);
        }

        string id;
        var chunks = (int)((size + ChunkBytes - 1) / ChunkBytes);
        lock (_gate)
        {
            Directory.CreateDirectory(batchFolder);
            var meta = ReadMeta(batchFolder, out error);
            if (meta is null)
            {
                return new UploadTicket("", ChunkBytes, 0);
            }

            var index = NextIndex(meta);
            id = $"{batch.ToString(CultureInfo.InvariantCulture)}-{index.ToString("D4", CultureInfo.InvariantCulture)}";
            meta.Files.Add(new UploadMeta
            {
                Id = id,
                FileName = name,
                Relative = path,
                Size = size,
                ChunkBytes = ChunkBytes,
                Chunks = chunks,
                Actor = actor,
                CreatedAt = DateTimeOffset.Now,
            });
            Save(batchFolder, meta);
            Directory.CreateDirectory(PartFolder(batchFolder, index));
        }

        _log.Write("Information", "Upload", $"开始 {id} {path} 大小={size.ToString(CultureInfo.InvariantCulture)} 切片={chunks.ToString(CultureInfo.InvariantCulture)} 操作人={actor}");
        return new UploadTicket(id, ChunkBytes, chunks);
    }

    public async Task<string?> WriteChunkAsync(string id, int index, Stream body, CancellationToken cancellationToken)
    {
        string target;
        long expected;
        lock (_gate)
        {
            if (Find(id) is not { } found)
            {
                return "没有这次上传。";
            }

            if (found.Meta.Completed)
            {
                return "这次上传已经合并。";
            }

            if (index < 0 || index >= found.Meta.Chunks)
            {
                return "切片序号超出范围。";
            }

            expected = index == found.Meta.Chunks - 1 ? found.Meta.Size - (long)found.Meta.ChunkBytes * index : found.Meta.ChunkBytes;
            Directory.CreateDirectory(found.PartFolder);
            target = Path.Combine(found.PartFolder, index.ToString("D6", CultureInfo.InvariantCulture) + ".part");
        }

        var temp = target + "." + Guid.NewGuid().ToString("N")[..8] + ".tmp";
        long written = 0;
        await using (var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, useAsync: true))
        {
            var buffer = new byte[81920];
            while (true)
            {
                var read = await body.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
                if (read == 0)
                {
                    break;
                }

                written += read;
                if (written > expected)
                {
                    break;
                }

                await output.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
            }
        }

        if (written != expected)
        {
            File.Delete(temp);
            return $"切片 {index.ToString(CultureInfo.InvariantCulture)} 大小不对，需要 {expected.ToString(CultureInfo.InvariantCulture)} 字节。";
        }

        File.Move(temp, target, overwrite: true);
        return null;
    }

    public string? Complete(string id, out string? error)
    {
        error = null;
        string batch;
        string partFolder;
        string final;
        UploadMeta meta;
        lock (_gate)
        {
            if (Find(id) is not { } found)
            {
                error = "没有这次上传。";
                return null;
            }

            if (found.Meta.Completed)
            {
                return PlacedPath(found.Batch, found.Meta.Relative);
            }

            if (PlacedPath(found.Batch, found.Meta.Relative) is not { } placed)
            {
                error = "文件名无效。";
                return null;
            }

            batch = found.Batch;
            partFolder = found.PartFolder;
            final = placed;
            meta = found.Meta;
        }

        var parts = Enumerable.Range(0, meta.Chunks)
            .Select(index => Path.Combine(partFolder, index.ToString("D6", CultureInfo.InvariantCulture) + ".part"))
            .ToArray();
        var missing = parts.Select((path, index) => (path, index)).Where(item => !File.Exists(item.path)).Select(item => item.index).ToArray();
        if (missing.Length > 0)
        {
            error = $"还缺 {missing.Length.ToString(CultureInfo.InvariantCulture)} 个切片，第一个是 {missing[0].ToString(CultureInfo.InvariantCulture)}。";
            return null;
        }

        var parent = Path.GetDirectoryName(final);
        if (!string.IsNullOrEmpty(parent))
        {
            Directory.CreateDirectory(parent);
        }

        using (var output = new FileStream(final, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            foreach (var part in parts)
            {
                using var input = new FileStream(part, FileMode.Open, FileAccess.Read, FileShare.Read);
                input.CopyTo(output);
            }
        }

        if (new FileInfo(final).Length != meta.Size)
        {
            File.Delete(final);
            error = "合并后的大小和声明的大小不一致。";
            return null;
        }

        lock (_gate)
        {
            if (Directory.Exists(partFolder))
            {
                Directory.Delete(partFolder, recursive: true);
            }

            var chunks = Path.Combine(batch, ChunkRoot);
            if (Directory.Exists(chunks) && !Directory.EnumerateFileSystemEntries(chunks).Any())
            {
                Directory.Delete(chunks);
            }

            var stored = ReadMeta(batch, out var readError);
            if (stored is null)
            {
                error = readError;
                return null;
            }

            var entry = stored.Files.FirstOrDefault(item => item.Id == id);
            if (entry is null)
            {
                error = "没有这次上传。";
                return null;
            }

            entry.Completed = true;
            stored.Files.RemoveAll(item => item.Id != id && item.Completed && string.Equals(item.Relative, entry.Relative, StringComparison.OrdinalIgnoreCase));
            Save(batch, stored);
        }

        _log.Write("Information", "Upload", $"完成 {id} {meta.FileName}");
        return final;
    }

    public string? ArchivePath(string id)
    {
        lock (_gate)
        {
            if (Find(id) is not { } found || !found.Meta.Completed)
            {
                return null;
            }

            var path = PlacedPath(found.Batch, found.Meta.Relative);
            return path is not null && File.Exists(path) ? path : null;
        }
    }

    public void Sweep()
    {
        if (!Directory.Exists(Root))
        {
            return;
        }

        var cutoff = DateTime.UtcNow - Retention;
        foreach (var folder in Directory.EnumerateDirectories(Root))
        {
            var name = Path.GetFileName(folder);
            if (!BatchPattern().IsMatch(name) && !LegacyPattern().IsMatch(name))
            {
                continue;
            }

            try
            {
                if (Directory.GetLastWriteTimeUtc(folder) < cutoff)
                {
                    Directory.Delete(folder, recursive: true);
                    _log.Write("Information", "Upload", $"已清理 {name}");
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _log.WriteException(ex);
            }
        }
    }

    private Found? Find(string id)
    {
        var ticket = TicketPattern().Match(id);
        if (!ticket.Success || !int.TryParse(ticket.Groups[2].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var index))
        {
            return null;
        }

        var batch = Path.Combine(Root, ticket.Groups[1].Value);
        var meta = ReadMeta(batch, out _);
        var entry = meta?.Files.FirstOrDefault(item => item.Id == id);
        return entry is null ? null : new Found(batch, PartFolder(batch, index), entry);
    }

    private static UploadBatchMeta? ReadMeta(string batchFolder, out string? error)
    {
        error = null;
        var file = Path.Combine(batchFolder, MetaFile);
        if (!File.Exists(file))
        {
            return new UploadBatchMeta();
        }

        try
        {
            var meta = JsonSerializer.Deserialize<UploadBatchMeta>(File.ReadAllText(file));
            if (meta is null)
            {
                error = "上传记录无法读取。";
                return null;
            }

            meta.Files ??= [];
            return meta;
        }
        catch (JsonException)
        {
            error = "上传记录无法读取。";
            return null;
        }
    }

    private static void Save(string batchFolder, UploadBatchMeta meta) =>
        File.WriteAllText(Path.Combine(batchFolder, MetaFile), JsonSerializer.Serialize(meta));

    private static string PartFolder(string batchFolder, int index) =>
        Path.Combine(batchFolder, ChunkRoot, index.ToString("D4", CultureInfo.InvariantCulture));

    private static string? PlacedPath(string batchFolder, string? relative)
    {
        var safe = DeployFiles.SafeRelative(relative);
        if (safe is null || Reserved(safe))
        {
            return null;
        }

        var full = Path.GetFullPath(Path.Combine(batchFolder, safe.Replace('/', Path.DirectorySeparatorChar)));
        var root = Path.GetFullPath(batchFolder) + Path.DirectorySeparatorChar;
        return full.StartsWith(root, StringComparison.OrdinalIgnoreCase) ? full : null;
    }

    private static bool Reserved(string relative)
    {
        var first = relative.Split('/')[0];
        return first.Equals(MetaFile, StringComparison.OrdinalIgnoreCase) || first.Equals(ChunkRoot, StringComparison.OrdinalIgnoreCase);
    }

    private static string? SafeName(string? fileName)
    {
        var name = Path.GetFileName(fileName ?? "").Trim();
        foreach (var invalid in Path.GetInvalidFileNameChars())
        {
            name = name.Replace(invalid, '_');
        }

        if (name.Length == 0 || name.Equals(MetaFile, StringComparison.OrdinalIgnoreCase) || name.Equals(ChunkRoot, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        return name;
    }

    private static int NextIndex(UploadBatchMeta meta)
    {
        var max = 0;
        foreach (var file in meta.Files)
        {
            var dash = file.Id.LastIndexOf('-');
            if (dash >= 0 && int.TryParse(file.Id[(dash + 1)..], NumberStyles.None, CultureInfo.InvariantCulture, out var index))
            {
                max = Math.Max(max, index);
            }
        }

        return max + 1;
    }

    [GeneratedRegex("^[0-9]{1,19}$")]
    private static partial Regex BatchPattern();

    [GeneratedRegex("^[0-9]{14}-[0-9a-f]{12}$")]
    private static partial Regex LegacyPattern();

    [GeneratedRegex("^([0-9]{1,19})-([0-9]{4})$")]
    private static partial Regex TicketPattern();

    private sealed record Found(string Batch, string PartFolder, UploadMeta Meta);

    private sealed class UploadBatchMeta
    {
        public List<UploadMeta> Files { get; set; } = [];
    }

    private sealed class UploadMeta
    {
        public string Id { get; set; } = "";

        public string FileName { get; set; } = "";

        public string Relative { get; set; } = "";

        public long Size { get; set; }

        public int ChunkBytes { get; set; }

        public int Chunks { get; set; }

        public string Actor { get; set; } = "";

        public DateTimeOffset CreatedAt { get; set; }

        public bool Completed { get; set; }
    }
}

public sealed class UploadSweeper : BackgroundService
{
    private readonly UploadStore _store;

    public UploadSweeper(UploadStore store)
    {
        _store = store;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromHours(1));
        do
        {
            try
            {
                _store.Sweep();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false));
    }
}
