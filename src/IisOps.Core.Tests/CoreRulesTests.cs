using IisOps.Core;
using Xunit;

namespace IisOps.Core.Tests;

public class DisplayStatusTests
{
    [Fact]
    public void StartedPoolWithoutWorkersIsIdle()
    {
        Assert.Equal(DisplayStatus.Idle, DisplayStatusRules.ForApplication("Started", "Started", 0));
    }

    [Fact]
    public void UnreadableStateOrWorkerListIsUnknown()
    {
        Assert.Equal(DisplayStatus.Unknown, DisplayStatusRules.ForApplication(null, "Started", 0));
        Assert.Equal(DisplayStatus.Unknown, DisplayStatusRules.ForApplication("Started", null, 1));
        Assert.Equal(DisplayStatus.Unknown, DisplayStatusRules.ForApplication("Started", "Started", null));
    }

    [Fact]
    public void TransitionalAndStoppedStatesWinBeforeIdle()
    {
        Assert.Equal(DisplayStatus.Starting, DisplayStatusRules.ForApplication("Starting", "Started", 0));
        Assert.Equal(DisplayStatus.Stopping, DisplayStatusRules.ForApplication("Started", "Stopping", 1));
        Assert.Equal(DisplayStatus.Stopped, DisplayStatusRules.ForApplication("Stopped", "Started", 1));
    }

    [Fact]
    public void DifferentApplicationStatusesMakeTheSiteMixed()
    {
        var status = DisplayStatusRules.ForSite([DisplayStatus.Running, DisplayStatus.Idle]);
        Assert.Equal(DisplayStatus.Mixed, status);
    }

    [Fact]
    public void StartingWinsOverAStoppedPool()
    {
        Assert.Equal(DisplayStatus.Starting, DisplayStatusRules.ForApplication("Starting", "Stopped", 0));
    }

    [Fact]
    public void SiteWithoutApplicationsIsUnknown()
    {
        Assert.Equal(DisplayStatus.Unknown, DisplayStatusRules.ForSite([]));
    }
}

public class SnapshotComposerTests
{
    private static readonly DateTimeOffset Collected = new(2026, 11, 13, 8, 0, 0, TimeSpan.Zero);

    [Fact]
    public void MixedSiteListsOnlyRunningPools()
    {
        var snapshot = SnapshotComposer.Compose(
            "dev",
            Collected,
            [
                Samples.Pool("web", "Started", Samples.Worker(20, "g-run", Collected.AddHours(-1), 2048)),
                Samples.Pool("idle", "Started"),
            ],
            [
                Samples.Site(3, "Default Web Site", "Started", ("/", "web"), ("/api", "idle")),
            ]);

        var site = Assert.Single(snapshot.Sites);
        Assert.Equal(DisplayStatus.Mixed, site.Status);
        Assert.Equal([20], site.AttachedWorkers.Select(worker => worker.ProcessId));
        Assert.Equal(2048, site.WorkingSetBytes);
        var table = StatusTable.Render(snapshot, includeStopped: false, filter: null);
        var status = StatusTable.Lines(snapshot, includeStopped: false, filter: null)
            .SelectMany(line => line)
            .Single(piece => piece.StatusSite == "Default Web Site");
        Assert.Contains("Mixed", status.Text, StringComparison.Ordinal);
        Assert.Contains("web", table, StringComparison.Ordinal);
        Assert.DoesNotContain("idle", table, StringComparison.Ordinal);
    }

