using IisOps.Core;
using IisOps.Data;
using IisOps.Desktop.Remote;
using IisOps.Infrastructure;

namespace IisOps.Desktop;

public sealed record EnvironmentCheck(bool Ok, IReadOnlyList<string> Lines);

/// <summary>
/// 终端背后的一整套数据来源。本机环境直接操作 IIS 和本机 Data 库；
/// 服务端环境的所有 IIS 操作和数据都来自 IisOps.Web → IisOps.Service，连不上时不会退回本机。
/// </summary>
public sealed class TerminalEnvironment : IDisposable
{
    private readonly OpsWebClient? _client;

    private TerminalEnvironment(ISiteOperations sites, Func<TerminalSession> sessions, OpsWebClient? client, string? problem)
    {
        Sites = sites;
        Sessions = sessions;
        _client = client;
        Problem = problem;
    }

    public ISiteOperations Sites { get; }

    public Func<TerminalSession> Sessions { get; }

    public bool Remote => _client is not null || Problem is not null;

    public string Title => Remote ? "IIS Prompt · 服务端" : "IIS Prompt";

    /// <summary>服务端设置本身就不完整（地址或帐号缺失），这时连检查都不必发。</summary>
    public string? Problem { get; }

    public static TerminalEnvironment Create(ClientSettings settings, FileLog log, CommandHistory history)
    {
        if (!settings.ServerMode)
        {
            return Local(log, history);
        }

        if (!ClientSettings.TryNormalizeUrl(settings.WebUrl, out var url) || url is null)
        {
            return Offline("没有设置 IisOps.Web 地址。", log, history);
        }

        if (string.IsNullOrWhiteSpace(settings.Email) || settings.Password.Length == 0)
        {
            return Offline("没有设置 IisOps.Web 帐号或密码。", log, history);
        }

        var client = new OpsWebClient(url, settings.Email.Trim(), settings.Password);
        var provider = new RemoteStatusProvider(client);
        var sites = new RemoteSiteOperations(client, log);
        return new TerminalEnvironment(
            sites,
            () => DesktopSession(new TerminalSession(provider, log, () => provider.Source, new ShellDirectory(), history, sites, MachineMemory.TotalPhysicalBytes)),
            client,
            null);
    }

    public async Task<EnvironmentCheck> CheckAsync(CancellationToken cancellationToken)
    {
        if (Problem is not null)
        {
            return Failed(Problem);
        }

        if (_client is null)
        {
            return new EnvironmentCheck(true, []);
        }

        try
        {
            var facts = await _client.ConnectAsync(cancellationToken).ConfigureAwait(false);
            return new EnvironmentCheck(true,
            [
                $"服务端执行：已连接 IisOps.Web {_client.Address}",
                $"服务器 {facts.MachineName}，IisOps.Service {facts.Service}，IisOps.Web {facts.Web}，帐号 {_client.Email}。",
                "站点、部署路径和部署记录都来自服务端。",
            ]);
        }
        catch (RemoteException ex)
        {
            return Failed(ex.Message);
        }
    }

    public void Dispose() => _client?.Dispose();

    private static TerminalSession DesktopSession(TerminalSession session)
    {
        session.OperationTerminal = TerminalKind.Desktop;
        return session;
    }

    private static EnvironmentCheck Failed(string reason) => new(false,
    [
        "服务端执行：连接失败。",
        reason,
        "现在不能使用服务端数据，也不会改用本机数据。请在 Settings 里检查地址和帐号，或者关闭服务端执行。",
    ]);

    private static TerminalEnvironment Local(FileLog log, CommandHistory history)
    {
        var provider = new IisStatusProvider(log);
        var database = OpsDatabase.Open();
        var sites = new IisSiteOperations(log, database, database);
        return new TerminalEnvironment(
            sites,
            () => DesktopSession(new TerminalSession(provider, log, () => provider.Source, new ShellDirectory(), history, sites, MachineMemory.TotalPhysicalBytes)),
            null,
            null);
    }

    private static TerminalEnvironment Offline(string problem, FileLog log, CommandHistory history)
    {
        var provider = new OfflineProvider(problem);
        var sites = new OfflineSites(problem);
        return new TerminalEnvironment(
            sites,
            () => DesktopSession(new TerminalSession(provider, log, () => "服务端（未配置）", new ShellDirectory(), history, sites, MachineMemory.TotalPhysicalBytes)),
            null,
            problem);
    }

    private sealed class OfflineProvider(string problem) : IIisStatusProvider
    {
        public Task<IisSnapshot> GetSnapshotAsync(CancellationToken cancellationToken = default) =>
            Task.FromException<IisSnapshot>(new IisCollectionException(new IisFailure(IisErrorCodes.ServiceUnavailable, IisErrorCodes.Name(IisErrorCodes.ServiceUnavailable), problem)));
    }

    private sealed class OfflineSites(string problem) : ISiteOperations
    {
        public SiteChange Start(string siteName) => new(false, [problem]);

        public SiteChange Stop(string siteName) => new(false, [problem]);

        public SiteChange Restart(string siteName) => new(false, [problem]);

        public IReadOnlyList<string> Inspect(string siteName) => [problem];

        public string? RootPath(string siteName) => null;

        public IReadOnlyList<string> SiteNames() => [];

        public string? DeployPath(string siteName, bool frontend) => null;

        public void SetDeployPath(string siteName, bool frontend, string path) => throw new RemoteException(problem);

        public IReadOnlyList<DeployItem> DeployPaths() => [];
        public TargetSave SaveTarget(long siteId, DeployTarget target) => throw new RemoteException(problem);
        public string? ReorderTargets(IReadOnlyList<TargetOrder> items) => throw new RemoteException(problem);
        public bool DeleteTarget(long id) => throw new RemoteException(problem);

        public Task<IReadOnlyList<string>> DeployAsync(DeployCall call, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<string>>([problem]);
    }
}
