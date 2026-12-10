using System.Diagnostics;
using System.Globalization;

namespace IisOps.Core;

public enum TerminalAction
{
    Continue,
    Clear,
    Exit,
    Stats,
}

public sealed record TerminalLine(IReadOnlyList<TextPiece> Pieces);

public sealed record TerminalResponse(TerminalAction Action, IReadOnlyList<TerminalLine> Lines);

public sealed class TerminalSession
{
    private readonly IIisStatusProvider _provider;
    private readonly IDiagnosticLog _log;
    private readonly ShellDirectory _shell;
    private readonly ISiteOperations? _sites;
    private readonly Func<long> _physicalMemory;
    private readonly Func<string> _source;
    private readonly Dictionary<int, CpuMark> _cpu = [];
    private IReadOnlyList<string> _siteNames = [];
    private int[]? _statsWidths;

    public TerminalSession(
        IIisStatusProvider provider,
        IDiagnosticLog log,
        Func<string>? source = null,
        ShellDirectory? shell = null,
        CommandHistory? history = null,
        ISiteOperations? sites = null,
        Func<long>? physicalMemory = null)
    {
        _provider = provider;
        _log = log;
        _shell = shell ?? new ShellDirectory();
        History = history ?? new CommandHistory();
        _sites = sites;
        _physicalMemory = physicalMemory ?? (() => 0);
        _source = source ?? (() => "未知");
    }

    public int ViewWidth { get; set; } = 120;

    /// <summary>写入部署记录的终端。桌面端设为 Desktop。</summary>
    public string? OperationTerminal { get; set; }

    public IReadOnlyList<DeployTarget> DeployTargets(string site)
    {
        if (_sites is null)
        {
            return DeployTargetRules.Defaults(null, null);
        }

        try
        {
            var siteId = _sites.SiteId(site);
            var saved = siteId == 0 ? [] : _sites.Targets(siteId);
            return saved.Count == 0 ? DeployTargetRules.Defaults(null, null) : saved;
        }
        catch (Exception ex)
        {
            _log.WriteException(ex);
            return DeployTargetRules.Defaults(null, null);
        }
    }

    public Func<string, bool>? Confirm { get; set; }

    public string? PendingStatsFilter { get; private set; }

    public CommandHistory History { get; }

    public string Prompt => _shell.Prompt;

    public IReadOnlyList<SiteModel> Sites { get; private set; } = [];

    public (string Text, int Caret) Complete(string? text, int caret, int cycle) =>
        TabCompletion.Complete(text, caret, cycle, _shell.Current, _siteNames);

    public async Task<IReadOnlyList<TerminalLine>> ReadStatsAsync(string? filter, CancellationToken cancellationToken)
    {
        var snapshot = await _provider.GetSnapshotAsync(cancellationToken).ConfigureAwait(false);
        RememberSites(snapshot);
        var page = StatsTable.Page(snapshot, _cpu, _physicalMemory(), filter, _statsWidths);
        _statsWidths = page.Widths;
        StatsTable.Remember(snapshot, _cpu);
        return page.Lines.Select(pieces => new TerminalLine(pieces)).ToArray();
    }

    public async Task<TerminalResponse> ExecuteAsync(string? input, CancellationToken cancellationToken = default)
    {
        if (!History.TryExpand(input, out var expanded, out var bangError))
        {
            return Text(bangError ?? CommandParser.UnrecognizedLine);
        }

        switch (CommandParser.Parse(expanded))
        {
            case CommandRequest.Help:
                return Text(CommandParser.HelpText());
            case CommandRequest.Clear:
                return new TerminalResponse(TerminalAction.Clear, []);
            case CommandRequest.Exit:
                _log.Write("Information", "Terminal", "退出");
                return new TerminalResponse(TerminalAction.Exit, []);
            case CommandRequest.History:
                return Text(string.Join('\n', History.Format()));
            case CommandRequest.Pwd:
                return Text(_shell.Current);
            case CommandRequest.Cd cd:
                return ChangeDirectory(cd);
            case CommandRequest.Drive drive:
                return SwitchDrive(drive.Letter);
            case CommandRequest.Ls ls:
                return List(ls);
            case CommandRequest.Inspect inspect:
                return await Task.Run(() => Inspect(inspect), cancellationToken).ConfigureAwait(false);
            case CommandRequest.Empty:
                return new TerminalResponse(TerminalAction.Continue, []);
            case CommandRequest.Start start:
                return SiteLines(await Change(sites => sites.Start(sites.ResolveSite(start.Site)), cancellationToken).ConfigureAwait(false));
            case CommandRequest.Stop stop:
                return SiteLines(await Change(sites => sites.Stop(sites.ResolveSite(stop.Site)), cancellationToken).ConfigureAwait(false));
            case CommandRequest.Restart restart:
                return SiteLines(await Change(sites => sites.Restart(sites.ResolveSite(restart.Site)), cancellationToken).ConfigureAwait(false));
            case CommandRequest.Stats stats:
                PendingStatsFilter = stats.Filter;
                _statsWidths = null;
                return new TerminalResponse(TerminalAction.Stats, []);
            case CommandRequest.Deploy deploy:
                return await DeployAsync(deploy, cancellationToken).ConfigureAwait(false);
            case CommandRequest.Unrecognized unrecognized:
                return Text(unrecognized.Line);
            case CommandRequest.Ps ps:
                return await RunPsAsync(ps, cancellationToken).ConfigureAwait(false);
            default:
                return Text(CommandParser.UnrecognizedLine);
        }
    }

