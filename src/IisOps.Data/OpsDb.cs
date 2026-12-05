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
        modelBuilder.Entity<SiteDeployPath>().HasIndex(path => new { path.SiteId, path.Name }).IsUnique();
        modelBuilder.Entity<DeploymentRecord>().HasIndex(row => row.CreatedAt);
        modelBuilder.Entity<DeploymentRecord>().Property(row => row.Id).ValueGeneratedNever();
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

    public long SiteId { get; set; }

    public string SiteName { get; set; } = "";

    public string Name { get; set; } = "";

    public string? Path { get; set; }

    public bool Restart { get; set; }

    /// <summary>部署项顺序，值越小越靠前</summary>
    public int Sort { get; set; }

    public DateTimeOffset CreatedAt { get; set; }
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
