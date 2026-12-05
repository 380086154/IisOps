using IisOps.Core;
using IisOps.Data;
using Microsoft.Data.Sqlite;
using Xunit;

namespace IisOps.Core.Tests;

public class DeployItemStoreTests
{
    [Fact]
    public void EachTargetIsOneRowAndDefaultsStayOutUntilSaved()
    {
        var folder = Path.Combine(Path.GetTempPath(), "iisops-items-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            var database = OpsDatabase.Open(Path.Combine(folder, "iisops.db"));
            Assert.Empty(database.ForSite(9));

            var saved = database.Save(0, 9, "Demo", new DeployTarget(DeployTargetRules.BackendName, @"D:\api", true, 1));
            Assert.Null(saved.Error);
            var rows = database.ForSite(9);
            Assert.Single(rows);
            Assert.Equal(saved.Id, rows[0].Id);
            Assert.Equal(DeployTargetRules.BackendName, rows[0].Name);
            Assert.Equal(@"D:\api", rows[0].Path);
            Assert.True(rows[0].Restart);
            Assert.Equal(1, rows[0].Sort);

            var added = database.Save(0, 9, "Demo", new DeployTarget("_Api", @"D:\api2", false, 3));
            Assert.Null(added.Error);
            var duplicate = database.Save(added.Id, 9, "Demo", new DeployTarget("Backend", @"D:\other", false, 0));
            Assert.Equal("部署项名称不能重复。", duplicate.Error);
            Assert.Equal(2, database.ForSite(9).Count);

            Assert.True(database.Delete(added.Id));
            var renamed = database.Save(saved.Id, 9, "Demo.Renamed", new DeployTarget("_Api", @"D:\api", true, 2));
            Assert.Null(renamed.Error);
            Assert.Equal(saved.Id, renamed.Id);
            var renamedRow = Assert.Single(database.ForSite(9));
            Assert.Equal("_Api", renamedRow.Name);
            Assert.Equal("Demo.Renamed", renamedRow.SiteName);
            Assert.Equal(2, renamedRow.Sort);

            Assert.True(database.Delete(saved.Id));
            Assert.Empty(database.ForSite(9));

            database.Save(new DeploymentNote("Demo", "start", "", "", true, 0, 0, "user", ["ok"], "Web", SiteId: 9));
            Assert.Equal(9, database.Recent(1)[0].SiteId);

            var frontend = database.Save(0, 9, "Demo", new DeployTarget("_Frontend", @"D:\web", false, 0));
            var backend = database.Save(0, 9, "Demo", new DeployTarget("_Backend", @"D:\api", true, 1));
            Assert.Null(database.Reorder([new TargetOrder(frontend.Id, 1), new TargetOrder(backend.Id, 0)]));
            var ordered = database.ForSite(9);
            Assert.Equal(backend.Id, ordered[0].Id);
            Assert.Equal("_Backend", ordered[0].Name);
            Assert.Equal(@"D:\api", ordered[0].Path);
            Assert.Equal(frontend.Id, ordered[1].Id);
            Assert.Equal("_Frontend", ordered[1].Name);
            Assert.Equal("这些部署项不属于同一个站点。", database.Reorder([new TargetOrder(frontend.Id, 0), new TargetOrder(database.Save(0, 4, "Other", new DeployTarget("_Other", @"D:\x", false, 0)).Id, 1)]));
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            Directory.Delete(folder, true);
        }
    }
}
