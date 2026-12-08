using System.Data;
using IisOps.Core;
using Microsoft.EntityFrameworkCore;

namespace IisOps.Data;

public sealed partial class OpsDatabase : IDeployPathStore, IDeploymentStore
{
    private readonly string _file;
    private readonly string _logRoot;
    private readonly object _gate = new();

    private OpsDatabase(string file, string logRoot)
    {
        _file = file;
        _logRoot = logRoot;
    }

    public static string DefaultFile => AppPaths.DatabaseFile;

    public static OpsDatabase Open(string? file = null)
    {
        var path = file ?? DefaultFile;
        var directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var store = new OpsDatabase(path, Path.Combine(directory ?? Path.GetTempPath(), "deploy-logs"));
        Directory.CreateDirectory(store._logRoot);
        store.Use(db => db.Database.EnsureCreated());
        store.Migrate();
        store.EnsureAdmin();
        return store;
    }

    public string? InitialAdminFile { get; private set; }

    public IReadOnlyList<DeployItem> All()
    {
        lock (_gate)
        {
            return QuerySiteDeployPath(query => query
                .OrderBy(item => item.SiteName)
                .OrderBy(item => item.Sort)
                .ThenBy(item => item.Id));
        }
    }

    private IReadOnlyList<DeployItem> QuerySiteDeployPath(Func<IQueryable<SiteDeployPath>, IOrderedQueryable<SiteDeployPath>> query)
    {
        return Use(db => query(db.DeployPaths.AsNoTracking())
            .Select(item => new DeployItem(
                item.Id,
                item.SiteId,
                item.SiteName,
                item.Name,
                item.Path,
                item.Restart,
                item.Sort))
            .ToArray());
    }

    public IReadOnlyList<DeployItem> ForSite(long siteId)
    {
        lock (_gate)
        {
            return QuerySiteDeployPath(query => query
                .Where(item => item.SiteId == siteId)
                .OrderBy(item => item.Sort)
                .ThenBy(item => item.Id));
        }
    }

    public DeployItem? FindItem(long id)
    {
        lock (_gate)
        {
            return Use(db => db.DeployPaths.AsNoTracking()
                .Where(item => item.Id == id)
                .Select(item => new DeployItem(item.Id, item.SiteId, item.SiteName, item.Name, item.Path, item.Restart, item.Sort))
                .FirstOrDefault());
        }
    }

    public TargetSave Save(long id, long siteId, string siteName, DeployTarget target)
    {
        if (!DeployTargetRules.TryOne(target, out var cleaned, out var error))
        {
            return new TargetSave(0, error);
        }

        if (id == 0 && siteId == 0)
        {
            return new TargetSave(0, "找不到这个站点。");
        }

        lock (_gate)
        {
            return Use(db =>
            {
                var row = id > 0 ? db.DeployPaths.FirstOrDefault(item => item.Id == id) : null;
                if (id > 0 && row is null)
                {
                    return new TargetSave(0, "没有这条部署项。");
                }

                if (row is not null)
                {
                    if (siteId != 0 && row.SiteId != siteId)
                    {
                        return new TargetSave(0, "没有这条部署项。");
                    }

                    siteId = row.SiteId;
                }

                var taken = db.DeployPaths.Where(item => item.SiteId == siteId).AsEnumerable()
                    .Any(item => item.Id != (row?.Id ?? 0) && DeployTargetRules.Same(item.Name, cleaned.Name));
                if (taken)
                {
                    return new TargetSave(0, "部署项名称不能重复。");
                }

                if (row is null)
                {
                    row = new SiteDeployPath { CreatedAt = DateTimeOffset.Now };
                    db.DeployPaths.Add(row);
                }

                row.SiteId = siteId;
                row.SiteName = siteName;
                row.Name = cleaned.Name;
                row.Path = cleaned.Path;
                row.Restart = cleaned.Restart;
                row.Sort = cleaned.Sort;
                db.SaveChanges();
                return new TargetSave(row.Id, null);
            });
        }
    }

    public string? Reorder(IReadOnlyList<TargetOrder> items)
    {
        if (items is null || items.Count == 0)
        {
            return null;
        }

        if (items.Any(item => item.Id <= 0) || items.Select(item => item.Id).Distinct().Count() != items.Count)
        {
            return "没有这条部署项。";
        }

        lock (_gate)
        {
            return Use(db =>
            {
                var ids = items.Select(item => item.Id).ToArray();
                var rows = db.DeployPaths.Where(item => ids.Contains(item.Id)).ToList();
                if (rows.Count != items.Count)
                {
                    return "没有这条部署项。";
                }

                var siteId = rows[0].SiteId;
                if (rows.Any(item => item.SiteId != siteId))
                {
                    return "这些部署项不属于同一个站点。";
                }

                foreach (var order in items)
                {
                    rows.First(item => item.Id == order.Id).Sort = order.Sort;
                }

                db.SaveChanges();
                return null;
            });
        }
    }

