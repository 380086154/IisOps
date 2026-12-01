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
                return Inspect(inspect);
            case CommandRequest.Empty:
                return new TerminalResponse(TerminalAction.Continue, []);
            case CommandRequest.Start start:
                return SiteLines(_sites?.Start(_sites.ResolveSite(start.Site)));
            case CommandRequest.Stop stop:
                return SiteLines(_sites?.Stop(_sites.ResolveSite(stop.Site)));
            case CommandRequest.Restart restart:
                return SiteLines(_sites?.Restart(_sites.ResolveSite(restart.Site)));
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

        var site = _sites.ResolveSite(deploy.Site);
        var frontendPath = _sites.DeployPath(site, true);
        var backendPath = _sites.DeployPath(site, false);
        var destination = deploy.Kind switch
        {
            DeployKind.Frontend => frontendPath,
            DeployKind.Backend => backendPath,
            _ => deploy.Destination,
        };
        if (string.IsNullOrWhiteSpace(destination))
        {
            return Text(deploy.Kind == DeployKind.Frontend ? "还没有设置 Frontend 目录。" : "还没有设置 Backend 目录。");
        }

        var samePath = !string.IsNullOrWhiteSpace(frontendPath)
            && string.Equals(frontendPath, backendPath, StringComparison.OrdinalIgnoreCase);
        var warnDll = deploy.Kind == DeployKind.Frontend && !samePath;
        var target = deploy.Kind switch
        {
            DeployKind.Frontend => "frontend",
            DeployKind.Backend => "backend",
            _ => "path",
        };
        var lines = await _sites.DeployAsync(
            new DeployCall(
                site,
                deploy.Archive,
                destination,
                deploy.Kind != DeployKind.Frontend,
                warnDll,
                () => Confirm?.Invoke("压缩包含有 dll，确认覆盖到 Frontend 目录？") == true,
                target),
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
            SnapshotLog.Write(_log, snapshot);
            _log.Write("Information", "Collection", End(watch));
            var lines = StatusTable.Lines(snapshot, ps.All, ps.Filter, ps.Selectors)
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
            if (ex.Partial is not null)
            {
                SnapshotLog.Write(_log, ex.Partial);
            }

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
