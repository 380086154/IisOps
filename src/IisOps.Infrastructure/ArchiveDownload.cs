using System.Globalization;
using IisOps.Core;

namespace IisOps.Infrastructure;

public readonly record struct DownloadResult(string FirstPath, int Parts);

public static class ArchiveDownload
{
    private const long MaxBytes = 2L * 1024 * 1024 * 1024;
    private const int MaxParts = 200;

    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromMinutes(20) };

    public static async Task<DownloadResult> SaveAsync(string url, Action<string>? live, CancellationToken cancellationToken)
    {
        if (!ArchiveUrls.IsRemote(url))
        {
            throw new IOException("地址不是 http 或 https。");
        }

        var directory = Path.Combine(Path.GetTempPath(), "IisOps", "downloads", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        if (!ArchiveUrls.TryPart(url, 1, out _))
        {
            live?.Invoke("正在下载压缩包。");
            return new DownloadResult(await SaveOne(url, directory, cancellationToken).ConfigureAwait(false), 1);
        }

        string? first = null;
        var parts = 0;
        for (var number = 1; number <= MaxParts; number++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!ArchiveUrls.TryPart(url, number, out var part))
            {
                break;
            }

            live?.Invoke(string.Create(CultureInfo.InvariantCulture, $"正在下载第 {number} 卷。"));
            var saved = await TrySave(part, directory, cancellationToken).ConfigureAwait(false);
            if (saved is null)
            {
                if (number == 1)
                {
                    throw new IOException("第一卷没有下载到。");
                }

                break;
            }

            first ??= saved;
            parts = number;
        }

        if (first is null)
        {
            throw new IOException("第一卷没有下载到。");
        }

        live?.Invoke(string.Create(CultureInfo.InvariantCulture, $"已下载 {parts} 卷。"));
        return new DownloadResult(first, parts);
    }

    private static async Task<string?> TrySave(string url, string directory, CancellationToken cancellationToken)
    {
        using var response = await Http.GetAsync(new Uri(url), HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            return null;
        }

        if (response.Content.Headers.ContentLength is > MaxBytes)
        {
            throw new IOException("压缩包超过 2 GB。");
        }

        var path = Path.Combine(directory, FileName(url));
        await using var input = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        await using var output = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None);
        var buffer = new byte[81920];
        long total = 0;
        while (true)
        {
            var read = await input.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
            if (read == 0)
            {
                break;
            }

            total += read;
            if (total > MaxBytes)
            {
                throw new IOException("压缩包超过 2 GB。");
            }

            await output.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
        }

        return path;
    }

    private static async Task<string> SaveOne(string url, string directory, CancellationToken cancellationToken) =>
        await TrySave(url, directory, cancellationToken).ConfigureAwait(false) ?? throw new IOException("下载没有完成。");

    private static string FileName(string url)
    {
        var path = new Uri(url).AbsolutePath;
        var name = Uri.UnescapeDataString(path[(path.LastIndexOf('/') + 1)..]);
        foreach (var invalid in Path.GetInvalidFileNameChars())
        {
            name = name.Replace(invalid, '_');
        }

        if (string.IsNullOrWhiteSpace(name))
        {
            throw new IOException("地址里没有文件名。");
        }

        return name;
    }
}
