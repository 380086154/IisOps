using IisOps.Core;
using Xunit;

namespace IisOps.Core.Tests;

public class LineEditTests
{
    [Fact]
    public void CtrlWDeletesTheWordBeforeTheCaret()
    {
        var edited = LineEdit.DeleteWordBackward("docker ps | grep termbase", 25);

        Assert.Equal("docker ps | grep ", edited.Text);
        Assert.Equal(17, edited.Caret);
    }

    [Fact]
    public void CtrlWAlsoClearsTheSpacesBeforeThatWord()
    {
        var edited = LineEdit.DeleteWordBackward("docker ps | grep ", 17);

        Assert.Equal("docker ps | ", edited.Text);
        Assert.Equal(12, edited.Caret);
    }

    [Fact]
    public void CtrlWAtTheStartLeavesTheLineAlone()
    {
        var edited = LineEdit.DeleteWordBackward("docker", 0);

        Assert.Equal("docker", edited.Text);
        Assert.Equal(0, edited.Caret);
    }
}

public class WindowSizeStoreTests
{
    [Fact]
    public void RoundTripKeepsWidthHeightAndMaximized()
    {
        var path = Path.Combine(Path.GetTempPath(), "iis-tests", Guid.NewGuid().ToString("N"), "window.json");
        WindowSizeStore.TryWrite(path, new WindowSize(1440, 900, true));

        var loaded = WindowSizeStore.TryRead(path);

        Assert.NotNull(loaded);
        Assert.Equal(1440, loaded.Width);
        Assert.Equal(900, loaded.Height);
        Assert.True(loaded.Maximized);
        Directory.Delete(Path.GetDirectoryName(path)!, recursive: true);
    }

    [Fact]
    public void UndersizedFileIsIgnored()
    {
        var path = Path.Combine(Path.GetTempPath(), "iis-tests", Guid.NewGuid().ToString("N"), "window.json");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, """{"Width":100,"Height":100,"Maximized":false}""");

        Assert.Null(WindowSizeStore.TryRead(path));
        Directory.Delete(Path.GetDirectoryName(path)!, recursive: true);
    }
}

public class AppPathTests
{
    [Fact]
    public void DataDirectoryFollowsTheLaunchLayout()
    {
        var root = Path.Combine(Path.GetTempPath(), "iisops-layout-" + Guid.NewGuid().ToString("N"));
        var published = Path.Combine(root, "IisOps.Web", "bin");
        var development = Path.Combine(root, "src", "IisOps.Desktop", "bin", "Debug");
        Directory.CreateDirectory(published);
        Directory.CreateDirectory(development);
        try
        {
            Assert.Equal(Path.Combine(root, "Data"), AppPaths.DirectoryFor(published + Path.DirectorySeparatorChar));
            Assert.Equal(Path.Combine(root, "Data"), AppPaths.DirectoryFor(Path.Combine(root, "IisOps.Desktop")));
            Assert.Equal(Path.Combine(root, "Data"), AppPaths.DirectoryFor(Path.Combine(root, "IisOps.Probe", "logs")));
            Assert.Equal(Path.Combine(root, "docs", "Data"), AppPaths.DirectoryFor(development));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }
}
