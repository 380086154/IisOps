using Xunit;

namespace IisOps.Core.Tests;

public class DeployTargetTests
{
    [Fact]
    public void UnderscoreMarksTheAccessKeyAndIsHidden()
    {
        Assert.Equal("Nuget", DeployTargetRules.Display("_Nuget"));
        Assert.Equal("Frontend", DeployTargetRules.Display("_Frontend"));
        Assert.Equal("Nuget", DeployTargetRules.Display("Nuget"));
        Assert.True(DeployTargetRules.Same("frontend", "_Frontend"));
    }

    [Fact]
    public void DefaultsKeepFrontendQuietAndBackendRestarting()
    {
        var targets = DeployTargetRules.Defaults(@"D:\web", @"D:\api");
        Assert.Equal(2, targets.Count);
        Assert.False(targets[0].Restart);
        Assert.True(targets[1].Restart);
        Assert.Equal(@"D:\web", DeployTargetRules.PathOf(targets, true));
        Assert.Equal(@"D:\api", DeployTargetRules.PathOf(targets, false));
    }

    [Fact]
    public void NormalizeOrdersAndRejectsDuplicateNames()
    {
        var ok = DeployTargetRules.TryNormalize(
            [new DeployTarget("_B", @"D:\b", true, 2), new DeployTarget("_A", @"D:\a", false, 0)],
            out var cleaned,
            out var error);
        Assert.True(ok);
        Assert.Equal("", error);
        Assert.Equal(["_A", "_B"], cleaned.Select(item => item.Name).ToArray());
        Assert.Equal([0, 1], cleaned.Select(item => item.Sort).ToArray());

        var duplicate = DeployTargetRules.TryNormalize(
            [new DeployTarget("_Nuget", null, false, 0), new DeployTarget("Nuget", null, true, 1)],
            out _,
            out var failure);
        Assert.False(duplicate);
        Assert.Equal("部署项名称不能重复。", failure);
    }

    [Theory]
    [InlineData("www/app.js", "www/app.js")]
    [InlineData(@"www\app.js", "www/app.js")]
    [InlineData("../secret", null)]
    [InlineData("C:/windows", null)]
    [InlineData("/app.js", "app.js")]
    public void RelativePathsStayInsideTheDestination(string input, string? expected)
    {
        Assert.Equal(expected, DeployFiles.SafeRelative(input));
    }

    [Theory]
    [InlineData("123", "a.dll/lib.txt", "123/a.dll/lib.txt")]
    [InlineData("123", "index.html", "123/index.html")]
    [InlineData("123", "../secret.txt", null)]
    [InlineData("..", "a.txt", null)]
    [InlineData("123", "a.dll/../../outside.txt", null)]
    public void DroppedFolderKeepsItsName(string folder, string inside, string? expected)
    {
        Assert.Equal(expected, DeployFiles.InsideFolder(folder, inside));
    }

    [Theory]
    [InlineData("appsettings.json", true)]
    [InlineData(@"config\AppSettings.Production.json", true)]
    [InlineData("Web.config", true)]
    [InlineData("web.Release.config", true)]
    [InlineData("App.config", true)]
    [InlineData("appsettings.json.bak", false)]
    [InlineData("nlog.config", false)]
    [InlineData("wwwroot/app.js", false)]
    public void ConfigFilesAreKept(string path, bool preserved)
    {
        Assert.Equal(preserved, DeployFiles.IsPreservedConfig(path));
    }

    [Fact]
    public void SnowflakeIdsGrowAndStayPositive()
    {
        var first = Snowflake.Next();
        var second = Snowflake.Next();
        Assert.True(first > 0);
        Assert.True(second > first);
    }
}
