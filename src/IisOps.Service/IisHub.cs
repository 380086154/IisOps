using System.Runtime.CompilerServices;
using System.Threading.Channels;
using IisOps.Core;
using Microsoft.AspNetCore.SignalR;

namespace IisOps.Service;

public sealed class IisHub : Hub
{
    private readonly IisRuntime _runtime;
    private readonly KeepaliveLoop _keepalive;

    public IisHub(IisRuntime runtime, KeepaliveLoop keepalive)
    {
        _runtime = runtime;
        _keepalive = keepalive;
    }

    public ServiceInfo Hello() => _runtime.Info;

    public Task<SnapshotResult> Snapshot(bool force, double? maxAgeSeconds) =>
        _runtime.SnapshotAsync(force, maxAgeSeconds is > 0 ? TimeSpan.FromSeconds(maxAgeSeconds.Value) : null, Context.ConnectionAborted);

    public Task<StatusFeed> ReadStatus(bool full, long since) =>
        _runtime.ReadStatusAsync(full, since, Context.ConnectionAborted);

    public Task<DeployPathFeed> ReadDeployPaths(bool full, long since) =>
        _runtime.ReadDeployPathsAsync(full, since, Context.ConnectionAborted);

    public Task<SiteChange> Start(string site, string? actor, string? terminal) => Task.Run(() => _runtime.Change("start", site, actor, terminal));

    public Task<SiteChange> Stop(string site, string? actor, string? terminal) => Task.Run(() => _runtime.Change("stop", site, actor, terminal));

    public Task<SiteChange> Restart(string site, string? actor, string? terminal) => Task.Run(() => _runtime.Change("restart", site, actor, terminal));

    public string ResolveSite(string nameOrId) => _runtime.Sites.ResolveSite(nameOrId);

    public IReadOnlyList<string> Inspect(string site) => _runtime.Sites.Inspect(site);

    public string? RootPath(string site) => _runtime.RootPath(site);

    public IReadOnlyList<string> SiteNames() => _runtime.SiteNames();

    public string? DeployPath(string site, bool frontend) => _runtime.DeployPath(site, frontend);

    public void SetDeployPath(string site, bool frontend, string path, string? actor) => _runtime.SetDeployPath(site, frontend, path, actor);

    public IReadOnlyList<DeployItem> DeployPaths() => _runtime.DeployPaths();

    public long SiteId(string site) => _runtime.Sites.SiteId(site);

    public DeployTarget[] Targets(long siteId) => _runtime.Targets(siteId).ToArray();

    public TargetSave SaveTarget(long siteId, DeployTarget target, string? actor) =>
        _runtime.SaveTarget(siteId, target, actor);

    public string? ReorderTargets(TargetOrder[] items, string? actor) => _runtime.ReorderTargets(items, actor);

    public bool DeleteTarget(long id, string? actor) => _runtime.DeleteTarget(id, actor);

    public async IAsyncEnumerable<DeployEvent> Deploy(DeployRequest request, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var channel = Channel.CreateUnbounded<DeployEvent>(new UnboundedChannelOptions { SingleReader = true });
        // 浏览器断开不能取消服务端部署。重启或部署 IisOps.Web 自己时，站点一停连接就会断。
        var work = Task.Run(() => RunDeployAsync(request, channel.Writer, CancellationToken.None), CancellationToken.None);
        await foreach (var item in channel.Reader.ReadAllAsync(CancellationToken.None))
        {
            yield return item;
        }

        await work;
    }

    public Task<SiteChange> Redeploy(long id, string? actor, string? terminal) =>
        _runtime.RedeployAsync(id, actor, terminal);

    public DeploymentPage Deployments(int skip, int take) => _runtime.Database.Page(skip, take);

    public DeploymentRow? LatestDeployment(long siteId) => _runtime.Database.Latest(siteId);

    public string? Transcript(long id) => _runtime.Database.ReadTranscript(id);

    public DeploymentRow? FindDeployment(long id) => _runtime.Database.Find(id)?.Row;

    public LoginResult Login(string email, string password) => _runtime.Database.Login(email, password);

    public IReadOnlyList<UserRow> Users() => _runtime.Database.ListUsers();

    public CreateUserResult CreateUser(string email, string password, bool admin, string? actor)
    {
        var saved = _runtime.Database.CreateAccount(email, password, admin, actor);
        return saved.Ok ? new CreateUserResult(true, null) : new CreateUserResult(false, Copy.Zh(saved.Code), saved.Code);
    }

