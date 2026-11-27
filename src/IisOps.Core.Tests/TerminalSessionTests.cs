using IisOps.Core;
using Xunit;

namespace IisOps.Core.Tests;

public class TerminalSessionTests
{
    [Fact]
    public async Task DockerPsPrintsTheTableOnceAndHidesStopped()
    {
        var snapshot = Sample();
        var provider = new FakeProvider(snapshot);
        var log = new MemoryLog();
        var session = new TerminalSession(provider, log, () => "测试");

        var response = await session.ExecuteAsync("docker ps");

        Assert.Equal(TerminalAction.Continue, response.Action);
        Assert.Equal(1, provider.Calls);
        var text = Join(response);
        Assert.Equal(StatusTable.Render(snapshot, includeStopped: false, filter: null), text);
        Assert.Contains("运行", text, StringComparison.Ordinal);
        Assert.DoesNotContain("停止", text, StringComparison.Ordinal);
        Assert.Contains(response.Lines.SelectMany(line => line.Pieces), piece => piece.Status == "Running");
        Assert.Contains(log.Lines, line => line.Contains("来源=测试", StringComparison.Ordinal));
    }

    [Fact]
    public async Task AllAndLiteralFilterStayInsideTheProcess()
    {
        var snapshot = Sample();
        var session = new TerminalSession(new FakeProvider(snapshot), new MemoryLog());

        var all = await session.ExecuteAsync("iis ps -a | findstr 停止");
        Assert.Contains("停止", Join(all), StringComparison.Ordinal);
        Assert.DoesNotContain("运行", Join(all), StringComparison.Ordinal);

        var literal = await session.ExecuteAsync("docker ps -a | grep a.c");
        Assert.Contains("a.c", Join(literal), StringComparison.Ordinal);
        Assert.DoesNotContain("abc", Join(literal), StringComparison.Ordinal);
    }

    [Fact]
    public async Task UnrecognizedInputDoesNotCollect()
    {
        var provider = new FakeProvider(Sample());
        var session = new TerminalSession(provider, new MemoryLog());

        var response = await session.ExecuteAsync("docker ps > out");

        Assert.Equal(0, provider.Calls);
        Assert.Contains("help", Join(response), StringComparison.Ordinal);
    }

    [Fact]
    public async Task HardFailureStaysAnErrorInsteadOfAnEmptyTable()
    {
        var provider = new FakeProvider(new IisCollectionException(IisFailure.For(IisErrorCodes.IisNotInstalled)));
        var session = new TerminalSession(provider, new MemoryLog(), () => "NuGet");

        var response = await session.ExecuteAsync("docker ps");

        var text = Join(response);
        Assert.Contains("IisNotInstalled", text, StringComparison.Ordinal);
        Assert.DoesNotContain("Site Name", text, StringComparison.Ordinal);
        Assert.Contains(response.Lines.SelectMany(line => line.Pieces), piece => piece.Status == "Error");
    }