    [Fact]
    public void StoppedSiteDoesNotAttachAnotherSitesSharedProcess()
    {
        var snapshot = SnapshotComposer.Compose(
            "dev",
            Collected,
            [Samples.Pool("shared", "Started", Samples.Worker(7, "g-shared", Collected.AddMinutes(-10), 4096))],
            [
                Samples.Site(1, "运行", "Started", ("/", "shared")),
                Samples.Site(2, "停止", "Stopped", ("/", "shared")),
            ]);

        Assert.Equal([7], snapshot.Sites[0].AttachedWorkers.Select(worker => worker.ProcessId));
        Assert.Empty(snapshot.Sites[1].AttachedWorkers);
        Assert.Null(snapshot.Sites[1].WorkingSetBytes);
        Assert.Equal(4096, snapshot.Sites[0].WorkingSetBytes);
        Assert.Equal(4096, snapshot.WorkingSetBytes);

        var hidden = StatusTable.Render(snapshot, includeStopped: false, filter: null);
        Assert.DoesNotContain("停止", hidden, StringComparison.Ordinal);
        var shown = StatusTable.Render(snapshot, includeStopped: true, filter: null);
        Assert.Contains("Stopped", shown, StringComparison.Ordinal);
        Assert.Contains("-", shown, StringComparison.Ordinal);
    }

    [Fact]
    public void OneSiteWithSeveralPoolsKeepsEachRunningPool()
    {
        var snapshot = SnapshotComposer.Compose(
            "dev",
            Collected,
            [
                Samples.Pool("a", "Started", Samples.Worker(4, "g-a", Collected.AddMinutes(-2), 100)),
                Samples.Pool("b", "Started", Samples.Worker(9, "g-b", Collected.AddMinutes(-1), 300)),
            ],
            [Samples.Site(8, "多池", "Started", ("/", "b"), ("/b", "a"))]);

        var site = Assert.Single(snapshot.Sites);
        Assert.Equal(DisplayStatus.Running, site.Status);
        Assert.Equal([4, 9], site.AttachedWorkers.Select(worker => worker.ProcessId));
        Assert.Equal(400, site.WorkingSetBytes);
        var table = StatusTable.Render(snapshot, includeStopped: false, filter: null);
        Assert.Contains("b, a", table, StringComparison.Ordinal);
    }

    [Fact]
    public void PidsAreOrderedByStartTimeThenPid()
    {
        var snapshot = SnapshotComposer.Compose(
            "dev",
            Collected,
            [
                Samples.Pool(
                    "web",
                    "Started",
                    Samples.Worker(30, "g-30", Collected.AddMinutes(-5), 10),
                    Samples.Worker(10, "g-10", Collected.AddMinutes(-5), 10),
                    Samples.Worker(40, "g-40", Collected.AddMinutes(-20), 10)),
            ],
            [Samples.Site(1, "排序", "Started", ("/", "web"))]);

        Assert.Equal([40, 10, 30], snapshot.Sites[0].AttachedWorkers.Select(worker => worker.ProcessId));
    }

    [Fact]
    public void ProcessGuidDedupesSiteAndServerMemory()
    {
        var snapshot = SnapshotComposer.Compose(
            "dev",
            Collected,
            [
                Samples.Pool("a", "Started", Samples.Worker(1, "same", Collected.AddMinutes(-3), 1000)),
                Samples.Pool("b", "Started", Samples.Worker(2, "same", Collected.AddMinutes(-3), 9999)),
            ],
            [Samples.Site(1, "去重", "Started", ("/", "a"), ("/b", "b"))]);

        var site = Assert.Single(snapshot.Sites);
        Assert.Equal([1], site.AttachedWorkers.Select(worker => worker.ProcessId));
        Assert.Equal(1000, site.WorkingSetBytes);
        Assert.Equal(1000, snapshot.WorkingSetBytes);
    }

    [Fact]
    public void MissingProcessMetricsStayWarnings()
    {
        var worker = new WorkerObservation(55, "g", "Running", null, null, 16, 5, null, null);
        var snapshot = SnapshotComposer.Compose(
            "dev",
            Collected,
            [Samples.Pool("web", "Started", worker)],
            [Samples.Site(1, "缺指标", "Started", ("/", "web"))]);

        Assert.Equal(DisplayStatus.Running, snapshot.Sites[0].Status);
        Assert.Null(snapshot.Sites[0].WorkingSetBytes);
        Assert.Contains(snapshot.Warnings, warning => warning.Contains("启动时间", StringComparison.Ordinal) && warning.Contains("Win32=5", StringComparison.Ordinal));
        Assert.Contains(snapshot.Warnings, warning => warning.Contains("工作集", StringComparison.Ordinal) && warning.Contains("原因未知", StringComparison.Ordinal));
        Assert.DoesNotContain(snapshot.Warnings, warning => warning.Contains("私有字节", StringComparison.Ordinal));
    }