    private TerminalResponse ChangeDirectory(CommandRequest.Cd cd)
    {
        if (!_shell.TryChange(cd.ChangeDrive, cd.Path, out var printed, out var error))
        {
            return Text(error ?? "目录名称无效。");
        }

        return printed is null ? new TerminalResponse(TerminalAction.Continue, []) : Text(printed);
    }

    private TerminalResponse SwitchDrive(char letter)
    {
        return _shell.TrySwitchDrive(letter, out var error)
            ? new TerminalResponse(TerminalAction.Continue, [])
            : Text(error ?? "系统找不到指定的驱动器。");
    }

    private TerminalResponse List(CommandRequest.Ls ls)
    {
        if (!_shell.TryList(ls.All, ls.Path, out var entries, out var error))
        {
            return Text(error ?? "系统找不到指定的路径。");
        }

        var rendered = ls.Long
            ? DirectoryListing.Long(entries, _shell.LastListedDirectory)
            : DirectoryListing.Columns(entries, ViewWidth);
        var lines = rendered
            .Select(pieces => new TerminalLine(pieces))
            .ToList();
        if (!string.IsNullOrEmpty(ls.Filter))
        {
            lines = lines
                .Where(line => string.Concat(line.Pieces.Select(piece => piece.Text)).ContainsAnyIgnoreCase(ls.Filter))
                .ToList();
        }

        return new TerminalResponse(TerminalAction.Continue, lines);
    }

    private TerminalResponse Inspect(CommandRequest.Inspect inspect)
    {
        if (_sites is null)
        {
            return Text("当前没有站点控制。");
        }

        var lines = _sites.Inspect(_sites.ResolveSite(inspect.Site));
        if (!string.IsNullOrEmpty(inspect.Filter))
        {
            lines = lines.Where(line => line.ContainsAnyIgnoreCase(inspect.Filter)).ToArray();
        }

        var error = lines.Count > 0 && lines.All(line => !LooksLikeJson(line));
        return new TerminalResponse(
            TerminalAction.Continue,
            lines.Select(line => new TerminalLine([new TextPiece(line, error ? "Error" : null)])).ToArray());
    }

    // 站点操作可能是同步的 IIS 调用，也可能是到服务端的网络调用，都放到线程池上，界面不跟着卡住。
    private async Task<SiteChange?> Change(Func<ISiteOperations, SiteChange> change, CancellationToken cancellationToken)
    {
        if (_sites is null)
        {
            return null;
        }

        var sites = _sites;
        return await Task.Run(() => change(sites), cancellationToken).ConfigureAwait(false);
    }

    private TerminalResponse SiteLines(SiteChange? change)
    {
        if (change is null)
        {
            return Text("当前没有站点控制。");
        }

        return new TerminalResponse(TerminalAction.Continue, change.Value.Lines.Select(line => new TerminalLine([new TextPiece(line, change.Value.Ok ? null : "Error")])).ToArray());
    }