    public bool Delete(long id)
    {
        lock (_gate)
        {
            return Use(db =>
            {
                var row = db.DeployPaths.FirstOrDefault(item => item.Id == id);
                if (row is null)
                {
                    return false;
                }

                db.DeployPaths.Remove(row);
                db.SaveChanges();
                return true;
            });
        }
    }

    public void Save(DeploymentNote note)
    {
        lock (_gate)
        {
            Use(db =>
            {
                var existing = note.Append && note.Id > 0
                    ? db.Deployments.FirstOrDefault(item => item.Id == note.Id)
                    : null;

                var id = existing?.Id ?? (note.Id > 0 ? note.Id : Snowflake.Next());
                var now = DateTimeOffset.UtcNow;

                var record = existing ?? new DeploymentRecord
                {
                    Id = id,
                    Target = note.Target,
                    Destination = note.Destination,
                    Archive = note.Archive,
                };

                if (existing is not null && !string.IsNullOrWhiteSpace(existing.LogFile))
                {
                    AppendLog(existing.LogFile, note.Lines);
                }
                else
                {
                    var relative = Path.Combine(now.ToString("yyyyMM"), $"{id}-{note.IdSafe()}.log");
                    WriteLog(relative, note.Lines);
                    record.LogFile = relative;
                }

                record.Actor = note.Actor;
                record.Terminal = note.Terminal;
                record.SiteId = note.SiteId;
                record.SiteName = note.SiteName;
                record.Succeeded = note.Succeeded;
                record.FileCount = note.FileCount;
                record.Seconds = note.Seconds;
                record.CreatedAt = now;

                if (existing is null)
                    db.Deployments.Add(record);

                db.SaveChanges();
                return 0;
            });
        }
    }

    public (DeploymentRow Row, string LogFile)? Find(long id)
    {
        lock (_gate)
        {
            return Use(db =>
            {
                var item = db.Deployments.FirstOrDefault(row => row.Id == id);
                if (item is null)
                {
                    return ((DeploymentRow Row, string LogFile)?)null;
                }

                return (new DeploymentRow(item.Id, item.Actor, item.SiteName, item.Target, item.Destination, item.Archive, item.Succeeded, item.FileCount, item.Seconds, item.CreatedAt, item.Terminal, item.SiteId), item.LogFile);
            });
        }
    }

    public IReadOnlyList<DeploymentRow> Recent(int take) => Page(0, take).Items;

    public DeploymentRow? Latest(long siteId, string? siteName)
    {
        lock (_gate)
        {
            return Use(db =>
            {
                // 站点编号对得上就用编号。旧记录没有编号时，再按站点名称取最近一条。
                DeploymentRecord? item = null;
                if (siteId > 0)
                {
                    item = db.Deployments.AsNoTracking()
                        .Where(row => row.SiteId == siteId)
                        .OrderByDescending(row => row.Id)
                        .FirstOrDefault();
                }

                if (item is null && !string.IsNullOrWhiteSpace(siteName))
                {
                    item = db.Deployments.AsNoTracking()
                        .Where(row => row.SiteName == siteName)
                        .OrderByDescending(row => row.Id)
                        .FirstOrDefault();
                }

                return item is null ? null : ToRow(item);
            });
        }
    }

    private static DeploymentRow ToRow(DeploymentRecord item) =>
        new(item.Id, item.Actor, item.SiteName, item.Target, item.Destination, item.Archive, item.Succeeded, item.FileCount, item.Seconds, item.CreatedAt, item.Terminal, item.SiteId);

    public DeploymentPage Page(int skip, int take)
    {
        lock (_gate)
        {
            var limit = Math.Clamp(take, 1, 500);
            var start = Math.Max(skip, 0);
            return Use(db =>
            {
                var total = db.Deployments.Count();
                var max = db.Deployments.Max(item => (long?)item.Id) ?? 0;
                var items = db.Deployments.AsNoTracking()
                    .OrderByDescending(item => item.Id)
                    .Skip(start)
                    .Take(limit)
                    .Select(item => new DeploymentRow(item.Id, item.Actor, item.SiteName, item.Target, item.Destination, item.Archive, item.Succeeded, item.FileCount, item.Seconds, item.CreatedAt, item.Terminal, item.SiteId))
                    .ToArray();
                return new DeploymentPage(items, total, max);
            });
        }
    }

    public string? ReadTranscript(long id)
    {
        lock (_gate)
        {
            var relative = Use(db => db.Deployments.Where(item => item.Id == id).Select(item => item.LogFile).FirstOrDefault());
            if (string.IsNullOrWhiteSpace(relative))
            {
                return null;
            }

            var full = Path.GetFullPath(Path.Combine(_logRoot, relative));
            var root = Path.GetFullPath(_logRoot) + Path.DirectorySeparatorChar;
            if (!full.StartsWith(root, StringComparison.OrdinalIgnoreCase) || !File.Exists(full))
            {
                return null;
            }

            return File.ReadAllText(full);
        }
    }

    private void WriteLog(string relative, IReadOnlyList<string> lines)
    {
        var full = Path.Combine(_logRoot, relative);
        var folder = Path.GetDirectoryName(full);
        if (!string.IsNullOrEmpty(folder))
        {
            Directory.CreateDirectory(folder);
        }

        File.WriteAllLines(full, lines);
    }

