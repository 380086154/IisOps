using System.IO.Compression;
using IisOps.Core;

namespace IisOps.Web;

public static class PackageFiles
{
    public static string State(string? archive)
    {
        if (string.IsNullOrWhiteSpace(archive))
        {
            return "cleaned";
        }

        if (ArchiveUrls.IsRemote(archive))
        {
            return "remote";
        }

        return Files(archive).Count > 0 ? "ready" : "cleaned";
    }

    public static DateTimeOffset? RetainUntil(string? archive, TimeSpan retention)
    {
        if (State(archive) != "ready" || string.IsNullOrWhiteSpace(archive))
        {
            return null;
        }

        var stamp = Directory.Exists(archive)
            ? Directory.GetLastWriteTimeUtc(archive)
            : File.GetLastWriteTimeUtc(archive);
        return new DateTimeOffset(DateTime.SpecifyKind(stamp, DateTimeKind.Utc)).Add(retention);
    }

    public static IResult Download(DeploymentRow row)
    {
        var state = State(row.Archive);
        if (state != "ready")
        {
            var code = state == "remote" ? "package.remote" : "package.cleaned";
            return Results.Json(new { code, message = Copy.Zh(code) }, statusCode: StatusCodes.Status404NotFound);
        }

        var files = Files(row.Archive);
        if (files.Count == 1 && DownloadNames.IsArchiveName(files[0].Relative))
        {
            return Results.File(files[0].Full, "application/octet-stream", Path.GetFileName(files[0].Relative));
        }

        if (files.Count == 1)
        {
            var file = files[0];
            var download = DownloadNames.Single(row.SiteName, file.Relative);
            return Results.Stream(async output => await WriteZipAsync(output, [(Path.GetFileName(file.Relative), file.Full)]), "application/zip", download);
        }

        var bundle = DownloadNames.Bundle(row.SiteName, row.Target, row.CreatedAt);
        return Results.Stream(async output => await WriteZipAsync(output, files), "application/zip", bundle);
    }

    private static async Task WriteZipAsync(Stream output, IReadOnlyList<(string Relative, string Full)> files)
    {
        // 直接往 HTTP 响应这种不可定位流上写 ZipArchive，本地文件头会走 data descriptor。
        // 资源管理器会把这种 zip 当成损坏。先写到可定位的临时文件，再整段拷出去。
        var temp = Path.Combine(Path.GetTempPath(), "iisops-" + Guid.NewGuid().ToString("N") + ".zip");
        FileStream? file = null;
        try
        {
            file = new FileStream(temp, FileMode.Create, FileAccess.ReadWrite, FileShare.None, 64 * 1024, FileOptions.Asynchronous | FileOptions.DeleteOnClose);
            using (var zip = new ZipArchive(file, ZipArchiveMode.Create, leaveOpen: true))
            {
                foreach (var (relative, full) in files)
                {
                    var entry = zip.CreateEntry(relative.Replace('\\', '/'), CompressionLevel.Fastest);
                    await using var source = File.OpenRead(full);
                    await using var target = entry.Open();
                    await source.CopyToAsync(target).ConfigureAwait(false);
                }
            }

            file.Position = 0;
            await file.CopyToAsync(output).ConfigureAwait(false);
        }
        finally
        {
            if (file is not null)
            {
                await file.DisposeAsync().ConfigureAwait(false);
            }
        }
    }

    private static List<(string Relative, string Full)> Files(string archive)
    {
        if (File.Exists(archive))
        {
            return [(Path.GetFileName(archive), archive)];
        }

        if (!Directory.Exists(archive))
        {
            return [];
        }

        var root = Path.GetFullPath(archive) + Path.DirectorySeparatorChar;
        var list = new List<(string Relative, string Full)>();
        foreach (var file in Directory.EnumerateFiles(archive, "*", SearchOption.AllDirectories))
        {
            var full = Path.GetFullPath(file);
            if (!full.StartsWith(root, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var relative = full[root.Length..].Replace('\\', '/');
            if (relative.Equals("upload.json", StringComparison.OrdinalIgnoreCase) || relative.StartsWith("chunks/", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            list.Add((relative, full));
        }

        return list;
    }
}
