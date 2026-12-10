using System.Text;
using IisOps.Core;
using Xunit;

namespace IisOps.Core.Tests;

public class VersionBumpTests
{
    private const string RealDevIndexHtml =
        """
        <!DOCTYPE html>
        <!--[if lt IE 7 ]> <html class="ie6 ie-browser"> <![endif]-->
        <!--[if IE 7 ]>    <html class="ie7 ie-browser"> <![endif]-->
        <!--[if IE 8 ]>    <html class="ie8 ie-browser"> <![endif]-->
        <!--[if IE 9 ]>    <html class="ie9 ie-browser"> <![endif]-->
        <!--[if (gt IE 9)|!(IE)]><!-->
        <html class="ie10 ie-browser">
        <!--<![endif]-->
        <head>
            <title>WordsOnline</title>

            <meta charset="utf-8" />
            <meta http-equiv="X-UA-Compatible" content="IE=edge, chrome=1" />
            <meta name="apple-mobile-web-app-capable" content="yes" />
            <meta name="apple-mobile-web-app-status-bar-style" content="black" />
            <meta name="format-detection" content="telephone=no" />
            <meta name="viewport" content="width=device-width, initial-scale=1.0" />
            <meta name="keywords" content="Words Online">
            <meta name="description" content="Acclaro WordsOnline" />
            <link rel="icon" href="/content/images/favicon.ico" type="image/x-icon" />
            <link href="/dist/css/default.css?v=20261130.03" rel="stylesheet" />
            <link href="/dist/subscription/subscription.css?v=20261130.03" rel="stylesheet" />
        	<link href="/dist/customerDashboard/customerDashboard.css?v=20261130.03" rel="stylesheet" />
            <script type="text/javascript">
                if (navigator.userAgent.match(/IEMobile\/10\.0/)) {
                    var msViewportStyle = document.createElement("style");
                    var mq = "@@-ms-viewport{width:auto!important}";
                    msViewportStyle.appendChild(document.createTextNode(mq));
                    document.getElementsByTagName("head")[0].appendChild(msViewportStyle);
                }
                var paypalSdkClientId = ""; //staging dev(default)
                var stripeKey = "";//staging dev(default)
            </script>
        </head>
        <body>
        	<input id="__spaVersion" type="hidden" value="20261202.01"/>
        	<input id="__spellcheckVersion" type="hidden" value="1.0.0.2"/>
            <input id="__RequestVerificationToken" type="hidden" />
            <div id="applicationHost"></div>
            <script type="text/javascript" src="dist/main-built.js?v=20261207.01"></script>
        </body>
        </html>
        """;

    private static VersionBumpRule DevRule(string file = @"C:\inetpub\wwwroot\WordsOnlineStaging8088\index.html") =>
        new(
            file,
            [
                new VersionBumpItem(".css", false),
                new VersionBumpItem(".js", false),
                new VersionBumpItem("__spaVersion", true),
            ]);

    [Fact]
    public void JsOnlyUpdatesJsAndSpaVersionButLeavesCssAndSpellcheckUntouched()
    {
        var changes = VersionBumpEngine.ApplyContent(
            RealDevIndexHtml,
            DevRule(),
            ["main-built.js"],
            new DateOnly(2026, 12, 10),
            out var updated);

        Assert.Equal(2, changes.Count);
        Assert.Equal(new VersionBumpChange("JS", "20261207.01", "20261210.01"), changes[0]);
        Assert.Equal(new VersionBumpChange("__spaVersion", "20261202.01", "20261210.01"), changes[1]);
        Assert.Contains("default.css?v=20261130.03", updated, StringComparison.Ordinal);
        Assert.Contains("subscription.css?v=20261130.03", updated, StringComparison.Ordinal);
        Assert.Contains("customerDashboard.css?v=20261130.03", updated, StringComparison.Ordinal);
        Assert.Contains("dist/main-built.js?v=20261210.01", updated, StringComparison.Ordinal);
        Assert.Contains("\t<input id=\"__spaVersion\" type=\"hidden\" value=\"20261210.01\"/>", updated, StringComparison.Ordinal);
        Assert.Contains("id=\"__spellcheckVersion\" type=\"hidden\" value=\"1.0.0.2\"", updated, StringComparison.Ordinal);
    }

