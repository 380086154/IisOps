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

