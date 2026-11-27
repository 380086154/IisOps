using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;

namespace IisOps.Core;

public readonly record struct ShellEntry(
    string Name,
    bool Directory,
    string Mode = "",
    int Links = 1,
    string Owner = "",
    string Group = "",
    long Size = 0,
    DateTimeOffset Modified = default);

public sealed class ShellDirectory
{
    private readonly Dictionary<char, string> _byDrive = [];

    public ShellDirectory()
        : this(ResolveStart())
    {
    }

    public ShellDirectory(string start)
    {
        var full = Normalize(Path.GetFullPath(start));
        if (!Directory.Exists(full))
        {
            throw new DirectoryNotFoundException(full);
        }

        Current = full;
        Remember(full);
    }

    public string Current { get; private set; }

    public bool LastListedDirectory { get; private set; }

    public string Prompt => "iis " + Current + ">";

    public static bool ActivatesTarget(char currentDrive, char targetDrive, bool slashD) =>
        slashD || char.ToUpperInvariant(currentDrive) == char.ToUpperInvariant(targetDrive);

    public bool TryChange(bool slashD, string? raw, out string? printed, out string? error)
    {
        printed = null;
        error = null;
        if (string.IsNullOrWhiteSpace(raw))
        {
            if (slashD)
            {
                error = "目录名称无效。";
                return false;
            }

            printed = Current;
            return true;
        }

        if (TryDriveSpecifier(raw, out var specified))
        {
            if (!DriveReady(specified))
            {
                error = "系统找不到指定的驱动器。";
                return false;
            }

            var remembered = Remembered(specified);
            if (slashD)
            {
                Current = remembered;
                Remember(Current);
            }
            else
            {
                printed = remembered;
            }

            return true;
        }

        if (!TryExpand(raw, out var full, out error))
        {
            return false;
        }

        if (File.Exists(full) && !Directory.Exists(full))
        {
            error = "目录名称无效。";
            return false;
        }

        if (!Directory.Exists(full))
        {
            error = "系统找不到指定的路径。";
            return false;
        }

        full = Normalize(full);
        if (!TryDrive(full, out var target))
        {
            error = "不支持 UNC 路径。";
            return false;
        }

        if (!ActivatesTarget(DriveOf(Current), target, slashD))
        {
            _byDrive[target] = full;
            return true;
        }

        Current = full;
        _byDrive[target] = full;
        return true;
    }

    public bool TrySwitchDrive(char letter, out string? error)
    {
        letter = char.ToUpperInvariant(letter);
        if (!DriveReady(letter))
        {
            error = "系统找不到指定的驱动器。";
            return false;
        }

        error = null;
        Current = Remembered(letter);
        Remember(Current);
        return true;
    }

