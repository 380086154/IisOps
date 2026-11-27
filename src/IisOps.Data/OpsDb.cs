using Microsoft.EntityFrameworkCore;

namespace IisOps.Data;

public sealed class OpsDb : DbContext
{
    public OpsDb(DbContextOptions<OpsDb> options)
        : base(options)
    {
    }

    public DbSet<UserAccount> Users => Set<UserAccount>();

    public DbSet<SiteDeployPath> DeployPaths => Set<SiteDeployPath>();

    public DbSet<DeploymentRecord> Deployments => Set<DeploymentRecord>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<UserAccount>().HasIndex(user => user.Email).IsUnique();
        modelBuilder.Entity<SiteDeployPath>().HasIndex(path => path.PathKey).IsUnique();
        modelBuilder.Entity<DeploymentRecord>().HasIndex(row => row.CreatedAt);
    }
}

public sealed class UserAccount
{
    public long Id { get; set; }

    public string Email { get; set; } = "";

    public string PasswordHash { get; set; } = "";

    public bool IsAdmin { get; set; }

    public DateTimeOffset CreatedAt { get; set; }
}

public sealed class SiteDeployPath
{
    public long Id { get; set; }

    public string SiteName { get; set; } = "";

    public string SitePath { get; set; } = "";

    public string PathKey { get; set; } = "";

    public string? Frontend { get; set; }

    public string? Backend { get; set; }
}

public sealed class DeploymentRecord
{
    public long Id { get; set; }

    public string? Actor { get; set; }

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
