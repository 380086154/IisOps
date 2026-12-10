using IisOps.Core;
using Xunit;

namespace IisOps.Core.Tests;

public class ChangeBoardTests
{
    [Fact]
    public void FirstPublishMarksEveryRowAdded()
    {
        var board = ChangeBoard<string>.Diff(ChangeBoard<string>.Empty, Rows(("a", "1", "1"), ("b", "2", "2")));

        Assert.Equal(1, board.Revision);
        Assert.Equal(2, board.Select(full: true, since: 0).Count);
        Assert.All(board.Items.Values, entry => Assert.Equal(ChangeKind.Added, entry.Kind));
        Assert.Empty(board.Select(full: false, since: 1));
    }

    [Fact]
    public void SameFingerprintDoesNotBumpRevision()
    {
        var first = ChangeBoard<string>.Diff(ChangeBoard<string>.Empty, Rows(("a", "1", "fp")));
        var second = ChangeBoard<string>.Diff(first, Rows(("a", "1", "fp")));

        Assert.Same(first, second);
        Assert.Equal(1, second.Revision);
        Assert.Empty(second.Select(full: false, since: 1));
    }

    [Fact]
    public void ChangedRowIsUpdatedAndMissingRowIsDeleted()
    {
        var first = ChangeBoard<string>.Diff(ChangeBoard<string>.Empty, Rows(("a", "1", "1"), ("b", "2", "2")));
        var second = ChangeBoard<string>.Diff(first, Rows(("a", "9", "9")));

        Assert.Equal(2, second.Revision);
        var delta = second.Select(full: false, since: 1);
        Assert.Equal(2, delta.Count);
        Assert.Contains(delta, entry => entry.Value == "9" && entry.Kind == ChangeKind.Updated);
        Assert.Contains(delta, entry => entry.Value == "2" && entry.Kind == ChangeKind.Deleted);
        Assert.Single(second.Select(full: true, since: 0));
    }

    [Fact]
    public void DeletedRowStaysVisibleToAnOlderCursor()
    {
        var first = ChangeBoard<string>.Diff(ChangeBoard<string>.Empty, Rows(("a", "1", "1")));
        var second = ChangeBoard<string>.Diff(first, []);
        var third = ChangeBoard<string>.Diff(second, []);

        Assert.Same(second, third);
        var caughtUp = third.Select(full: false, since: 0);
        Assert.Single(caughtUp);
        Assert.Equal(ChangeKind.Deleted, caughtUp[0].Kind);
        Assert.Empty(third.Select(full: true, since: 0));
    }

    [Fact]
    public void ReappearingRowIsAddedAgain()
    {
        var first = ChangeBoard<string>.Diff(ChangeBoard<string>.Empty, Rows(("a", "1", "1")));
        var deleted = ChangeBoard<string>.Diff(first, []);
        var again = ChangeBoard<string>.Diff(deleted, Rows(("a", "1", "1")));

        Assert.Equal(ChangeKind.Added, Assert.Single(again.Select(full: false, since: deleted.Revision)).Kind);
    }

    private static IReadOnlyList<(string Key, string Value, string Fingerprint)> Rows(params (string Key, string Value, string Fingerprint)[] rows) => rows;
}

public class SiteChangeFingerprintTests
{
    [Fact]
    public void MemoryAndUptimeDoNotCountAsAChange()
    {
        var started = new DateTimeOffset(2026, 12, 5, 8, 0, 0, TimeSpan.Zero);
        var left = Site(started, 100, "00:01:00");
        var right = Site(started, 900, "00:09:00");

        Assert.Equal(SiteChangeFingerprint.Of(left), SiteChangeFingerprint.Of(right));
    }

    [Fact]
    public void RestartChangesTheFingerprint()
    {
        var started = new DateTimeOffset(2026, 12, 5, 8, 0, 0, TimeSpan.Zero);
        var left = Site(started, 100, "00:01:00");
        var right = Site(started.AddMinutes(3), 100, "00:00:01");

        Assert.NotEqual(SiteChangeFingerprint.Of(left), SiteChangeFingerprint.Of(right));
    }

    [Fact]
    public void MemoryDeltaOverFiveMegabytesCountsAsAChange()
    {
        var started = new DateTimeOffset(2026, 12, 5, 8, 0, 0, TimeSpan.Zero);
        const long mb = 1024L * 1024L;
        var initial = Site(started, 50 * mb, "00:01:00");
        var smallDrift = Site(started, 55 * mb, "00:02:00");
        var bigDrift = Site(started, 55 * mb + 1, "00:03:00");

        var first = ChangeBoard<SiteModel>.Diff(
            ChangeBoard<SiteModel>.Empty,
            [("16", initial, SiteChangeFingerprint.Of(initial))],
            SiteChangeFingerprint.MemoryChanged);
        var second = ChangeBoard<SiteModel>.Diff(
            first,
            [("16", smallDrift, SiteChangeFingerprint.Of(smallDrift))],
            SiteChangeFingerprint.MemoryChanged);
        var third = ChangeBoard<SiteModel>.Diff(
            second,
            [("16", bigDrift, SiteChangeFingerprint.Of(bigDrift))],
            SiteChangeFingerprint.MemoryChanged);

        Assert.Same(first, second);
        Assert.Equal(1, second.Revision);
        Assert.Equal(2, third.Revision);
        Assert.Equal(ChangeKind.Updated, Assert.Single(third.Select(full: false, since: 1)).Kind);
    }

    private static SiteModel Site(DateTimeOffset started, long memory, string uptime) => new()
    {
        Id = 16,
        Name = "WordsOnline.IIS.Ops-1818",
        RawState = "Started",
        Status = DisplayStatus.Running,
        BindingsRead = true,
        Bindings = [new BindingModel { Protocol = "http", Information = "*:1818:" }],
        Applications = [new ApplicationModel { Path = "/", PoolName = "ops", Status = DisplayStatus.Running }],
        WorkingSetBytes = memory,
        AttachedWorkers =
        [
            new WorkerModel
            {
                ProcessId = 42,
                ProcessGuid = "g",
                RawState = "Running",
                StartedAt = started,
                WorkingSetBytes = memory,
                PrivateBytes = memory,
                Uptime = uptime,
                StartTimeError = null,
                WorkingSetError = null,
                PrivateBytesError = null,
            },
        ],
    };
}

public class DeployPathGroupTests
{
    [Fact]
    public void SameSiteIdBecomesOneGroupNamedByTheNewestRow()
    {
        var groups = DeployPathGroups.Group(
        [
            new DeployItem(6, 16, "WordsOnline.IIS.Ops-1818", "_Backend1", @"C:\inetpub\wwwroot\IisOps\IisOps.Web", true, 1),
            new DeployItem(7, 16, "WordsOnline.IisOps.Web", "_Backend1", @"C:\inetpub\wwwroot\IisOps\IisOps.Web", true, 1),
            new DeployItem(8, 4, "Other", "_Web", @"D:\site", false, 1),
        ]);

        var site = Assert.Single(groups, group => group.SiteId == 16);
        Assert.Equal("WordsOnline.IisOps.Web", site.Site);
        Assert.Equal(2, site.Paths.Count);
        Assert.Equal(6, site.Paths[0].Id);
        Assert.Equal(7, site.Paths[1].Id);
        Assert.Equal(4, groups[0].SiteId);
    }
}
