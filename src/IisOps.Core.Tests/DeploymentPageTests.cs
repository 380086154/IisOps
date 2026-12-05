using IisOps.Core;
using IisOps.Data;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace IisOps.Core.Tests;

public class DeploymentPageTests
{
    [Fact]
    public void PageReadsOnlyTheRequestedSlice()
    {
        var folder = Path.Combine(Path.GetTempPath(), "iisops-page-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            var database = OpsDatabase.Open(Path.Combine(folder, "iisops.db"));
            for (var index = 1; index <= 8; index++)
            {
                Save(database, index, "old");
            }

            for (var index = 1; index <= 30; index++)
            {
                Save(database, 1_000 + index, "new");
            }

            using (var connection = new SqliteConnection($"Data Source={Path.Combine(folder, "iisops.db")}"))
            {
                connection.Open();
                using var update = connection.CreateCommand();
                update.CommandText = "UPDATE Deployments SET CreatedAt = $time WHERE Id = $id";
                var time = update.Parameters.Add("$time", SqliteType.Text);
                var id = update.Parameters.Add("$id", SqliteType.Integer);
                for (var index = 1; index <= 38; index++)
                {
                    var key = index <= 8 ? index : 1_000 + (index - 8);
                    time.Value = index <= 8
                        ? $"2026-02-01 00:00:{index:00}.0000000+00:00"
                        : $"2026-01-01 00:00:{index - 8:00}.0000000+00:00";
                    id.Value = key;
                    update.ExecuteNonQuery();
                }
            }

            var first = database.Page(0, 20);
            var middle = database.Page(20, 10);
            var tail = database.Page(30, 10);

            Assert.Equal(38, first.Total);
            Assert.Equal(1_030, first.MaxId);
            Assert.Equal(20, first.Items.Count);
            Assert.Equal(1_030, first.Items[0].Id);
            Assert.Equal(1_011, first.Items[^1].Id);
            Assert.Equal([1_010L, 1_009L, 1_008L, 1_007L, 1_006L, 1_005L, 1_004L, 1_003L, 1_002L, 1_001L], middle.Items.Select(item => item.Id).ToArray());
            Assert.Equal([8L, 7L, 6L, 5L, 4L, 3L, 2L, 1L], tail.Items.Select(item => item.Id).ToArray());

            var options = new DbContextOptionsBuilder<OpsDb>().UseSqlite($"Data Source={Path.Combine(folder, "iisops.db")}").Options;
            using var check = new OpsDb(options);
            var sql = check.Deployments.AsNoTracking().OrderByDescending(item => item.Id).Skip(20).Take(10).ToQueryString();
            Assert.Contains("ORDER BY \"d\".\"Id\" DESC", sql, StringComparison.Ordinal);
            Assert.Contains("LIMIT", sql, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("OFFSET", sql, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            Directory.Delete(folder, true);
        }
    }

    private static void Save(OpsDatabase database, long id, string site)
    {
        database.Save(new DeploymentNote(site, "backend", "dest", "archive", true, 1, 1, "user", ["日志"], "Web", id));
    }
}