    private async Task<TerminalResponse> DeployAsync(CommandRequest.Deploy deploy, CancellationToken cancellationToken)
    {
        if (_sites is null)
        {
            return Text("当前没有站点控制。");
        }

        var sites = _sites;
        var (site, targets) = await Task.Run(
            () =>
            {
                var resolved = sites.ResolveSite(deploy.Site);
                var siteId = sites.SiteId(resolved);
                return (resolved, siteId == 0 ? [] : sites.Targets(siteId));
            },
            cancellationToken).ConfigureAwait(false);
        DeployTarget? selected = deploy.Kind switch
        {
            DeployKind.Frontend => DeployTargetRules.Find(targets, DeployTargetRules.FrontendName) ?? targets.FirstOrDefault(item => !item.Restart),
            DeployKind.Backend => DeployTargetRules.Find(targets, DeployTargetRules.BackendName) ?? targets.FirstOrDefault(item => item.Restart),
            _ => null,
        };
        string destination;
        bool restart;
        string targetName;
        bool warnDll;
        if (deploy.Kind == DeployKind.Path)
        {
            if (string.IsNullOrWhiteSpace(deploy.Destination))
            {
                return Text("需要部署目录。");
            }

            destination = deploy.Destination;
            restart = true;
            targetName = "path";
            warnDll = false;
        }
        else if (selected is null || string.IsNullOrWhiteSpace(selected.Path))
        {
            var label = DeployTargetRules.Display(selected?.Name ?? (deploy.Kind == DeployKind.Frontend ? DeployTargetRules.FrontendName : DeployTargetRules.BackendName));
            return Text($"还没有设置 {label} 目录。");
        }
        else
        {
            destination = selected.Path;
            restart = selected.Restart;
            targetName = DeployTargetRules.Display(selected.Name);
            var other = targets.FirstOrDefault(item => item.Restart && !DeployTargetRules.Same(item.Name, selected.Name));
            var samePath = other is not null && string.Equals(other.Path, selected.Path, StringComparison.OrdinalIgnoreCase);
            warnDll = !selected.Restart && other is not null && !samePath;
        }

        var lines = await _sites.DeployAsync(
            new DeployCall(
                site,
                deploy.Archive,
                destination,
                restart,
                warnDll,
                () => Confirm?.Invoke("包含 dll，确认覆盖到这个目录？") == true,
                targetName,
                null,
                null,
                null,
                OperationTerminal,
                VersionRule: selected?.VersionRule),
            cancellationToken).ConfigureAwait(false);
        return new TerminalResponse(TerminalAction.Continue, lines.Select(line => new TerminalLine([new TextPiece(line, null)])).ToArray());
    }

    private void RememberSites(IisSnapshot snapshot)
    {
        _siteNames = snapshot.Sites.Select(site => site.Name).ToArray();
        Sites = snapshot.Sites;
    }

    private async Task<TerminalResponse> RunPsAsync(CommandRequest.Ps ps, CancellationToken cancellationToken)
    {
        var watch = Stopwatch.StartNew();
        _log.Write("Information", "Collection", "开始");
        try
        {
            var snapshot = await _provider.GetSnapshotAsync(cancellationToken).ConfigureAwait(false);
            RememberSites(snapshot);
            watch.Stop();
            // SnapshotLog.Write(_log, snapshot);
            _log.Write("Information", "Collection", End(watch));
            var lines = StatusTable.Lines(snapshot, ps.All, ps.Filter, ps.Selectors, ViewWidth)
                .Select(pieces => new TerminalLine(pieces))
                .ToList();
            if (snapshot.Warnings.Count > 0)
            {
                lines.Add(new TerminalLine([new TextPiece("", null)]));
                lines.AddRange(snapshot.Warnings.Select(warning => new TerminalLine([new TextPiece(warning, "Warning")])));
            }

            return new TerminalResponse(TerminalAction.Continue, lines);
        }
        catch (OperationCanceledException)
        {
            watch.Stop();
            _log.Write("Information", "Terminal", "已取消");
            throw;
        }
        catch (IisCollectionException ex)
        {
            watch.Stop();
            //if (ex.Partial is not null)
            //{
            //    SnapshotLog.Write(_log, ex.Partial);
            //}

            _log.Write("Error", "Collection", $"硬性失败 {ex.Failure.Code}");
            if (ex.InnerException is not null)
            {
                _log.WriteException(ex.InnerException);
            }

            _log.Write("Information", "Collection", End(watch));
            return Failure(ex.Failure);
        }
        catch (Exception ex)
        {
            watch.Stop();
            var failure = IisFailure.For(IisErrorCodes.Unexpected);
            _log.Write("Error", "Collection", $"硬性失败 {failure.Code}");
            _log.WriteException(ex);
            _log.Write("Information", "Collection", End(watch));
            return Failure(failure);
        }
    }

    private string End(Stopwatch watch)
    {
        var elapsed = watch.ElapsedMilliseconds.ToString(CultureInfo.InvariantCulture);
        return $"结束 耗时毫秒={elapsed} 来源={_source()}";
    }

    private static TerminalResponse Failure(IisFailure failure)
    {
        return new TerminalResponse(
            TerminalAction.Continue,
            [
                new TerminalLine([new TextPiece(failure.Message, "Error")]),
                new TerminalLine([new TextPiece($"错误码：{failure.Code}", "Error")]),
            ]);
    }

    private static bool LooksLikeJson(string line)
    {
        var trimmed = line.TrimStart();
        return trimmed.Length > 0 && trimmed[0] is '[' or '{' or '}' or ']' or '"';
    }

    private static TerminalResponse Text(string text)
    {
        var lines = text.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        return new TerminalResponse(
            TerminalAction.Continue,
            lines.Select(line => new TerminalLine([new TextPiece(line, null)])).ToArray());
    }
}
