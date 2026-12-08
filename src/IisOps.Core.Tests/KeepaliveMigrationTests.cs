using IisOps.Data;
using Microsoft.Data.Sqlite;
using Xunit;

namespace IisOps.Core.Tests;

public class KeepaliveMigrationTests
{
    [Fact]
    public void ExistingDatabaseReceivesTheTablesEfQueries()
    {
        var folder = Path.Combine(Path.GetTempPath(), "iisops-keepalive-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        var file = Path.Combine(folder, "iisops.db");
        try
        {
            OpsDatabase.Open(file);
            using (var connection = new SqliteConnection($"Data Source={file}"))
            {
                connection.Open();
                using var command = connection.CreateCommand();
                command.CommandText = """
                    DROP TABLE IF EXISTS "KeepaliveOptions";
                    DROP TABLE IF EXISTS "KeepalivePaths";
                    DROP TABLE IF EXISTS "KeepalivePins";
                    """;
                command.ExecuteNonQuery();
            }

            var database = OpsDatabase.Open(file);
            var saved = database.ReadKeepalive();
            Assert.True(saved.Enabled);
            Assert.Equal(600, saved.IntervalSeconds);
            Assert.Contains("/api/HealthCheck", saved.Paths);
        }
        finally
        {
            try
            {
                Directory.Delete(folder, recursive: true);
            }
            catch (IOException)
            {
            }
        }
    }
}
