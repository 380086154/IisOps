using IisOps.Core;

namespace IisOps.Web;

/// <summary>IisOps.Service 集线器方法的强类型包装。</summary>
public sealed class IisService
{
    private readonly ServiceClient _client;

    public IisService(ServiceClient client)
    {
        _client = client;
    }

    public ServiceClient Client => _client;

    public Task<ServiceInfo> HelloAsync(CancellationToken ct) => _client.InvokeAsync<ServiceInfo>(ServiceHub.Hello, [], ct);

    public Task<SnapshotResult> SnapshotAsync(bool force, double? maxAgeSeconds, CancellationToken ct) =>
        _client.InvokeAsync<SnapshotResult>(ServiceHub.Snapshot, [force, maxAgeSeconds], ct);

    public Task<StatusFeed> ReadStatusAsync(bool full, long since, CancellationToken ct) =>
        _client.InvokeAsync<StatusFeed>(ServiceHub.ReadStatus, [full, since], ct);

    public Task<DeployPathFeed> ReadDeployPathsAsync(bool full, long since, CancellationToken ct) =>
        _client.InvokeAsync<DeployPathFeed>(ServiceHub.ReadDeployPaths, [full, since], ct);

    public Task<SiteChange> ChangeAsync(string action, string site, string? actor, string? terminal, CancellationToken ct)
    {
        var method = action switch
        {
            "start" => ServiceHub.Start,
            "stop" => ServiceHub.Stop,
            _ => ServiceHub.Restart,
        };
        return _client.InvokeAsync<SiteChange>(method, [site, actor, terminal], ct);
    }

    public Task<string> ResolveSiteAsync(string nameOrId, CancellationToken ct) =>
        _client.InvokeAsync<string>(ServiceHub.ResolveSite, [nameOrId], ct);

    public Task<IReadOnlyList<string>> InspectAsync(string site, CancellationToken ct) =>
        _client.InvokeAsync<IReadOnlyList<string>>(ServiceHub.Inspect, [site], ct);

    public Task<string?> RootPathAsync(string site, CancellationToken ct) =>
        _client.InvokeAsync<string?>(ServiceHub.RootPath, [site], ct);

    public Task<IReadOnlyList<string>> SiteNamesAsync(CancellationToken ct) =>
        _client.InvokeAsync<IReadOnlyList<string>>(ServiceHub.SiteNames, [], ct);

    public Task<string?> DeployPathAsync(string site, bool frontend, CancellationToken ct) =>
        _client.InvokeAsync<string?>(ServiceHub.DeployPath, [site, frontend], ct);

    public Task SetDeployPathAsync(string site, bool frontend, string path, string? actor, CancellationToken ct) =>
        _client.InvokeAsync(ServiceHub.SetDeployPath, [site, frontend, path, actor], ct);

    public Task<IReadOnlyList<DeployItem>> DeployPathsAsync(CancellationToken ct) =>
        _client.InvokeAsync<IReadOnlyList<DeployItem>>(ServiceHub.DeployPaths, [], ct);

    public Task<long> SiteIdAsync(string site, CancellationToken ct) =>
        _client.InvokeAsync<long>(ServiceHub.SiteId, [site], ct);

    public Task<DeployTarget[]> TargetsAsync(long siteId, CancellationToken ct) =>
        _client.InvokeAsync<DeployTarget[]>(ServiceHub.Targets, [siteId], ct);

    public Task<TargetSave> SaveTargetAsync(long siteId, DeployTarget target, string? actor, CancellationToken ct) =>
        _client.InvokeAsync<TargetSave>(ServiceHub.SaveTarget, [siteId, target, actor], ct);

    public Task<string?> ReorderTargetsAsync(IReadOnlyList<TargetOrder> items, string? actor, CancellationToken ct) =>
        _client.InvokeAsync<string?>(ServiceHub.ReorderTargets, [items, actor], ct);

    public Task<bool> DeleteTargetAsync(long id, string? actor, CancellationToken ct) =>
        _client.InvokeAsync<bool>(ServiceHub.DeleteTarget, [id, actor], ct);

    public IAsyncEnumerable<DeployEvent> DeployAsync(DeployRequest request, CancellationToken ct) =>
        _client.StreamAsync<DeployEvent>(ServiceHub.Deploy, [request], ct);

