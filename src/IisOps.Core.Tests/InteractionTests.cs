using System.IO.Compression;
using IisOps.Core;
using Xunit;

namespace IisOps.Core.Tests;

public class InteractionTests
{
    [Fact]
    public void SplitArchiveUrlsStartAtTheFirstPart()
    {
        Assert.True(ArchiveUrls.TryPart("https://files.example/pkg/xxx.zip.003?sig=a", 1, out var first));
        Assert.Contains("/pkg/xxx.zip.001?", first, StringComparison.Ordinal);
        Assert.EndsWith("sig=a", first, StringComparison.Ordinal);
        Assert.True(ArchiveUrls.TryPart("https://files.example/pkg/xxx.7z.02", 2, out var second));
        Assert.EndsWith("/pkg/xxx.7z.02", second, StringComparison.Ordinal);
        Assert.False(ArchiveUrls.TryPart("https://files.example/pkg/xxx.rar", 1, out _));
        Assert.True(ArchiveUrls.IsRemote("https://files.example/a.zip"));
        Assert.False(ArchiveUrls.IsRemote(@"D:\a.zip"));
    }

    [Fact]
    public void TabCompletesAUniqueCommandPrefix()
    {
        var completed = TabCompletion.Complete("dock", 4, 0, @"C:\", []);

        Assert.Equal("docker ", completed.Text);
        Assert.Equal(7, completed.Caret);
    }

    [Fact]
    public void ListingUsesColumns()
    {
        var lines = DirectoryListing.Columns(
            [new ShellEntry("a", false), new ShellEntry("b", true), new ShellEntry("c", false)],
            80);

        var text = string.Join('\n', lines.Select(line => string.Concat(line.Select(piece => piece.Text))));
        Assert.DoesNotContain('\n', text);
        Assert.Contains("a", text, StringComparison.Ordinal);
        Assert.Contains("b", text, StringComparison.Ordinal);
        Assert.Contains(lines[0], piece => piece.Status == "Directory");
    }

    [Fact]
    public void ArchiveDropsASingleWrapperFolderAndKeepsTheSource()
    {
        var root = Path.Combine(Path.GetTempPath(), "iis-archive-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var zip = Path.Combine(root, "package.zip");
        var destination = Path.Combine(root, "out");
        try
        {
            using (var archive = ZipFile.Open(zip, ZipArchiveMode.Create))
            {
                using (var writer = new StreamWriter(archive.CreateEntry("wrap/a.txt").Open()))
                {
                    writer.Write("x");
                }

                using var dll = new StreamWriter(archive.CreateEntry("wrap/app.dll").Open());
                dll.Write("d");
            }

            var package = ArchivePackage.Open(zip);
            Assert.True(package.HasWrapper);
            Assert.True(package.HasDll);
            Assert.Contains("a.txt", package.Files);
            Assert.Equal(2, package.ExtractTo(destination).Count);
            Assert.True(File.Exists(Path.Combine(destination, "a.txt")));
            Assert.False(Directory.Exists(Path.Combine(destination, "wrap")));
            Assert.True(File.Exists(zip));
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [Fact]
    public void ArchiveKeepsTheTopFolderWhenTheDestinationAlreadyHasIt()
    {
        var root = Path.Combine(Path.GetTempPath(), "iis-archive-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var zip = Path.Combine(root, "release.zip");
        var destination = Path.Combine(root, "site");
        try
        {
            using (var archive = ZipFile.Open(zip, ZipArchiveMode.Create))
            {
                using var writer = new StreamWriter(archive.CreateEntry("wwwroot/xxx/a.txt").Open());
                writer.Write("x");
            }

            Directory.CreateDirectory(Path.Combine(destination, "wwwroot"));
            var package = ArchivePackage.Open(zip);
            Assert.True(package.HasWrapper);
            Assert.True(package.OverlaysExistingDirectory(destination));
            Assert.Contains("wwwroot/xxx/a.txt", package.PlacedFiles(destination));
            Assert.Single(package.ExtractTo(destination));
            Assert.True(File.Exists(Path.Combine(destination, "wwwroot", "xxx", "a.txt")));
            Assert.False(File.Exists(Path.Combine(destination, "xxx", "a.txt")));
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [Fact]
    public void ArchiveStripsTheTopFolderWhenTheDestinationDoesNotHaveIt()
    {
        var root = Path.Combine(Path.GetTempPath(), "iis-archive-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var zip = Path.Combine(root, "release.zip");
        var destination = Path.Combine(root, "site");
        try
        {
            using (var archive = ZipFile.Open(zip, ZipArchiveMode.Create))
            {
                using var writer = new StreamWriter(archive.CreateEntry("wwwroot/xxx/a.txt").Open());
                writer.Write("x");
            }

            Directory.CreateDirectory(destination);
            var package = ArchivePackage.Open(zip);
            Assert.False(package.OverlaysExistingDirectory(destination));
            Assert.Contains("xxx/a.txt", package.PlacedFiles(destination));
            Assert.Single(package.ExtractTo(destination));
            Assert.True(File.Exists(Path.Combine(destination, "xxx", "a.txt")));
            Assert.False(Directory.Exists(Path.Combine(destination, "wwwroot")));
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [Fact]
    public void WaitingDotsKeepTheElapsedColumnStill()
    {
        var one = DeployText.Waiting(TimeSpan.FromSeconds(12), 1);
        var two = DeployText.Waiting(TimeSpan.FromSeconds(12), 2);
        var three = DeployText.Waiting(TimeSpan.FromSeconds(12), 3);

        Assert.Equal("正在等待占用文件释放中.   12s", one);
        Assert.Equal("正在等待占用文件释放中..  12s", two);
        Assert.Equal("正在等待占用文件释放中... 12s", three);
        Assert.Equal(one.Length, two.Length);
        Assert.Equal(two.Length, three.Length);
        Assert.Equal(
            "2026-11-23 04:05:01Z 已定位站点目录：C:\\inetpub\\wwwroot\\api。",
            DeployText.At(new DateTimeOffset(2026, 11, 23, 12, 5, 1, TimeSpan.FromHours(8)), "已定位站点目录：C:\\inetpub\\wwwroot\\api。"));
        Assert.Equal("部署耗时：12.35 秒。", DeployText.Duration(TimeSpan.FromMilliseconds(12350)));
        Assert.Equal(
            @"iis deploy api  D:\pkg.zip --target backend C:\inetpub\wwwroot\api",
            DeployText.Command("api", @"D:\pkg.zip", "backend", @"C:\inetpub\wwwroot\api"));
    }

    [Fact]
    public void SharedPoolIsNotExclusive()
    {
        var apps = new[] { ("SiteA", "web"), ("SiteB", "web") };

        Assert.False(PoolOwnership.IsExclusive("SiteA", "web", apps));
        Assert.True(PoolOwnership.IsExclusive("SiteA", "web", [("SiteA", "web")]));
    }
}
