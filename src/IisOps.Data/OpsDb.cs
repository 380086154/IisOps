using IisOps.Core;
using Microsoft.EntityFrameworkCore;

namespace IisOps.Data;

public sealed partial class OpsDb : DbContext
{
    public OpsDb(DbContextOptions<OpsDb> options)
        : base(options)
    {
    }

    public DbSet<UserAccount> Users => Set<UserAccount>();

    public DbSet<SiteDeployPath> DeployPaths => Set<SiteDeployPath>();

    public DbSet<DeploymentRecord> Deployments => Set<DeploymentRecord>();

    public DbSet<KeepaliveOption> KeepaliveOptions => Set<KeepaliveOption>();

    public DbSet<KeepalivePathRow> KeepalivePaths => Set<KeepalivePathRow>();

    public DbSet<KeepalivePinRow> KeepalivePins => Set<KeepalivePinRow>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<UserAccount>().HasIndex(user => user.Email).IsUnique();
        modelBuilder.Entity<SiteDeployPath>().HasIndex(path => new { path.SiteId, path.Name }).IsUnique();
        modelBuilder.Entity<DeploymentRecord>().HasIndex(row => row.CreatedAt);
        modelBuilder.Entity<DeploymentRecord>().Property(row => row.Id).ValueGeneratedNever();
        modelBuilder.Entity<KeepalivePinRow>().HasIndex(pin => new { pin.SiteId, pin.AppPath }).IsUnique();
    }
}

public sealed class UserAccount
{
    public long Id { get; set; }

    public string Email { get; set; } = "";

    public string PasswordHash { get; set; } = "";

    public bool IsAdmin { get; set; }

    public string? Language { get; set; }

    public string? TimeZone { get; set; }

    public bool IsBuiltIn { get; set; }

    public bool IsDisabled { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public string? CreatedBy { get; set; }

    public string? ModifiedBy { get; set; }

    public DateTimeOffset? ModifiedAt { get; set; }
}

public sealed class KeepaliveOption
{
    public long Id { get; set; }

    public bool Enabled { get; set; } = true;

    public int IntervalSeconds { get; set; } = KeepaliveRules.DefaultIntervalSeconds;
}

public sealed class KeepalivePathRow
{
    public long Id { get; set; }

    public string Path { get; set; } = "";

    public int Sort { get; set; }
}

public sealed class KeepalivePinRow
{
    public long Id { get; set; }

    public long SiteId { get; set; }

    public string AppPath { get; set; } = "/";

    public string? Probe { get; set; }

    /// <summary>激活请求实际打到的地址：127.0.0.1 或本机 IP。为空时按 127.0.0.1 处理。</summary>
    public string? Via { get; set; }

    public bool Identified { get; set; }

    public int? IntervalSeconds { get; set; }

    public DateTimeOffset? NextDue { get; set; }
}

public sealed class SiteDeployPath
{
    public long Id { get; set; }

    public long SiteId { get; set; }

    public string SiteName { get; set; } = "";

    public string Name { get; set; } = "";

    public string? Path { get; set; }

    public bool Restart { get; set; }

    /// <summary>部署项顺序，值越小越靠前</summary>
    public int Sort { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    /// <summary>自动更新版本号规则</summary>
    public string? VersionRule { get; set; }
}

public sealed class DeploymentRecord
{
    public long Id { get; set; }

    public string? Actor { get; set; }

    public string? Terminal { get; set; }

    public long SiteId { get; set; }

    public string SiteName { get; set; } = "";

    public string Target { get; set; } = "";

    public string Destination { get; set; } = "";

    public string Archive { get; set; } = "";

    public bool Succeeded { get; set; }

    public int FileCount { get; set; }

    public double Seconds { get; set; }

    public string LogFile { get; set; } = "";

    public DateTimeOffset CreatedAt { get; set; }    
}
