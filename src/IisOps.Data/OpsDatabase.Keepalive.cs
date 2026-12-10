using IisOps.Core;
using Microsoft.EntityFrameworkCore;

namespace IisOps.Data;

public sealed partial class OpsDatabase
{
    public (bool Enabled, int IntervalSeconds, IReadOnlyList<string> Paths, IReadOnlyList<KeepalivePinState> Pins) ReadKeepalive()
    {
        lock (_gate)
        {
            return Use(db =>
            {
                var option = db.KeepaliveOptions.OrderBy(item => item.Id).FirstOrDefault();
                var paths = db.KeepalivePaths.OrderBy(item => item.Sort).ThenBy(item => item.Id).Select(item => item.Path).ToArray();
                var pins = db.KeepalivePins
                    .AsEnumerable()
                    .Select(item => new KeepalivePinState(item.SiteId, item.AppPath, item.Probe, item.Identified, item.IntervalSeconds, item.NextDue, item.Via))
                    .ToArray();
                return (
                    option?.Enabled ?? true,
                    option?.IntervalSeconds ?? KeepaliveRules.DefaultIntervalSeconds,
                    (IReadOnlyList<string>)paths,
                    (IReadOnlyList<KeepalivePinState>)pins);
            });
        }
    }

    public void SaveKeepaliveEnabled(bool enabled)
    {
        lock (_gate)
        {
            Use(db =>
            {
                var option = RequireOption(db);
                option.Enabled = enabled;
                db.SaveChanges();
                return 0;
            });
        }
    }

    public bool SaveKeepalivePaths(IReadOnlyList<string> paths)
    {
        var cleaned = new List<string>();
        foreach (var path in paths)
        {
            var normal = KeepaliveRules.NormalizePath(path);
            if (normal is null || normal == "/")
            {
                return false;
            }

            if (!cleaned.Contains(normal, StringComparer.OrdinalIgnoreCase))
            {
                cleaned.Add(normal);
            }
        }

        lock (_gate)
        {
            Use(db =>
            {
                db.KeepalivePaths.RemoveRange(db.KeepalivePaths);
                var sort = 0;
                foreach (var path in cleaned)
                {
                    db.KeepalivePaths.Add(new KeepalivePathRow { Path = path, Sort = sort++ });
                }

                db.SaveChanges();
                return 0;
            });
        }

        return true;
    }

    public void SaveKeepalivePin(KeepalivePinState pin)
    {
        lock (_gate)
        {
            Use(db =>
            {
                var row = db.KeepalivePins.FirstOrDefault(item => item.SiteId == pin.SiteId && item.AppPath == pin.AppPath);
                if (row is null)
                {
                    row = new KeepalivePinRow { SiteId = pin.SiteId, AppPath = pin.AppPath };
                    db.KeepalivePins.Add(row);
                }

                row.Probe = pin.Probe;
                row.Via = pin.Via;
                row.Identified = pin.Identified;
                row.IntervalSeconds = pin.IntervalSeconds;
                row.NextDue = pin.NextDue;
                db.SaveChanges();
                return 0;
            });
        }
    }

    public bool SaveKeepaliveInterval(long siteId, string appPath, int? seconds)
    {
        if (seconds is < 30 or > 86400)
        {
            return false;
        }

        lock (_gate)
        {
            Use(db =>
            {
                var row = db.KeepalivePins.FirstOrDefault(item => item.SiteId == siteId && item.AppPath == appPath);
                if (row is null)
                {
                    row = new KeepalivePinRow { SiteId = siteId, AppPath = appPath };
                    db.KeepalivePins.Add(row);
                }

                row.IntervalSeconds = seconds;
                db.SaveChanges();
                return 0;
            });
        }

        return true;
    }

    private void SeedKeepalive()
    {
        Use(db =>
        {
            if (!db.KeepaliveOptions.Any())
            {
                db.KeepaliveOptions.Add(new KeepaliveOption());
            }

            if (!db.KeepalivePaths.Any())
            {
                var sort = 0;
                foreach (var path in KeepaliveRules.DefaultPaths)
                {
                    db.KeepalivePaths.Add(new KeepalivePathRow { Path = path, Sort = sort++ });
                }
            }

            db.SaveChanges();
            return 0;
        });
    }

    private static void EnsureKeepalive(System.Data.Common.DbConnection connection, OpsDb db)
    {
        var options = TableName(db, typeof(KeepaliveOption));
        var paths = TableName(db, typeof(KeepalivePathRow));
        var pins = TableName(db, typeof(KeepalivePinRow));
        if (options is null || paths is null || pins is null)
        {
            return;
        }

        foreach (var obsolete in new[] { "KeepaliveOption", "KeepalivePathRow", "KeepalivePinRow" })
        {
            if (obsolete == options || obsolete == paths || obsolete == pins)
            {
                continue;
            }

            Execute(connection, $"DROP TABLE IF EXISTS \"{obsolete}\";");
        }

        Execute(connection, $"""
            CREATE TABLE IF NOT EXISTS "{options}" (
                "Id" INTEGER NOT NULL CONSTRAINT "PK_{options}" PRIMARY KEY AUTOINCREMENT,
                "Enabled" INTEGER NOT NULL,
                "IntervalSeconds" INTEGER NOT NULL
            );
            """);
        Execute(connection, $"""
            CREATE TABLE IF NOT EXISTS "{paths}" (
                "Id" INTEGER NOT NULL CONSTRAINT "PK_{paths}" PRIMARY KEY AUTOINCREMENT,
                "Path" TEXT NOT NULL,
                "Sort" INTEGER NOT NULL
            );
            """);
        Execute(connection, $"""
            CREATE TABLE IF NOT EXISTS "{pins}" (
                "Id" INTEGER NOT NULL CONSTRAINT "PK_{pins}" PRIMARY KEY AUTOINCREMENT,
                "SiteId" INTEGER NOT NULL,
                "AppPath" TEXT NOT NULL,
                "Probe" TEXT NULL,
                "Identified" INTEGER NOT NULL,
                "IntervalSeconds" INTEGER NULL,
                "NextDue" TEXT NULL
            );
            """);
        Execute(connection, $"""CREATE UNIQUE INDEX IF NOT EXISTS "IX_KeepalivePinRow_SiteId_AppPath" ON "{pins}" ("SiteId", "AppPath");""");
    }

    private static string? TableName(OpsDb db, Type entity)
    {
        var table = db.Model.FindEntityType(entity)?.GetTableName();
        return string.IsNullOrEmpty(table) || table.Any(ch => !char.IsAsciiLetterOrDigit(ch) && ch != '_')
            ? null
            : table;
    }

    private static void Execute(System.Data.Common.DbConnection connection, string sql)
    {
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }

    private static KeepaliveOption RequireOption(OpsDb db)
    {
        var option = db.KeepaliveOptions.OrderBy(item => item.Id).FirstOrDefault();
        if (option is not null)
        {
            return option;
        }

        option = new KeepaliveOption();
        db.KeepaliveOptions.Add(option);
        return option;
    }
}
