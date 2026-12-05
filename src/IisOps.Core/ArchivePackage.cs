using SharpCompress.Archives;

namespace IisOps.Core;

public sealed class ArchivePackage
{
    private readonly string _path;
    private readonly string? _wrapper;

    private ArchivePackage(string path, IReadOnlyList<string> files, string? wrapper, bool hasDll)
    {
        _path = path;
        _wrapper = wrapper;
        Files = files;
        HasDll = hasDll;
    }

    public IReadOnlyList<string> Files { get; }

    public bool HasDll { get; }

    public IReadOnlyList<string> Skipped { get; private set; } = [];

    public bool HasWrapper => _wrapper is not null;

    public static ArchivePackage Open(string path)
    {
        using var archive = OpenAt(path);
        var keys = new List<string>();
        foreach (var entry in archive.Entries)
        {
            if (entry.IsDirectory || string.IsNullOrWhiteSpace(entry.Key))
            {
                continue;
            }

            keys.Add(entry.Key.Replace('\\', '/').TrimStart('/'));
        }

        var wrapper = Wrapper(keys);
        var files = keys.Select(key => wrapper is null ? key : key[(wrapper.Length + 1)..]).ToArray();
        if (files.Any(file => !IsSafe(file)))
        {
            throw new InvalidDataException("压缩包里有逃出目标目录的路径。");
        }

        return new ArchivePackage(path, files, wrapper, files.Any(file => file.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)));
    }

    public IReadOnlyList<string> ExtractTo(string destination, CancellationToken cancellationToken = default)
    {
        Directory.CreateDirectory(destination);
        var written = new List<string>();
        var skipped = new List<string>();
        using var archive = OpenAt(_path);
        foreach (var entry in archive.Entries)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (entry.IsDirectory || string.IsNullOrWhiteSpace(entry.Key))
            {
                continue;
            }

            var key = entry.Key.Replace('\\', '/').TrimStart('/');
            if (_wrapper is not null)
            {
                if (!key.StartsWith(_wrapper + "/", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                key = key[(_wrapper.Length + 1)..];
            }

            if (!IsSafe(key))
            {
                throw new InvalidDataException("压缩包里有逃出目标目录的路径。");
            }

            if (DeployFiles.IsPreservedConfig(key))
            {
                skipped.Add(key);
                continue;
            }

            var target = Path.GetFullPath(Path.Combine(destination, key.Replace('/', Path.DirectorySeparatorChar)));
            var root = Path.GetFullPath(destination).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            if (!target.StartsWith(root, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException("压缩包里有逃出目标目录的路径。");
            }

            var folder = Path.GetDirectoryName(target);
            if (!string.IsNullOrEmpty(folder))
            {
                Directory.CreateDirectory(folder);
            }

            using var input = entry.OpenEntryStream();
            using var output = new FileStream(target, FileMode.Create, FileAccess.Write, FileShare.None);
            input.CopyTo(output);
            written.Add(key);
        }

        Skipped = skipped;
        return written;
    }

    private static IArchive OpenAt(string path) => ArchiveFactory.OpenArchive(path);

    private static string? Wrapper(IReadOnlyList<string> keys)
    {
        if (keys.Count == 0 || keys.Any(key => !key.Contains('/')))
        {
            return null;
        }

        var top = keys[0].Split('/')[0];
        return keys.All(key => key.StartsWith(top + "/", StringComparison.OrdinalIgnoreCase)) ? top : null;
    }

    private static bool IsSafe(string relative)
    {
        if (relative.Length == 0 || Path.IsPathRooted(relative) || relative.Contains(':', StringComparison.Ordinal))
        {
            return false;
        }

        return relative.Split('/', '\\').All(part => part.Length > 0 && part != "." && part != "..");
    }
}
