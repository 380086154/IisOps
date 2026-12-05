using IisOps.Core;
using IisOps.Web;
using Xunit;

namespace IisOps.Web.Tests;

public class ListenAddressTests
{
    [Theory]
    [InlineData("http://127.0.0.1:5080")]
    [InlineData("http://localhost:5080")]
    [InlineData("http://[::1]:5080")]
    public void LoopbackIsAccepted(string url)
    {
        Assert.True(ListenAddresses.TryValidate(ListenAddresses.Parse(url), out _));
    }

    [Theory]
    [InlineData("http://0.0.0.0:5080")]
    [InlineData("http://192.168.1.10:5080")]
    public void NonLoopbackIsRejected(string url)
    {
        Assert.False(ListenAddresses.TryValidate(ListenAddresses.Parse(url), out var rejected));
        Assert.Equal(url, rejected);
    }
}

public class SelfSiteTests
{
    [Theory]
    [InlineData("*:1818:", 1818, "10.0.0.8", true)]
    [InlineData("127.0.0.1:1818:", 1818, "127.0.0.1", true)]
    [InlineData("[::1]:1818:", 1818, "::1", true)]
    [InlineData("*:1818:ops.example.com", 1818, "ops.example.com", true)]
    [InlineData("*:1818:localhost", 1818, "127.0.0.1", true)]
    [InlineData("*:80:", 1818, "127.0.0.1", false)]
    [InlineData("*:1818:other.example.com", 1818, "ops.example.com", false)]
    [InlineData("808:*", 1818, "127.0.0.1", false)]
    public void PortAndHostIdentifyTheCurrentSite(string information, int port, string host, bool expected)
    {
        Assert.Equal(expected, SelfSite.Matches(port, host, "http", information));
    }

    [Fact]
    public void NonHttpBindingDoesNotMatch()
    {
        Assert.False(SelfSite.Matches(1818, "", "net.tcp", "1818:*"));
    }
}

public class SnapshotCacheTests
{
    [Fact]
    public async Task RepeatCallWithinFiveSecondsDoesNotCollectAgain()
    {
        var clock = new DateTimeOffset(2026, 11, 13, 8, 0, 0, TimeSpan.Zero);
        var provider = new FakeProvider(Sample());
        var cache = new SnapshotCache(provider, TimeSpan.FromSeconds(5), () => clock);

        await cache.ReadAsync(false, CancellationToken.None);
        clock = clock.AddSeconds(4);
        var second = await cache.ReadAsync(false, CancellationToken.None);

        Assert.Equal(1, provider.Calls);
        Assert.True(second.FromCache);
        Assert.False(second.Stale);
    }

    [Fact]
    public async Task FailureAfterSuccessStaysStale()
    {
        var provider = new FakeProvider(Sample());
        var cache = new SnapshotCache(provider, TimeSpan.Zero, () => DateTimeOffset.UtcNow);
        await cache.ReadAsync(false, CancellationToken.None);
        provider.Error = new IisCollectionException(IisFailure.For(IisErrorCodes.WasNotRunning));

        var read = await cache.ReadAsync(true, CancellationToken.None);

        Assert.True(read.Stale);
        Assert.NotNull(read.Snapshot);
        Assert.Equal(IisErrorCodes.WasNotRunning, read.Error?.ExitCode);
    }

    [Fact]
    public async Task FirstFailureHasNoSnapshot()
    {
        var provider = new FakeProvider(new IisCollectionException(IisFailure.For(IisErrorCodes.IisNotInstalled)));
        var cache = new SnapshotCache(provider, TimeSpan.Zero);

        var read = await cache.ReadAsync(false, CancellationToken.None);

        Assert.Null(read.Snapshot);
        Assert.Equal(IisErrorCodes.IisNotInstalled, read.Error?.ExitCode);
    }

    private static IisSnapshot Sample() =>
        SnapshotComposer.Compose(
            "dev",
            DateTimeOffset.UnixEpoch,
            [],
            [new SiteObservation(1, "站点", "Stopped", [new ApplicationObservation("/", "pool")], true, [])]);

    private sealed class FakeProvider : IIisStatusProvider
    {
        private readonly IisSnapshot _snapshot;

        public FakeProvider(IisSnapshot snapshot) => _snapshot = snapshot;

        public FakeProvider(Exception error)
        {
            _snapshot = Sample();
            Error = error;
        }

        public Exception? Error { get; set; }

        public int Calls { get; private set; }

        public Task<IisSnapshot> GetSnapshotAsync(CancellationToken cancellationToken = default)
        {
            Calls++;
            if (Error is not null)
            {
                throw Error;
            }

            return Task.FromResult(_snapshot);
        }
    }
}
