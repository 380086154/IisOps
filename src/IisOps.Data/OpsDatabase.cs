using IisOps.Core;
using Microsoft.EntityFrameworkCore;

namespace IisOps.Data;

public sealed class OpsDatabase : IDeployPathStore, IDeploymentStore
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
        store.EnsureAdmin();
        return store;
    }

    public string? InitialAdminFile { get; private set; }

    public string? Get(string siteName, string? sitePath, bool frontend)
    {
        lock (_gate)
        {
            return Use(db =>
            {
                var key = DeployPathKey.Create(siteName, sitePath);
                var row = db.DeployPaths.FirstOrDefault(item => item.PathKey == key)
                    ?? db.DeployPaths.ToList().FirstOrDefault(item => item.SitePath.Length == 0 && item.SiteName.EqualsIgnoreCase(siteName));
                var path = row is null ? null : frontend ? row.Frontend : row.Backend;
                return string.IsNullOrWhiteSpace(path) ? null : path;
            });
        }
    }

    public void Set(string siteName, string? sitePath, bool frontend, string path)
    {
        lock (_gate)
        {
            Use(db =>
            {
                var key = DeployPathKey.Create(siteName, sitePath);
                var row = db.DeployPaths.FirstOrDefault(item => item.PathKey == key);
                if (row is null)
                {
                    row = new SiteDeployPath { PathKey = key };
                    db.DeployPaths.Add(row);
                }

                row.SiteName = siteName;
                row.SitePath = DeployPathKey.Normalize(sitePath);
                if (frontend)
                {
                    row.Frontend = path;
                }
                else
                {
                    row.Backend = path;
                }

                db.SaveChanges();
                return 0;
            });
        }
    }

    public IReadOnlyList<DeployPathEntry> All()
    {
        lock (_gate)
        {
            return Use(db => db.DeployPaths
                .OrderBy(item => item.SiteName)
                .Select(item => new DeployPathEntry(item.SiteName, item.SitePath, item.PathKey, item.Frontend, item.Backend))
                .ToArray());
        }
    }

    public void Save(DeploymentNote note)
    {
        lock (_gate)
        {
            var name = $"{DateTime.Now:yyyyMMddHHmmss}-{note.IdSafe()}-{Guid.NewGuid().ToString("N")[..8]}.log";
            var relative = Path.Combine(DateTime.Now.ToString("yyyyMM"), name);
            var full = Path.Combine(_logRoot, relative);
            var folder = Path.GetDirectoryName(full);
            if (!string.IsNullOrEmpty(folder))
            {
                var existing = note.Append && note.Id > 0
                    ? db.Deployments.FirstOrDefault(item => item.Id == note.Id)
                    : null;

                var id = existing?.Id ?? (note.Id > 0 ? note.Id : Snowflake.Next());
                var now = DateTimeOffset.Now;

            File.WriteAllLines(full, note.Lines);
            Use(db =>
            {
                db.Deployments.Add(new DeploymentRecord
                {
                    Actor = note.Actor,
                    SiteName = note.SiteName,
                    Target = note.Target,
                    Destination = note.Destination,
                    Archive = note.Archive,
                    Succeeded = note.Succeeded,
                    FileCount = note.FileCount,
                    Seconds = note.Seconds,
                    LogFile = relative,
                    CreatedAt = DateTimeOffset.Now,
                });
                db.SaveChanges();
                return 0;
            });
        }
    }

    public IReadOnlyList<DeploymentRow> Recent(int take)
    {
        lock (_gate)
        {
            return Use(db => db.Deployments
                .OrderByDescending(item => item.Id)
                .Take(Math.Clamp(take, 1, 500))
                .Select(item => new DeploymentRow(item.Id, item.Actor, item.SiteName, item.Target, item.Destination, item.Archive, item.Succeeded, item.FileCount, item.Seconds, item.CreatedAt))
                .ToArray());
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

    public bool TryLogin(string email, string password, out bool admin)
    {
        lock (_gate)
        {
            var row = Use(db => db.Users.FirstOrDefault(user => user.Email == email.Trim()));
            admin = row?.IsAdmin == true;
            return row is not null && PasswordHasher.Verify(password, row.PasswordHash);
        }
    }

    public IReadOnlyList<(long Id, string Email, bool IsAdmin)> Users()
    {
        lock (_gate)
        {
            return Use(db => db.Users.OrderBy(user => user.Email).Select(user => new ValueTuple<long, string, bool>(user.Id, user.Email, user.IsAdmin)).ToArray());
        }
    }

    public bool TryCreateUser(string email, string password, bool admin, out string error)
    {
        error = "";
        var address = email.Trim();
        if (address.Length == 0 || !address.Contains('@') || password.Length < 8)
        {
            error = "邮箱需要包含 @，密码至少 8 位。";
            return false;
        }

        var failure = "";
        var created = false;
        lock (_gate)
        {
            created = Use(db =>
            {
                if (db.Users.Any(user => user.Email == address))
                {
                    failure = "这个邮箱已经有帐号。";
                    return false;
                }

                db.Users.Add(new UserAccount
                {
                    Email = address,
                    PasswordHash = PasswordHasher.Hash(password),
                    IsAdmin = admin,
                    CreatedAt = DateTimeOffset.Now,
                });
                db.SaveChanges();
                return true;
            });
        }

        error = failure;
        return created;
    }

    public bool IsAdmin(string email)
    {
        lock (_gate)
        {
            return Use(db => db.Users.Any(user => user.Email == email && user.IsAdmin));
        }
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
                    CreatedAt = DateTimeOffset.Now,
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