    [Fact]
    public void HardFailureIsSeparateFromASnapshotWarning()
    {
        var snapshot = SnapshotComposer.Compose(
            "dev",
            Collected,
            [new PoolObservation("web", null, false, [], [])],
            [Samples.Site(1, "未知", null, ("/", "web"))]);

        Assert.Equal(DisplayStatus.Unknown, snapshot.Sites[0].Status);
        Assert.Contains(snapshot.Warnings, warning => warning.Contains("状态未读取", StringComparison.Ordinal));
        var failure = IisFailure.For(IisErrorCodes.WasNotRunning);
        var exception = new IisCollectionException(failure, partial: snapshot);
        Assert.Equal(IisErrorCodes.WasNotRunning, exception.Failure.ExitCode);
        Assert.Same(snapshot, exception.Partial);
        Assert.Equal(
            IisErrorCodes.WasNotRunning,
            CollectionResult.HardFailure(attempts: 2, successes: 0, sawAccessDenied: false, sawWasNotRunning: true)?.ExitCode);
        Assert.Null(CollectionResult.HardFailure(attempts: 2, successes: 1, sawAccessDenied: false, sawWasNotRunning: true));
    }
}

public class UptimeTextTests
{
    [Fact]
    public void FormatsOmitZeroUnitsAndSecondsAboveAnHour()
    {
        Assert.Equal("1d 2h 3m", UptimeText.Format(TimeSpan.FromDays(1) + TimeSpan.FromHours(2) + TimeSpan.FromMinutes(3) + TimeSpan.FromSeconds(4)));
        Assert.Equal("2h 4m", UptimeText.Format(TimeSpan.FromHours(2) + TimeSpan.FromMinutes(4) + TimeSpan.FromSeconds(9)));
        Assert.Equal("3m 5s", UptimeText.Format(TimeSpan.FromMinutes(3) + TimeSpan.FromSeconds(5)));
        Assert.Equal("0s", UptimeText.Format(TimeSpan.FromMilliseconds(400)));
        Assert.Equal("0s", UptimeText.Format(TimeSpan.FromSeconds(-3)));
        Assert.Equal(DisplayStatusRules.Missing, UptimeText.Format(DateTimeOffset.UtcNow, null));
    }

    [Fact]
    public void NewStartTimeRecalculatesUptime()
    {
        var collected = new DateTimeOffset(2026, 11, 13, 12, 0, 0, TimeSpan.Zero);
        Assert.Equal("2h", UptimeText.Format(collected, collected.AddHours(-2)));
        Assert.Equal("30m", UptimeText.Format(collected, collected.AddMinutes(-30)));
    }
}