    public bool TryList(bool all, string? raw, out List<ShellEntry> entries, out string? error)
    {
        entries = [];
        error = null;
        LastListedDirectory = false;
        var target = Current;
        if (!string.IsNullOrWhiteSpace(raw))
        {
            if (!TryExpand(raw, out target, out error))
            {
                return false;
            }
        }

        if (File.Exists(target) && !Directory.Exists(target))
        {
            entries.Add(Describe(target, Path.GetFileName(target), false));
            return true;
        }

        if (!Directory.Exists(target))
        {
            error = "系统找不到指定的路径。";
            return false;
        }

        try
        {
            LastListedDirectory = true;
            foreach (var directory in Directory.EnumerateDirectories(target))
            {
                var name = Path.GetFileName(directory);
                if (!all && IsHidden(name, directory))
                {
                    continue;
                }

                entries.Add(Describe(directory, name, true));
            }

            foreach (var file in Directory.EnumerateFiles(target))
            {
                var name = Path.GetFileName(file);
                if (!all && IsHidden(name, file))
                {
                    continue;
                }

                entries.Add(Describe(file, name, false));
            }

            if (all)
            {
                entries.Add(Describe(target, ".", true));
                var parent = Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(target));
                entries.Add(Describe(string.IsNullOrEmpty(parent) ? target : parent, "..", true));
            }

            entries.Sort(static (left, right) => string.Compare(left.Name, right.Name, StringComparison.OrdinalIgnoreCase));
            return true;
        }
        catch (UnauthorizedAccessException)
        {
            error = "拒绝访问。";
            entries = [];
            LastListedDirectory = false;
            return false;
        }
        catch (IOException)
        {
            error = "系统找不到指定的路径。";
            entries = [];
            LastListedDirectory = false;
            return false;
        }
    }

    private static ShellEntry Describe(string path, string name, bool directory)
    {
        long size = 0;
        var modified = DateTimeOffset.MinValue;
        try
        {
            if (directory)
            {
                modified = Directory.GetLastWriteTime(path);
            }
            else
            {
                var info = new FileInfo(path);
                size = info.Exists ? info.Length : 0;
                modified = info.LastWriteTime;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }

        return new ShellEntry(name, directory, Mode(path, directory), Links(path, directory), Account(path, true), Account(path, false), size, modified);
    }

    private static string Mode(string path, bool directory)
    {
        var attributes = FileAttributes.Normal;
        try
        {
            attributes = File.GetAttributes(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
        }

        var kind = attributes.HasFlag(FileAttributes.ReparsePoint) ? 'l' : directory ? 'd' : '-';
        var writable = !attributes.HasFlag(FileAttributes.ReadOnly);
        var executable = directory || IsExecutable(path);
        var triad = "r" + (writable ? "w" : "-") + (executable ? "x" : "-");
        return kind + triad + triad + triad;
    }

    private static bool IsExecutable(string path)
    {
        var extension = Path.GetExtension(path);
        return extension.EqualsAnyIgnoreCase(".exe", ".bat", ".cmd", ".com", ".ps1");
    }

    private static int Links(string path, bool directory)
    {
        if (!directory)
        {
            return 1;
        }

        try
        {
            var count = 2;
            foreach (var _ in Directory.EnumerateDirectories(path))
            {
                count++;
            }

            return count;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return 1;
        }
    }

    private static string Account(string path, bool owner)
    {
        if (!OperatingSystem.IsWindows())
        {
            return "-";
        }

        return WindowsAccount(path, owner);
    }

    [SupportedOSPlatform("windows")]
    private static string WindowsAccount(string path, bool owner)
    {
        try
        {
            var security = new FileInfo(path).GetAccessControl(AccessControlSections.Owner | AccessControlSections.Group);
            var identity = owner ? security.GetOwner(typeof(NTAccount)) : security.GetGroup(typeof(NTAccount));
            return ShortName(identity?.Value);
        }
        catch (Exception)
        {
            return "-";
        }
    }

    private static string ShortName(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return "-";
        }

        var slash = value.LastIndexOf('\\');
        return slash >= 0 && slash < value.Length - 1 ? value[(slash + 1)..] : value;
    }

    private bool TryExpand(string raw, out string full, out string? error)
    {
        full = "";
        error = null;
        var text = Environment.ExpandEnvironmentVariables(raw.Trim());
        if (text.Length == 0)
        {
            error = "目录名称无效。";
            return false;
        }

        if (text[0] == '~' && (text.Length == 1 || text[1] is '\\' or '/'))
        {
            var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            text = home + text[1..];
        }

        try
        {
            if (text.StartsWith(@"\\", StringComparison.Ordinal))
            {
                error = "不支持 UNC 路径。";
                return false;
            }

            var combined = Path.IsPathRooted(text) ? text : Path.Combine(Current, text);
            full = Path.GetFullPath(combined);
            return true;
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            error = "目录名称无效。";
            return false;
        }
    }

    private string Remembered(char letter)
    {
        if (_byDrive.TryGetValue(letter, out var path) && Directory.Exists(path))
        {
            return path;
        }

        var root = letter + @":\";
        _byDrive[letter] = root;
        return root;
    }

    private void Remember(string path)
    {
        if (TryDrive(path, out var letter))
        {
            _byDrive[letter] = path;
        }
    }

    private static string ResolveStart()
    {
        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return Directory.Exists(profile) ? profile : Environment.CurrentDirectory;
    }

    private static bool TryDriveSpecifier(string raw, out char letter)
    {
        var text = raw.Trim();
        if (text.Length == 2 && char.IsLetter(text[0]) && text[1] == ':')
        {
            letter = char.ToUpperInvariant(text[0]);
            return true;
        }

        letter = '\0';
        return false;
    }

    private static bool TryDrive(string path, out char letter)
    {
        var root = Path.GetPathRoot(path);
        if (!string.IsNullOrEmpty(root) && root.Length >= 2 && char.IsLetter(root[0]) && root[1] == ':')
        {
            letter = char.ToUpperInvariant(root[0]);
            return true;
        }

        letter = '\0';
        return false;
    }

    private static char DriveOf(string path) => TryDrive(path, out var letter) ? letter : '\0';

    private static bool DriveReady(char letter)
    {
        try
        {
            foreach (var drive in DriveInfo.GetDrives())
            {
                if (drive.Name.StartsWith(letter + ":", StringComparison.OrdinalIgnoreCase) && drive.IsReady)
                {
                    return true;
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return Directory.Exists(letter + @":\");
        }

        return false;
    }

    private static bool IsHidden(string name, string path)
    {
        if (name.StartsWith('.'))
        {
            return true;
        }

        try
        {
            return File.GetAttributes(path).HasFlag(FileAttributes.Hidden);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return false;
        }
    }

    private static string Normalize(string path)
    {
        var root = Path.GetPathRoot(path);
        if (root is not null && string.Equals(path.TrimEnd('\\', '/'), root.TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase))
        {
            return root;
        }

        return path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
    }
}
