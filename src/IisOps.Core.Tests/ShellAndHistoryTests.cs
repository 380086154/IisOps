using IisOps.Core;
using Xunit;

namespace IisOps.Core.Tests;

public class CommandHistoryTests
{
    [Fact]
    public void RemembersAcrossANewInstanceAndReplaysByNumber()
    {
        var path = Path.Combine(Path.GetTempPath(), "iis-history-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            var history = new CommandHistory(path);
            history.Append("docker ps");
            history.Append("ls -a");

            var loaded = new CommandHistory(path);
            Assert.Equal(["docker ps", "ls -a"], loaded.Entries);
            Assert.True(loaded.TryExpand("!2", out var expanded, out var error));
            Assert.Null(error);
            Assert.Equal("ls -a", expanded);
            Assert.Contains("1  docker ps", loaded.Format());
        }
        finally
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
    }

    [Fact]
    public void KeepsTheLatestThousandAndRejectsAMissingBang()
    {
        var history = new CommandHistory();
        for (var i = 0; i < CommandHistory.Capacity + 5; i++)
        {
            history.Append("c" + i.ToString(System.Globalization.CultureInfo.InvariantCulture));
        }

        Assert.Equal(CommandHistory.Capacity, history.Entries.Count);
        Assert.Equal("c5", history.Entries[0]);
        Assert.Equal("c1004", history.Entries[^1]);
        Assert.False(history.TryExpand("!0", out _, out var error));
        Assert.Contains("没有这条记录", error, StringComparison.Ordinal);
        Assert.True(history.TryExpand("docker ps", out var plain, out _));
        Assert.Equal("docker ps", plain);
    }
}

public class ShellDirectoryTests
{
    [Fact]
    public void CdWithoutSlashDStaysOnTheCurrentDrive()
    {
        Assert.False(ShellDirectory.ActivatesTarget('C', 'D', slashD: false));
        Assert.True(ShellDirectory.ActivatesTarget('C', 'D', slashD: true));
        Assert.True(ShellDirectory.ActivatesTarget('C', 'c', slashD: false));
    }

    [Fact]
    public void CdLsAndPwdStayInsideTheGivenDirectory()
    {
        var root = NewDirectory();
        try
        {
            var sub = Path.Combine(root, "sub");
            Directory.CreateDirectory(sub);
            File.WriteAllText(Path.Combine(root, "a.txt"), "a");
            File.WriteAllText(Path.Combine(root, ".dot"), "d");
            var hidden = Path.Combine(root, "secret.txt");
            File.WriteAllText(hidden, "s");
            File.SetAttributes(hidden, FileAttributes.Hidden);

            var shell = new ShellDirectory(root);
            Assert.True(shell.TryChange(false, "sub", out var printed, out var error));
            Assert.Null(printed);
            Assert.Null(error);
            Assert.Equal(sub, shell.Current);

            Assert.True(shell.TryChange(false, null, out printed, out error));
            Assert.Equal(sub, printed);

            Assert.True(shell.TryChange(true, "..", out printed, out error));
            Assert.Null(printed);
            Assert.Equal(root, shell.Current);

            Assert.False(shell.TryChange(false, "missing", out _, out error));
            Assert.Equal("系统找不到指定的路径。", error);

            Assert.True(shell.TryList(false, null, out var plain, out error));
            Assert.Null(error);
            Assert.Contains(plain, entry => entry.Name == "a.txt" && !entry.Directory);
            Assert.Contains(plain, entry => entry.Name == "sub" && entry.Directory);
            Assert.DoesNotContain(plain, entry => entry.Name is ".dot" or "secret.txt" or ".");

            Assert.True(shell.TryList(true, null, out var all, out error));
            Assert.Null(error);
            Assert.Contains(all, entry => entry.Name == ".dot");
            Assert.Contains(all, entry => entry.Name == "secret.txt");
            Assert.Contains(all, entry => entry.Name == ".");
            Assert.Contains(all, entry => entry.Name == "..");

            Assert.True(shell.TryList(false, null, out var detailed, out error));
            Assert.Null(error);
            Assert.True(shell.LastListedDirectory);
            var longText = string.Join('\n', DirectoryListing.Long(detailed, shell.LastListedDirectory).Select(line => string.Concat(line.Select(piece => piece.Text))));
            Assert.StartsWith("total ", longText, StringComparison.Ordinal);
            Assert.Contains("a.txt", longText, StringComparison.Ordinal);
            Assert.Contains("-rw-rw-rw-", longText, StringComparison.Ordinal);
            Assert.Contains("drwxrwxrwx", longText, StringComparison.Ordinal);
            Assert.DoesNotContain("secret.txt", longText, StringComparison.Ordinal);
            Assert.DoesNotContain(".dot", longText, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void MissingDriveLetterIsRejected()
    {
        var letter = MissingDrive();
        if (letter is null)
        {
            return;
        }

        var shell = new ShellDirectory(Path.GetTempPath());
        var token = letter.Value + ":";
        Assert.False(shell.TryChange(false, token, out _, out var error));
        Assert.Equal("系统找不到指定的驱动器。", error);
        Assert.False(shell.TrySwitchDrive(letter.Value, out error));
        Assert.Equal("系统找不到指定的驱动器。", error);
    }

    private static char? MissingDrive()
    {
        var ready = DriveInfo.GetDrives()
            .Where(drive => drive.IsReady)
            .Select(drive => char.ToUpperInvariant(drive.Name[0]))
            .ToHashSet();
        for (var letter = 'Z'; letter >= 'D'; letter--)
        {
            if (!ready.Contains(letter))
            {
                return letter;
            }
        }

        return null;
    }

    private static string NewDirectory()
    {
        var path = Path.Combine(Path.GetTempPath(), "iis-shell-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }
}
