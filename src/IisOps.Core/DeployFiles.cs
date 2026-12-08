namespace IisOps.Core;

public sealed record DeployFile(string RelativePath, string SourcePath);

public static class DeployFiles
{
    public static bool IsArchive(string? path)
    {
        var extension = Path.GetExtension(path ?? "");
        return extension.Equals(".zip", StringComparison.OrdinalIgnoreCase)
            || extension.Equals(".7z", StringComparison.OrdinalIgnoreCase)
            || extension.Equals(".rar", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>只接受相对路径。拒绝盘符、绝对路径和 ..，避免覆盖到部署目录外面。</summary>
    public static string? SafeRelative(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return null;
        }

        var normalized = path.Replace('\\', '/').Trim().TrimStart('/');
        if (normalized.Contains(':'))
        {
            return null;
        }

        var parts = normalized.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0 || parts.Any(part => part is "." or ".."))
        {
            return null;
        }

        foreach (var part in parts)
        {
            if (part.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            {
                return null;
            }
        }

        return string.Join('/', parts);
    }

    /// <summary>
    /// 拖放或选择的文件夹保留文件夹名。相对路径跑出该文件夹（例如目录联接）时返回 null。
    /// </summary>
    public static string? InsideFolder(string? folderName, string? relativeInside)
    {
        var name = SafeRelative(folderName);
        if (name is null || name.Contains('/'))
        {
            return null;
        }

        var inner = SafeRelative(relativeInside);
        if (inner is null)
        {
            return null;
        }

        return name + "/" + inner;
    }

    /// <summary>
    /// 覆盖时保留环境配置，避免把别的机器上的配置写进站点。
    /// 只看文件名，不区分大小写：appsettings.json、appsettings.*.json、web.config、web.*.config、app.config。
    /// </summary>
    public static bool IsPreservedConfig(string? relative)
    {
        var name = Path.GetFileName((relative ?? "").Replace('\\', '/').Trim());
        if (name.Length == 0)
        {
            return false;
        }

        if (name.Equals("appsettings.json", StringComparison.OrdinalIgnoreCase)
            || name.Equals("web.config", StringComparison.OrdinalIgnoreCase)
            || name.Equals("app.config", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return (name.StartsWith("appsettings.", StringComparison.OrdinalIgnoreCase) && name.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
            || (name.StartsWith("web.", StringComparison.OrdinalIgnoreCase) && name.EndsWith(".config", StringComparison.OrdinalIgnoreCase));
    }
}

/// <summary>读一次上传目录里已经合并完成的文件。目录名是这次部署的雪花编号。</summary>
public static class UploadBatch
{
    public static IReadOnlyList<DeployFile> Read(string folder)
    {
        var files = new List<DeployFile>();
        if (!Directory.Exists(folder))
        {
            return files;
        }

        var manifest = Path.Combine(folder, "upload.json");
        if (File.Exists(manifest) && IsManifest(manifest))
        {
            ReadEntries(folder, manifest, files, nestedName: false);
            return files;
        }

        foreach (var item in Directory.EnumerateDirectories(folder))
        {
            var metaPath = Path.Combine(item, "upload.json");
            if (!File.Exists(metaPath) || IsManifest(metaPath))
            {
                continue;
            }

            ReadEntries(item, metaPath, files, nestedName: true);
        }

        return files;
    }

    /// <summary>从已合并文件往上找到这次上传的雪花目录。</summary>
    public static string? RootOf(string? sourcePath)
    {
        if (string.IsNullOrWhiteSpace(sourcePath))
        {
            return null;
        }

        var current = Directory.GetParent(sourcePath);
        while (current is not null)
        {
            var meta = Path.Combine(current.FullName, "upload.json");
            if (File.Exists(meta))
            {
                if (IsManifest(meta))
                {
                    return current.FullName;
                }

                if (current.Name.Length == 4 && current.Name.All(char.IsAsciiDigit) && current.Parent is not null)
                {
                    return current.Parent.FullName;
                }
            }

            current = current.Parent;
        }

        return null;
    }

    private static void ReadEntries(string directory, string metaPath, List<DeployFile> files, bool nestedName)
    {
        try
        {
            using var document = System.Text.Json.JsonDocument.Parse(File.ReadAllText(metaPath));
            var root = document.RootElement;
            if (root.TryGetProperty("Files", out var list) && list.ValueKind == System.Text.Json.JsonValueKind.Array)
            {
                foreach (var item in list.EnumerateArray())
                {
                    AddFile(directory, item, files, nestedName: false);
                }

                return;
            }

            AddFile(directory, root, files, nestedName);
        }
        catch (System.Text.Json.JsonException)
        {
        }
    }

    private static void AddFile(string directory, System.Text.Json.JsonElement root, List<DeployFile> files, bool nestedName)
    {
        var completed = root.TryGetProperty("Completed", out var flag) && flag.ValueKind == System.Text.Json.JsonValueKind.True;
        var name = root.TryGetProperty("FileName", out var fileName) ? fileName.GetString() : null;
        var relative = root.TryGetProperty("Relative", out var path) ? path.GetString() : name;
        if (!completed || string.IsNullOrWhiteSpace(name))
        {
            return;
        }

        var safe = DeployFiles.SafeRelative(relative) ?? name;
        var source = nestedName
            ? Path.Combine(directory, name)
            : Path.Combine(directory, safe.Replace('/', Path.DirectorySeparatorChar));
        if (!File.Exists(source))
        {
            return;
        }

        files.RemoveAll(item => string.Equals(item.RelativePath, safe, StringComparison.OrdinalIgnoreCase));
        files.Add(new DeployFile(safe, source));
    }

    private static bool IsManifest(string metaPath)
    {
        try
        {
            using var document = System.Text.Json.JsonDocument.Parse(File.ReadAllText(metaPath));
            return document.RootElement.TryGetProperty("Files", out var list) && list.ValueKind == System.Text.Json.JsonValueKind.Array;
        }
        catch (System.Text.Json.JsonException)
        {
            return false;
        }
    }
}