    [Fact]
    public async Task DirectoryCommandsDoNotCollectAndBangReplays()
    {
        var root = Path.Combine(Path.GetTempPath(), "iis-session-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            File.WriteAllText(Path.Combine(root, "a.txt"), "a");
            var provider = new FakeProvider(Sample());
            var history = new CommandHistory();
            history.Append("docker ps");
            var session = new TerminalSession(provider, new MemoryLog(), shell: new ShellDirectory(root), history: history);

            var listed = await session.ExecuteAsync("ls");
            Assert.Contains("a.txt", Join(listed), StringComparison.Ordinal);
            Assert.Equal(0, provider.Calls);

            var replay = await session.ExecuteAsync("!1");
            Assert.Contains("Site Name", Join(replay), StringComparison.Ordinal);
            Assert.Equal(1, provider.Calls);

            var missing = await session.ExecuteAsync("!9");
            Assert.Contains("没有这条记录", Join(missing), StringComparison.Ordinal);
            Assert.Equal(1, provider.Calls);

            await session.ExecuteAsync("cd");
            Assert.Contains(root, session.Prompt, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task HelpClearAndExitDoNotCollect()
    {
        var provider = new FakeProvider(Sample());
        var log = new MemoryLog();
        var session = new TerminalSession(provider, log);

        var help = await session.ExecuteAsync("help");
        Assert.Contains("docker ps", Join(help), StringComparison.Ordinal);

        var clear = await session.ExecuteAsync("clear");
        Assert.Equal(TerminalAction.Clear, clear.Action);

        var exit = await session.ExecuteAsync("exit");
        Assert.Equal(TerminalAction.Exit, exit.Action);
        Assert.Equal(0, provider.Calls);
        Assert.Contains(log.Lines, line => line.Contains("退出", StringComparison.Ordinal));
    }

    [Fact]
    public async Task SiteCommandsAcceptTheSiteId()
    {
        var sites = new FakeSites();
        var session = new TerminalSession(new FakeProvider(Sample()), new MemoryLog(), sites: sites);

        await session.ExecuteAsync("docker restart 77");
        await session.ExecuteAsync("iis stop 77");
        await session.ExecuteAsync("iis start Long.Site.Name");

        Assert.Equal(["restart Long.Site.Name", "stop Long.Site.Name", "start Long.Site.Name"], sites.Calls);
    }

    private static string Join(TerminalResponse response) =>
        string.Join('\n', response.Lines.Select(line => string.Concat(line.Pieces.Select(piece => piece.Text))));

    private static IisSnapshot Sample()
    {
        var collected = new DateTimeOffset(2026, 11, 13, 8, 0, 0, TimeSpan.Zero);
        return SnapshotComposer.Compose(
            "dev",
            collected,
            [Samples.Pool("web", "Started", Samples.Worker(7, "g", collected.AddMinutes(-5), 4096))],
            [
                Samples.Site(1, "运行", "Started", ("/", "web")),
                Samples.Site(2, "停止", "Stopped", ("/", "web")),
                Samples.Site(3, "abc", "Started", ("/", "web")),
                Samples.Site(4, "a.c", "Started", ("/", "web")),
            ]);
    }

    private sealed class FakeProvider : IIisStatusProvider
    {
        private readonly IisSnapshot? _snapshot;
        private readonly Exception? _error;

        public FakeProvider(IisSnapshot snapshot) => _snapshot = snapshot;

        public FakeProvider(Exception error) => _error = error;

        public int Calls { get; private set; }

        public Task<IisSnapshot> GetSnapshotAsync(CancellationToken cancellationToken = default)
        {
            Calls++;
            if (_error is not null)
            {
                throw _error;
            }

            return Task.FromResult(_snapshot!);
        }
    }

    private sealed class FakeSites : ISiteOperations
    {
        public List<string> Calls { get; } = [];

        public SiteChange Start(string siteName) => Record("start", siteName);

        public SiteChange Stop(string siteName) => Record("stop", siteName);

        public SiteChange Restart(string siteName) => Record("restart", siteName);

        public string ResolveSite(string nameOrId) => nameOrId == "77" ? "Long.Site.Name" : nameOrId;

        public IReadOnlyList<string> Inspect(string siteName) => [];

        public string? RootPath(string siteName) => null;

        public IReadOnlyList<string> SiteNames() => ["Long.Site.Name"];

        public string? DeployPath(string siteName, bool frontend) => null;

        public void SetDeployPath(string siteName, bool frontend, string path)
        {
        }

        public IReadOnlyList<DeployPathEntry> DeployPaths() => [];

        public Task<IReadOnlyList<string>> DeployAsync(DeployCall call, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<string>>([]);

        private SiteChange Record(string verb, string siteName)
        {
            Calls.Add($"{verb} {siteName}");
            return new SiteChange(true, []);
        }
    }

    private sealed class MemoryLog : IDiagnosticLog
    {
        public List<string> Lines { get; } = [];

        public void Write(string level, string category, string message) =>
            Lines.Add($"{level}\t{category}\t{message}");

        public void WriteException(Exception exception) =>
            Lines.Add(exception.GetType().FullName ?? exception.GetType().Name);
    }
}
