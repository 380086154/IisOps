namespace IisOps.Core;

/// <summary>IisOps.Service 的 SignalR 集线器名称与方法名。Web 和 Service 共用，避免两边字符串不一致。</summary>
public static class ServiceHub
{
    public const string Path = "/hubs/iis";

    public const string KeyHeader = "X-IisOps-Key";

    public const string TerminalHeader = "X-IisOps-Terminal";

    public const string Hello = nameof(Hello);

    public const string Snapshot = nameof(Snapshot);

    public const string ReadStatus = nameof(ReadStatus);

    public const string ReadDeployPaths = nameof(ReadDeployPaths);

    public const string Start = nameof(Start);

    public const string Stop = nameof(Stop);

    public const string Restart = nameof(Restart);

    public const string ResolveSite = nameof(ResolveSite);

    public const string Inspect = nameof(Inspect);

    public const string RootPath = nameof(RootPath);

    public const string SiteNames = nameof(SiteNames);

    public const string DeployPath = nameof(DeployPath);

    public const string SetDeployPath = nameof(SetDeployPath);

    public const string DeployPaths = nameof(DeployPaths);

    public const string SiteId = nameof(SiteId);

    public const string Targets = nameof(Targets);

    public const string SaveTarget = nameof(SaveTarget);

    public const string ReorderTargets = nameof(ReorderTargets);

    public const string DeleteTarget = nameof(DeleteTarget);

    public const string Deploy = nameof(Deploy);

    public const string Deployments = nameof(Deployments);

    public const string Redeploy = nameof(Redeploy);

    public const string Transcript = nameof(Transcript);

    public const string Login = nameof(Login);

    public const string Users = nameof(Users);

    public const string CreateUser = nameof(CreateUser);
}

public sealed record ServiceInfo(string Version, string MachineName, DateTimeOffset StartedAt);

public sealed record SnapshotResult(IisSnapshot? Snapshot, bool Stale, IisFailure? Error);

public static class TerminalKind
{
    public const string Web = "Web";

    public const string Desktop = "Desktop";
}

public sealed record DeployRequest(
    string Site,
    string Archive,
    string? Target,
    string? Destination,
    bool WarnDll,
    string? Actor,
    string? Terminal = null,
    IReadOnlyList<DeployFile>? Files = null,
    long Id = 0);

public sealed record DeployEvent(string Line, bool Replace);

public sealed record LoginResult(bool Ok, bool Admin);

public sealed record UserRow(long Id, string Email, bool Admin);

public sealed record CreateUserResult(bool Ok, string? Error);

public sealed record UploadTicket(string Id, int ChunkBytes, int Chunks);