    public Task<DeploymentPage> DeploymentsAsync(int skip, int take, CancellationToken ct) =>
        _client.InvokeAsync<DeploymentPage>(ServiceHub.Deployments, [skip, take], ct);

    public Task<DeploymentRow?> LatestDeploymentAsync(long siteId, CancellationToken ct) =>
        _client.InvokeAsync<DeploymentRow?>(ServiceHub.LatestDeployment, [siteId], ct);

    public Task<string?> TranscriptAsync(long id, CancellationToken ct) =>
        _client.InvokeAsync<string?>(ServiceHub.Transcript, [id], ct);

    public Task<SiteChange> RedeployAsync(long id, string? actor, string? terminal, CancellationToken ct) =>
        _client.InvokeAsync<SiteChange>(ServiceHub.Redeploy, [id, actor, terminal], ct);

    public Task<LoginResult> LoginAsync(string email, string password, CancellationToken ct) =>
        _client.InvokeAsync<LoginResult>(ServiceHub.Login, [email, password], ct);

    public Task<IReadOnlyList<UserRow>> UsersAsync(CancellationToken ct) =>
        _client.InvokeAsync<IReadOnlyList<UserRow>>(ServiceHub.Users, [], ct);

    public Task<CreateUserResult> CreateUserAsync(string email, string password, bool admin, string? actor, CancellationToken ct) =>
        _client.InvokeAsync<CreateUserResult>(ServiceHub.CreateUser, [email, password, admin, actor], ct);

    public Task<UserMutation> UpdateUserAsync(long id, string kind, bool value, string? actor, CancellationToken ct) =>
        _client.InvokeAsync<UserMutation>(ServiceHub.UpdateUser, [id, kind, value, actor], ct);

    public Task<UserMutation> DeleteUserAsync(long id, string? actor, CancellationToken ct) =>
        _client.InvokeAsync<UserMutation>(ServiceHub.DeleteUser, [id, actor], ct);

    public Task<UserMutation> SetPasswordAsync(long id, string password, string? actor, CancellationToken ct) =>
        _client.InvokeAsync<UserMutation>(ServiceHub.SetPassword, [id, password, actor], ct);

    public Task<UserMutation> SetPreferencesAsync(string email, string? language, string? timeZone, CancellationToken ct) =>
        _client.InvokeAsync<UserMutation>(ServiceHub.SetPreferences, [email, language, timeZone], ct);

    public Task<KeepaliveBoard> KeepaliveAsync(CancellationToken ct) =>
        _client.InvokeAsync<KeepaliveBoard>(ServiceHub.KeepaliveBoard, [], ct);

    public Task<KeepaliveFeed> ReadKeepaliveAsync(bool full, long since, CancellationToken ct) =>
        _client.InvokeAsync<KeepaliveFeed>(ServiceHub.ReadKeepalive, [full, since], ct);

    public Task KeepaliveSetEnabledAsync(bool enabled, CancellationToken ct) =>
        _client.InvokeAsync(ServiceHub.KeepaliveSetEnabled, [enabled], ct);

    public Task<string?> KeepaliveSetPathsAsync(string[] paths, CancellationToken ct) =>
        _client.InvokeAsync<string?>(ServiceHub.KeepaliveSetPaths, [paths], ct);

    public Task<string?> KeepaliveSetIntervalAsync(long siteId, string appPath, int? seconds, CancellationToken ct) =>
        _client.InvokeAsync<string?>(ServiceHub.KeepaliveSetInterval, [siteId, appPath, seconds], ct);

    public Task KeepaliveProbeAsync(long siteId, string appPath, CancellationToken ct) =>
        _client.InvokeAsync(ServiceHub.KeepaliveProbe, [siteId, appPath], ct);

    public Task KeepaliveReidentifyAsync(long siteId, string appPath, CancellationToken ct) =>
        _client.InvokeAsync(ServiceHub.KeepaliveReidentify, [siteId, appPath], ct);

    public Task<DeploymentRow?> FindDeploymentAsync(long id, CancellationToken ct) =>
        _client.InvokeAsync<DeploymentRow?>(ServiceHub.FindDeployment, [id], ct);
}