    public UserMutation UpdateUser(long id, string? kind, bool value, string? actor)
    {
        var saved = kind switch
        {
            "admin" => _runtime.Database.SetRole(id, value, actor ?? ""),
            "disabled" => _runtime.Database.SetDisabled(id, value, actor ?? ""),
            _ => new UserMutation(false, "user.missing"),
        };
        return new UserMutation(saved.Ok, saved.Code);
    }

    public UserMutation DeleteUser(long id, string? actor)
    {
        var saved = _runtime.Database.RemoveUser(id, actor ?? "");
        return new UserMutation(saved.Ok, saved.Code);
    }

    public UserMutation SetPassword(long id, string? password, string? actor)
    {
        var saved = _runtime.Database.SetPassword(id, password ?? "", actor ?? "");
        return new UserMutation(saved.Ok, saved.Code);
    }

    public UserMutation SetPreferences(string? email, string? language, string? timeZone) =>
        _runtime.Database.SetPreferences(email ?? "", language, timeZone);

    public KeepaliveBoard KeepaliveBoard() => _keepalive.Board();

    public KeepaliveFeed ReadKeepalive(bool full, long since) => _keepalive.Feed(full, since);

    public void KeepaliveSetEnabled(bool enabled) => _keepalive.SetEnabled(enabled);

    public string? KeepaliveSetPaths(string[] paths) => _keepalive.SetPaths(paths ?? []);

    public string? KeepaliveSetInterval(long siteId, string appPath, int? seconds) =>
        _keepalive.SetInterval(siteId, appPath ?? "/", seconds);

    public void KeepaliveProbe(long siteId, string appPath) => _keepalive.ProbeNow(siteId, appPath ?? "/");

    public void KeepaliveReidentify(long siteId, string appPath) => _keepalive.Reidentify(siteId, appPath ?? "/");

    private async Task RunDeployAsync(DeployRequest request, ChannelWriter<DeployEvent> writer, CancellationToken cancellationToken)
    {
        try
        {
            var site = _runtime.Sites.ResolveSite(request.Site);
            var requested = string.IsNullOrWhiteSpace(request.Target) ? "backend" : request.Target.Trim();
            string destination;
            bool restart;
            string targetName;
            string? versionRule = null;
            if (requested.Equals("path", StringComparison.OrdinalIgnoreCase))
            {
                if (string.IsNullOrWhiteSpace(request.Destination))
                {
                    writer.TryWrite(new DeployEvent("需要部署目录。", false));
                    return;
                }

                destination = request.Destination;
                restart = true;
                targetName = "path";
            }
            else
            {
                var selected = DeployTargetRules.Find(_runtime.Targets(_runtime.Sites.SiteId(site)), requested);
                if (selected is null || string.IsNullOrWhiteSpace(selected.Path))
                {
                    writer.TryWrite(new DeployEvent($"还没有设置 {DeployTargetRules.Display(selected?.Name ?? requested)} 目录。", false));
                    return;
                }

                destination = selected.Path;
                restart = selected.Restart;
                targetName = DeployTargetRules.Display(selected.Name);
                versionRule = selected.VersionRule;
            }

            await _runtime.Sites.DeployAsync(
                new DeployCall(
                    site,
                    request.Archive ?? "",
                    destination,
                    restart,
                    request.WarnDll,
                    null,
                    targetName,
                    (line, replace) => writer.TryWrite(new DeployEvent(line, replace)),
                    request.Actor,
                    request.Files,
                    request.Terminal,
                    request.Id,
                    VersionRule: versionRule),
                cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            _runtime.Log.Write("Information", "Deploy", "已取消");
        }
        catch (Exception ex)
        {
            _runtime.Log.WriteException(ex);
            writer.TryWrite(new DeployEvent("部署没有完成。服务端日志里有异常类型和 HResult。", false));
        }
        finally
        {
            _runtime.Invalidate();
            writer.TryComplete();
        }
    }
}

/// <summary>集线器方法抛错时把异常类型和消息写进服务日志。客户端只能看到笼统的 HubException。</summary>
public sealed class HubExceptionLog(IisRuntime runtime) : IHubFilter
{
    public async ValueTask<object?> InvokeMethodAsync(HubInvocationContext invocationContext, Func<HubInvocationContext, ValueTask<object?>> next)
    {
        try
        {
            return await next(invocationContext).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not HubException)
        {
            runtime.Log.Write("Error", "Hub", invocationContext.HubMethodName + " " + ex.GetType().Name + " " + ex.Message);
            runtime.Log.WriteException(ex);
            throw;
        }
    }
}