public class CommandParserTests
{
    [Fact]
    public void ParsesDockerAndIispsForms()
    {
        var plain = Assert.IsType<CommandRequest.Ps>(CommandParser.Parse("docker ps"));
        Assert.False(plain.All);
        Assert.Null(plain.Filter);

        var all = Assert.IsType<CommandRequest.Ps>(CommandParser.Parse("DOCKER PS -a"));
        Assert.True(all.All);

        var named = Assert.IsType<CommandRequest.Ps>(CommandParser.Parse("iis ps --all | findstr 站点"));
        Assert.True(named.All);
        Assert.Equal("站点", named.Filter);

        var quoted = Assert.IsType<CommandRequest.Ps>(CommandParser.Parse("docker ps | grep \"a c\""));
        Assert.Equal("a c", quoted.Filter);

        var cd = Assert.IsType<CommandRequest.Cd>(CommandParser.Parse("cd /d \"D:\\Program Files\""));
        Assert.True(cd.ChangeDrive);
        Assert.Equal(@"D:\Program Files", cd.Path);

        var ls = Assert.IsType<CommandRequest.Ls>(CommandParser.Parse("ls -a | grep txt"));
        Assert.True(ls.All);
        Assert.False(ls.Long);
        Assert.Equal("txt", ls.Filter);
        var longList = Assert.IsType<CommandRequest.Ls>(CommandParser.Parse("ls -la"));
        Assert.True(longList.All);
        Assert.True(longList.Long);
        var inspect = Assert.IsType<CommandRequest.Inspect>(CommandParser.Parse("docker inspect SiteA | grep pool"));
        Assert.Equal("SiteA", inspect.Site);
        Assert.Equal("pool", inspect.Filter);

        var filtered = Assert.IsType<CommandRequest.Ps>(CommandParser.Parse("iis ps -a --filter \"status=Idle\" --filter \"name=Termb\""));
        Assert.True(filtered.All);
        Assert.Equal(2, filtered.Selectors?.Count);
        var continued = Assert.IsType<CommandRequest.Ps>(CommandParser.Parse("docker ps -a \\\n  --filter \"status=Idle\" \\\n  --f \"status=Running\" \\\n  --filter \"name=Termb\""));
        Assert.Equal(3, continued.Selectors?.Count);
        Assert.Contains("筛选字段", CommandParser.Parse("iis ps --filter \"pool=web\"").ToString(), StringComparison.Ordinal);
        Assert.IsType<CommandRequest.Pwd>(CommandParser.Parse("pwd"));
        Assert.IsType<CommandRequest.History>(CommandParser.Parse("history"));
        Assert.Equal('D', Assert.IsType<CommandRequest.Drive>(CommandParser.Parse("d:")).Letter);
    }

    [Theory]
    [InlineData("docker ps > out")]
    [InlineData("docker ps < in")]
    [InlineData("docker ps && echo")]
    [InlineData("docker ps || echo")]
    [InlineData("docker ps | grep a | grep b")]
    [InlineData("docker ps | sort")]
    [InlineData("cd /d")]
    public void RejectsRedirectsAndExtraPipes(string input)
    {
        Assert.IsType<CommandRequest.Unrecognized>(CommandParser.Parse(input));
    }

    [Fact]
    public void TableFilterIsLiteralAndCaseInsensitive()
    {
        var snapshot = SnapshotComposer.Compose(
            "dev",
            new DateTimeOffset(2026, 11, 13, 8, 0, 0, TimeSpan.Zero),
            [Samples.Pool("web", "Started", Samples.Worker(1, "g", null, 10))],
            [
                Samples.Site(1, "abc", "Started", ("/", "web")),
                Samples.Site(2, "a.c", "Started", ("/", "web")),
            ]);

        var matched = StatusTable.Render(snapshot, includeStopped: false, filter: "A.C");
        Assert.StartsWith("Site Name", matched, StringComparison.Ordinal);
        Assert.Contains("a.c", matched, StringComparison.Ordinal);
        Assert.DoesNotContain("abc", matched, StringComparison.Ordinal);
        Assert.StartsWith("Site Name", StatusTable.Render(snapshot, false, null), StringComparison.Ordinal);
        Assert.Contains("Ports", StatusTable.Render(snapshot, false, null), StringComparison.Ordinal);
        Assert.Contains("http:80", StatusTable.Render(snapshot, false, null), StringComparison.Ordinal);
        Assert.DoesNotContain("+00:00", StatusTable.Render(snapshot, false, null), StringComparison.Ordinal);
        Assert.IsType<CommandRequest.Empty>(CommandParser.Parse(""));
        Assert.IsType<CommandRequest.Start>(CommandParser.Parse("docker start SiteA"));
    }