    private void AppendLog(string relative, IReadOnlyList<string> lines)
    {
        var full = Path.GetFullPath(Path.Combine(_logRoot, relative));
        var root = Path.GetFullPath(_logRoot) + Path.DirectorySeparatorChar;
        if (!full.StartsWith(root, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        var folder = Path.GetDirectoryName(full);
        if (!string.IsNullOrEmpty(folder))
        {
            Directory.CreateDirectory(folder);
        }

        var body = string.Join(Environment.NewLine, lines);
        var separator = File.Exists(full) && new FileInfo(full).Length > 0
            ? Environment.NewLine + new string('-', 40) + Environment.NewLine + Environment.NewLine
            : "";
        File.AppendAllText(full, separator + body + Environment.NewLine);
    }

    public LoginResult Login(string email, string password) => LoginAccount(email, password);

    public bool IsAdmin(string email)
    {
        lock (_gate)
        {
            return Use(db => db.Users.Any(user => user.Email == email && user.IsAdmin));
        }
    }

    private void Migrate()
    {
        lock (_gate)
        {
            Use(db =>
            {
                var connection = db.Database.GetDbConnection();
                var openedHere = connection.State != ConnectionState.Open;
                if (openedHere)
                {
                    connection.Open();
                }

                try
                {
                    EnsureColumn(connection, db, typeof(DeploymentRecord), "Terminal", "TEXT");
                    EnsureColumn(connection, db, typeof(UserAccount), "IsBuiltIn", "INTEGER NOT NULL DEFAULT 0");
                    EnsureColumn(connection, db, typeof(UserAccount), "IsDisabled", "INTEGER NOT NULL DEFAULT 0");
                    EnsureColumn(connection, db, typeof(UserAccount), "CreatedBy", "TEXT");
                    EnsureColumn(connection, db, typeof(UserAccount), "ModifiedBy", "TEXT");
                    EnsureColumn(connection, db, typeof(UserAccount), "ModifiedAt", "TEXT");
                    EnsureColumn(connection, db, typeof(UserAccount), "Language", "TEXT");
                    EnsureColumn(connection, db, typeof(UserAccount), "TimeZone", "TEXT");
                    EnsureKeepalive(connection, db);
                }
                finally
                {
                    if (openedHere)
                    {
                        connection.Close();
                    }
                }

                return 0;
            });
            SeedKeepalive();
            MarkBuiltIn();
        }
    }

    private static void EnsureColumn(System.Data.Common.DbConnection connection, OpsDb db, Type entity, string column, string type)
    {
        var table = db.Model.FindEntityType(entity)?.GetTableName();
        if (string.IsNullOrEmpty(table) || table.Any(ch => !char.IsAsciiLetterOrDigit(ch) && ch != '_'))
        {
            return;
        }

        using var check = connection.CreateCommand();
        check.CommandText = $"SELECT COUNT(*) FROM pragma_table_info('{table}') WHERE name = '{column}'";
        var exists = Convert.ToInt32(check.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture) > 0;
        if (exists) return;

        using var alter = connection.CreateCommand();
        alter.CommandText = $"ALTER TABLE \"{table}\" ADD COLUMN \"{column}\" {type}";
        alter.ExecuteNonQuery();
    }

    private void EnsureAdmin()
    {
        lock (_gate)
        {
            Use(db =>
            {
                if (db.Users.Any())
                {
                    return 0;
                }

                var email = Environment.GetEnvironmentVariable("IISOPS_ADMIN_EMAIL");
                var password = Environment.GetEnvironmentVariable("IISOPS_ADMIN_PASSWORD");
                if (string.IsNullOrWhiteSpace(email) || !email.Contains('@'))
                {
                    email = "admin@localhost";
                }

                var generated = false;
                if (string.IsNullOrWhiteSpace(password) || password.Length < 8)
                {
                    password = Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(9));
                    generated = true;
                }

                db.Users.Add(new UserAccount
                {
                    Email = email.Trim(),
                    PasswordHash = PasswordHasher.Hash(password),
                    IsAdmin = true,
                    IsBuiltIn = true,
                    CreatedAt = DateTimeOffset.UtcNow,
                });
                db.SaveChanges();
                if (generated)
                {
                    var note = Path.Combine(Path.GetDirectoryName(_file) ?? Path.GetTempPath(), "initial-admin.txt");
                    File.WriteAllText(note, email.Trim() + Environment.NewLine + password);
                    InitialAdminFile = note;
                }

                return 0;
            });
        }
    }

    private T Use<T>(Func<OpsDb, T> work)
    {
        var options = new DbContextOptionsBuilder<OpsDb>().UseSqlite($"Data Source={_file}").Options;
        using var db = new OpsDb(options);
        return work(db);
    }
}

internal static class DeploymentNames
{
    public static string IdSafe(this DeploymentNote note)
    {
        var chars = note.SiteName.Where(ch => char.IsAsciiLetterOrDigit(ch) || ch is '-' or '_').Take(24).ToArray();
        return chars.Length == 0 ? "site" : new string(chars);
    }
}
