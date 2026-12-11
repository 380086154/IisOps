using IisOps.Core;
using Xunit;

namespace IisOps.Core.Tests;

public class KeepaliveRuleTests
{
    [Fact]
    public void WakeWindowFiresOnlyTheFirstSighting()
    {
        var started = new DateTimeOffset(2026, 12, 11, 8, 0, 0, TimeSpan.Zero);
        Assert.True(KeepaliveRules.WakeOnStart(started, started, false));
        Assert.True(KeepaliveRules.WakeOnStart(started, started.Add(KeepaliveRules.WakeWindow), false));
        Assert.False(KeepaliveRules.WakeOnStart(started, started.Add(KeepaliveRules.WakeWindow).AddSeconds(1), false));
        Assert.False(KeepaliveRules.WakeOnStart(started, started.AddMinutes(1), true));
    }

    [Fact]
    public void IntervalShrinksWhenThePoolIdleTimeoutIsShorter()
    {
        Assert.Equal(240, KeepaliveRules.EffectiveSeconds(600, TimeSpan.FromMinutes(5)));
        Assert.Equal(600, KeepaliveRules.EffectiveSeconds(600, TimeSpan.Zero));
        Assert.Equal(600, KeepaliveRules.EffectiveSeconds(600, TimeSpan.FromMinutes(20)));
        Assert.Equal(30, KeepaliveRules.EffectiveSeconds(30, TimeSpan.FromMinutes(5)));
    }

    [Fact]
    public void HttpBindingWithAHostWins()
    {
        var choice = KeepaliveRules.Choose(
        [
            ("https", "*:443:a.example"),
            ("http", "*:80:"),
            ("http", "*:80:a.example"),
        ]);
        Assert.Equal("http", choice!.Value.Scheme);
        Assert.Equal(80, choice.Value.Port);
        Assert.Equal("a.example", choice.Value.Host);
        Assert.Equal("/api/health", KeepaliveRules.JoinPath("/", "/api/health"));
        Assert.Equal("/blog/api/health", KeepaliveRules.JoinPath("/blog", "/api/health"));
    }

    [Fact]
    public void UnnamedBindingTriesLoopbackBeforeTheMachineAddress()
    {
        var hosts = KeepaliveRules.HostAttempts(null, ["10.36.0.157", "127.0.0.1", "10.36.0.157"]);
        Assert.Equal(["127.0.0.1", "10.36.0.157"], hosts);
        Assert.Equal(["app.example"], KeepaliveRules.HostAttempts("app.example", ["10.36.0.157"]));
    }

    [Fact]
    public void HostnameRejectionFromHttpSysDoesNotCountAsReachingTheSite()
    {
        Assert.True(KeepaliveRules.RejectedByHostname(400, "Bad Request - Invalid Hostname"));
        Assert.False(KeepaliveRules.ReachedApplication(true, 400, "<h2>Bad Request - Invalid Hostname</h2>"));
        Assert.True(KeepaliveRules.RejectedByHostname(400, "错误的请求 - 无效的主机名"));
        Assert.True(KeepaliveRules.ReachedApplication(true, 400, """{"title":"Bad Request","status":400}"""));
        Assert.True(KeepaliveRules.ReachedApplication(true, 404, "not found"));
        Assert.True(KeepaliveRules.ReachedApplication(true, 500, "error"));
        Assert.False(KeepaliveRules.ReachedApplication(false, null, null));
    }

    [Fact]
    public void LanguagePackRejectsBuiltInCodesAndDroppedPlaceholders()
    {
        var english = new Dictionary<string, string> { ["act.confirmRestart"] = "Restart {site}?" };
        Assert.False(LanguagePack.TryRead("""{"code":"zh","name":"中文","strings":{}}""", english, out _, out var builtin));
        Assert.Equal("language.code", builtin);
        Assert.False(LanguagePack.TryRead("""{"code":"vi","name":"Tiếng Việt","strings":{"act.confirmRestart":{"text":"Khoi dong lai?"}}}""", english, out _, out var missing));
        Assert.Equal("language.placeholder", missing);
        Assert.True(LanguagePack.TryRead("""{"code":"vi","name":"Tiếng Việt","strings":{"act.confirmRestart":{"text":"Khoi dong lai {site}?"}}}""", english, out var document, out _));
        Assert.Equal(0, document!.Missing);
    }

    [Fact]
    public void SingleFileDownloadNameKeepsTheOriginalFileName()
    {
        Assert.Equal("Demo-app.dll.zip", DownloadNames.Single("Demo", "app.dll"));
        Assert.True(DownloadNames.IsArchiveName("site.zip"));
        Assert.True(DownloadNames.IsArchiveName("site.zip.001"));
        Assert.Equal("Demo-Backend-20261123-040501.zip", DownloadNames.Bundle("Demo", "Backend", new DateTimeOffset(2026, 11, 23, 12, 5, 1, TimeSpan.FromHours(8))));
    }
}