    [Fact]
    public void MemoryColumnIsRightAlignedAndStartTimeOmitsTheOffset()
    {
        var collected = new DateTimeOffset(2026, 11, 23, 8, 0, 0, TimeSpan.Zero);
        var snapshot = SnapshotComposer.Compose(
            "dev",
            collected,
            [
                Samples.Pool("small", "Started", Samples.Worker(1, "g-small", collected.AddHours(-1), 100)),
                Samples.Pool("large", "Started", Samples.Worker(2, "g-large", collected.AddHours(-2), 2048)),
            ],
            [
                Samples.Site(1, "small", "Started", ("/", "small")),
                Samples.Site(2, "large", "Started", ("/", "large")),
            ]);

        var lines = StatusTable.Lines(snapshot, includeStopped: false, filter: null);
        var header = string.Concat(lines[0].Select(piece => piece.Text));
        var rendered = lines.Skip(1).Select(line => string.Concat(line.Select(piece => piece.Text))).ToArray();
        var small = rendered.Single(line => line.StartsWith("small", StringComparison.Ordinal));
        var large = rendered.Single(line => line.StartsWith("large", StringComparison.Ordinal));
        var started = collected.AddHours(-1).ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture);
        Assert.Contains(started, small, StringComparison.Ordinal);
        Assert.DoesNotContain("+", small, StringComparison.Ordinal);
        Assert.EndsWith("Memory", header, StringComparison.Ordinal);
        Assert.EndsWith("2.0 KiB", large, StringComparison.Ordinal);
        Assert.EndsWith("  100 B", small, StringComparison.Ordinal);
        Assert.Equal(header.Length, small.Length);
        Assert.Equal(small.Length, large.Length);
    }

    [Fact]
    public void SelectorsOrTheSameFieldAndAndDifferentFields()
    {
        var collected = new DateTimeOffset(2026, 11, 23, 8, 0, 0, TimeSpan.Zero);
        var snapshot = SnapshotComposer.Compose(
            "dev",
            collected,
            [Samples.Pool("web", "Started", Samples.Worker(1, "g", collected.AddHours(-1), 100))],
            [
                Samples.Site(1, "Termbase", "Started", ("/", "web")),
                Samples.Site(2, "Other", "Stopped", ("/", "web")),
                Samples.Site(3, "Termbase.Idle", "Stopped", ("/", "web")),
            ]);

        var either = StatusTable.Render(snapshot, false, null, [new PsSelector("status", "Running"), new PsSelector("status", "Stopped")]);
        Assert.Contains("Termbase", either, StringComparison.Ordinal);
        Assert.Contains("Other", either, StringComparison.Ordinal);

        var both = StatusTable.Render(snapshot, false, null, [new PsSelector("status", "Stopped"), new PsSelector("name", "Term")]);
        Assert.Contains("Termbase.Idle", both, StringComparison.Ordinal);
        Assert.DoesNotContain("Other", both, StringComparison.Ordinal);
        Assert.DoesNotContain("\nTermbase  ", both, StringComparison.Ordinal);

        var stoppedWithoutAll = StatusTable.Render(snapshot, false, null, [new PsSelector("status", "Stopped")]);
        Assert.Contains("Other", stoppedWithoutAll, StringComparison.Ordinal);
        Assert.True(LineContinuation.EndsWithContinuation("iis ps \\"));
        Assert.False(LineContinuation.EndsWithContinuation("iis ps \\\\"));
        Assert.False(LineContinuation.EndsWithContinuation("'iis ps \\'"));
    }

    [Fact]
    public void SitesFollowNameOrderRatherThanId()
    {
        var collected = new DateTimeOffset(2026, 11, 23, 8, 0, 0, TimeSpan.Zero);
        var snapshot = SnapshotComposer.Compose(
            "dev",
            collected,
            [
                Samples.Pool("z", "Started", Samples.Worker(1, "g-z", collected, 100)),
                Samples.Pool("a", "Started", Samples.Worker(2, "g-a", collected, 100)),
            ],
            [
                Samples.Site(1, "Zeta", "Started", ("/", "z")),
                Samples.Site(9, "Alpha", "Started", ("/", "a")),
            ]);

        var table = StatusTable.Render(snapshot, includeStopped: false, filter: null);
        Assert.True(table.IndexOf("Alpha", StringComparison.Ordinal) < table.IndexOf("Zeta", StringComparison.Ordinal));
    }

    [Fact]
    public void StatsColumnsStayPutAfterTheFirstFrame()
    {
        var collected = new DateTimeOffset(2026, 11, 23, 8, 0, 0, TimeSpan.Zero);
        var snapshot = SnapshotComposer.Compose(
            "dev",
            collected,
            [Samples.Pool("WordsOnline.Termbase", "Started", Samples.Worker(42, "g", collected.AddMinutes(-5), 4096))],
            [Samples.Site(1, "termbase", "Started", ("/", "WordsOnline.Termbase"))]);

        var first = StatsTable.Page(snapshot, new Dictionary<int, CpuMark>(), 8_000_000_000, null, null);
        Assert.True(first.Widths[2] >= 7);
        var again = StatsTable.Page(snapshot, new Dictionary<int, CpuMark>(), 8_000_000_000, null, first.Widths);
        Assert.Equal(first.Widths, again.Widths);
        var squeezed = StatsTable.Page(snapshot, new Dictionary<int, CpuMark>(), 8_000_000_000, null, [4, 7, 7, 10, 8, 12, 7, 5]);
        Assert.True(squeezed.Lines[1][0].Text.TrimEnd().Length <= 4);
        Assert.EndsWith("MEMORY  ", first.Lines[0][3].Text, StringComparison.Ordinal);
        Assert.StartsWith(" ", first.Lines[0][3].Text, StringComparison.Ordinal);
        Assert.EndsWith("4.0 KiB  ", first.Lines[1][3].Text, StringComparison.Ordinal);
    }

    [Fact]
    public void StatusTableFitsWithinMaxWidthAndKeepsCompactColumns()
    {
        var collected = new DateTimeOffset(2026, 11, 23, 8, 0, 0, TimeSpan.Zero);
        var snapshot = SnapshotComposer.Compose(
            "dev",
            collected,
            [Samples.Pool("WordsOnline.VeryLongApplicationPoolNameForStagingEnvironment", "Started", Samples.Worker(12345, "g", collected.AddMinutes(-15), 120L * 1024 * 1024))],
            [
                new SiteObservation(
                    17,
                    "WordsOnline.VeryLongSiteNameForStaging8088",
                    "Started",
                    [new ApplicationObservation("/", "WordsOnline.VeryLongApplicationPoolNameForStagingEnvironment")],
                    true,
                    [
                        new BindingObservation("http", "*:8088:staging-one.example.com"),
                        new BindingObservation("https", "*:8443:staging-two.example.com"),
                        new BindingObservation("http", "*:8089:staging-three.example.com"),
                    ]),
            ]);

        var rendered = StatusTable.Render(snapshot, includeStopped: false, filter: null, selectors: null, maxWidth: 120);
        var lines = rendered.Split('\n');
        Assert.Equal(2, lines.Length);
        Assert.All(lines, line => Assert.True(line.Length <= 120, $"Line length {line.Length} exceeded 120: {line}"));
        Assert.Contains("17", lines[1], StringComparison.Ordinal);
        Assert.Contains("Running", lines[1], StringComparison.Ordinal);
        Assert.Contains("12345", lines[1], StringComparison.Ordinal);
        Assert.Contains("120.0 MiB", lines[1], StringComparison.Ordinal);
    }

}

internal static class Samples
{
    public static PoolObservation Pool(string name, string? state, params WorkerObservation[] workers) =>
        new(name, state, true, workers, []);

    public static SiteObservation Site(long id, string name, string? state, params (string Path, string Pool)[] apps) =>
        new(
            id,
            name,
            state,
            apps.Select(app => new ApplicationObservation(app.Path, app.Pool)).ToArray(),
            true,
            [new BindingObservation("http", "*:80:")]);

    public static WorkerObservation Worker(int pid, string guid, DateTimeOffset? started, long? memory) =>
        new(pid, guid, "Running", started, memory, memory, null, null, null);
}