    [Fact]
    public void CssOnlyUpdatesAllCssLinksAndSpaVersionButLeavesJsUntouched()
    {
        var changes = VersionBumpEngine.ApplyContent(
            RealDevIndexHtml,
            DevRule(),
            ["css/default.css"],
            new DateOnly(2026, 12, 10),
            out var updated);

        Assert.Equal(2, changes.Count);
        Assert.Equal(new VersionBumpChange("CSS", "20261130.03", "20261210.01"), changes[0]);
        Assert.Equal(new VersionBumpChange("__spaVersion", "20261202.01", "20261210.01"), changes[1]);
        Assert.Contains("default.css?v=20261210.01", updated, StringComparison.Ordinal);
        Assert.Contains("subscription.css?v=20261210.01", updated, StringComparison.Ordinal);
        Assert.Contains("customerDashboard.css?v=20261210.01", updated, StringComparison.Ordinal);
        Assert.Contains("dist/main-built.js?v=20261207.01", updated, StringComparison.Ordinal);
    }

    [Fact]
    public void BothCssAndJsIncrementIndependentlyOnSameDayAndResetOnNewDay()
    {
        var day1 = new DateOnly(2026, 12, 10);
        var first = VersionBumpEngine.ApplyContent(RealDevIndexHtml, DevRule(), ["main-built.js"], day1, out var afterJs);
        Assert.Equal(2, first.Count);

        var second = VersionBumpEngine.ApplyContent(afterJs, DevRule(), ["css/default.css", "main-built.js"], day1, out var afterBoth);
        Assert.Equal(3, second.Count);
        Assert.Equal(new VersionBumpChange("CSS", "20261130.03", "20261210.01"), second[0]);
        Assert.Equal(new VersionBumpChange("JS", "20261210.01", "20261210.02"), second[1]);
        Assert.Equal(new VersionBumpChange("__spaVersion", "20261210.01", "20261210.02"), second[2]);

        var day2 = new DateOnly(2026, 12, 11);
        var third = VersionBumpEngine.ApplyContent(afterBoth, DevRule(), ["css/default.css", "main-built.js"], day2, out var afterNextDay);
        Assert.Equal(new VersionBumpChange("CSS", "20261210.01", "20261211.01"), third[0]);
        Assert.Equal(new VersionBumpChange("JS", "20261210.02", "20261211.01"), third[1]);
        Assert.Equal(new VersionBumpChange("__spaVersion", "20261210.02", "20261211.01"), third[2]);
        Assert.Contains("dist/main-built.js?v=20261211.01", afterNextDay, StringComparison.Ordinal);
    }

    [Fact]
    public void ApplyFileAllowsIndexOutsideDistAndPreservesEncoding()
    {
        var root = Path.Combine(Path.GetTempPath(), "iisops-ver-" + Guid.NewGuid().ToString("N"));
        var dist = Path.Combine(root, "dist");
        Directory.CreateDirectory(dist);
        var indexPath = Path.Combine(root, "index.html");
        try
        {
            File.WriteAllBytes(indexPath, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false).GetBytes(RealDevIndexHtml));
            var outcome = VersionBumpEngine.ApplyFile(dist, DevRule(indexPath), ["css/default.css", "main-built.js"], new DateOnly(2026, 12, 10));

            Assert.Null(outcome.Warning);
            Assert.Equal(3, outcome.Changes.Count);
            var raw = File.ReadAllBytes(indexPath);
            Assert.False(raw.Length >= 3 && raw[0] == 0xEF && raw[1] == 0xBB && raw[2] == 0xBF);
            var text = Encoding.UTF8.GetString(raw);
            Assert.Contains("default.css?v=20261210.01", text, StringComparison.Ordinal);
            Assert.Contains("main-built.js?v=20261210.01", text, StringComparison.Ordinal);
            Assert.Contains("id=\"__spaVersion\" type=\"hidden\" value=\"20261210.01\"", text, StringComparison.Ordinal);
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }

    [Fact]
    public void RuleJsonRoundTripsCleanly()
    {
        var json = VersionBumpRules.Serialize(DevRule());
        Assert.NotNull(json);
        var parsed = VersionBumpRules.Parse(json);
        Assert.NotNull(parsed);
        Assert.Equal(@"C:\inetpub\wwwroot\WordsOnlineStaging8088\index.html", parsed!.File);
        Assert.Equal(3, parsed.Items.Count);
        Assert.Equal(".css", parsed.Items[0].Target);
        Assert.False(parsed.Items[0].Always);
        Assert.Equal("__spaVersion", parsed.Items[2].Target);
        Assert.True(parsed.Items[2].Always);
    }
}
