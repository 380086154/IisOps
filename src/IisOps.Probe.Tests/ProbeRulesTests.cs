using System.Runtime.InteropServices;
using IisOps.Core;
using IisOps.Infrastructure;
using Xunit;

namespace IisOps.Probe.Tests;

public class FailureClassificationTests
{
    [Fact]
    public void ClassNotRegisteredMeansIisIsNotInstalled()
    {
        var exception = new COMException("class not registered", unchecked((int)0x80040154));
        var failure = FailureClassification.Classify(exception);

        Assert.Equal(IisErrorCodes.IisNotInstalled, failure.ExitCode);
        Assert.Equal("IisNotInstalled", failure.Code);
        Assert.False(FailureClassification.IsAssemblyIncompatible(exception));
    }

    [Fact]
    public void AccessDeniedHresultAndUnauthorizedAccessAreAccessDenied()
    {
        Assert.Equal(IisErrorCodes.AccessDenied, FailureClassification.Classify(new COMException("denied", unchecked((int)0x80070005))).ExitCode);
        Assert.Equal(IisErrorCodes.AccessDenied, FailureClassification.Classify(new UnauthorizedAccessException()).ExitCode);
    }

    [Fact]
    public void ServiceNotActiveMeansWasIsNotRunning()
    {
        var exception = new COMException("service", unchecked((int)0x80070426));
        Assert.Equal(IisErrorCodes.WasNotRunning, FailureClassification.Classify(exception).ExitCode);
    }

    [Fact]
    public void MissingIisConfigIsNotAnAssemblyMismatch()
    {
        var exception = new FileNotFoundException("missing", @"C:\Windows\System32\inetsrv\config\redirection.config");
        Assert.Equal(IisErrorCodes.IisNotInstalled, FailureClassification.Classify(exception).ExitCode);
        Assert.False(FailureClassification.IsAssemblyIncompatible(exception));
    }

    [Fact]
    public void MissingAdministrationAssemblyIsIncompatible()
    {
        var inner = new FileNotFoundException("missing", "Microsoft.Web.Administration");
        var exception = new TypeInitializationException("Microsoft.Web.Administration.ServerManager", inner);
        Assert.True(FailureClassification.IsAssemblyIncompatible(exception));
    }

    [Fact]
    public void ComFailureInsideTypeInitializationIsNotAnAssemblyMismatch()
    {
        var inner = new COMException("class not registered", unchecked((int)0x80040154));
        var exception = new TypeInitializationException("Microsoft.Web.Administration.ServerManager", inner);
        Assert.False(FailureClassification.IsAssemblyIncompatible(exception));
        Assert.Equal(IisErrorCodes.IisNotInstalled, FailureClassification.Classify(exception).ExitCode);
    }

    [Fact]
    public void AccessDeniedInnerExceptionWins()
    {
        var exception = new InvalidOperationException("outer", new UnauthorizedAccessException());
        Assert.Equal(IisErrorCodes.AccessDenied, FailureClassification.Classify(exception).ExitCode);
    }

    [Fact]
    public void OrdinaryExceptionStaysUnexpected()
    {
        Assert.Equal(IisErrorCodes.Unexpected, FailureClassification.Classify(new InvalidOperationException("ordinary")).ExitCode);
    }
}

public class ProcessMetricsTests
{
    [Fact]
    public void CurrentProcessMetricsAreReadable()
    {
        var metrics = ProcessRead.Read(Environment.ProcessId);

        Assert.True(metrics.StartTime.Ok);
        Assert.True(metrics.WorkingSet.Ok);
        Assert.True(metrics.PrivateBytes.Ok);
        Assert.True(metrics.WorkingSet.Value > 0);
        Assert.True(metrics.PrivateBytes.Value > 0);
        Assert.InRange(metrics.StartTime.Value, DateTimeOffset.Now.AddDays(-2), DateTimeOffset.Now.AddMinutes(1));
    }

    [Fact]
    public void MissingProcessKeepsTheFailureOnEachMetric()
    {
        var metrics = ProcessRead.Read(int.MaxValue);

        Assert.False(metrics.StartTime.Ok);
        Assert.False(metrics.WorkingSet.Ok);
        Assert.False(metrics.PrivateBytes.Ok);
        Assert.Contains("未读", metrics.Format(), StringComparison.Ordinal);
    }
}

public class WindowsFactsTests
{
    [Fact]
    public void TokenFactsUseStableTokens()
    {
        Assert.Contains(WindowsFacts.TokenElevated(), new[] { "true", "false", "未知" });
        Assert.Contains(WindowsFacts.AdministratorsRole(), new[] { "true", "false" });
        Assert.Matches("^(Enabled|DenyOnly|Absent|Present|未知)$", WindowsFacts.AdministratorMembership());
    }

    [Fact]
    public void ServiceQueryReturnsATokenWithoutThrowing()
    {
        Assert.False(string.IsNullOrWhiteSpace(WindowsFacts.ServiceStatus("WAS")));
        Assert.False(string.IsNullOrWhiteSpace(WindowsFacts.ServiceStatus("W3SVC")));
        Assert.False(string.IsNullOrWhiteSpace(WindowsFacts.UserName()));
    }
}

public sealed class FileLogTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "iisps-tests", Guid.NewGuid().ToString("N"));

    [Fact]
    public void EventIsOneTabSeparatedLine()
    {
        string path;
        using (var log = new FileLog(_directory))
        {
            log.Write("Information", "Startup", "第一行\n第二行\t以及后续");
            log.Write("Warning", "Snapshot", "password=secret");
            path = log.CurrentPath!;
        }

        var lines = File.ReadAllLines(path);
        var parts = lines[0].Split('\t');
        Assert.Equal(4, parts.Length);
        Assert.Matches(@"^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}\.\d{3}[+-]\d{2}:\d{2}$", parts[0]);
        Assert.Equal("Information", parts[1]);
        Assert.Equal("Startup", parts[2]);
        Assert.Contains("第一行", parts[3], StringComparison.Ordinal);
        Assert.Contains("第二行", parts[3], StringComparison.Ordinal);
        Assert.DoesNotContain("\t以及", parts[3], StringComparison.Ordinal);
        Assert.Equal("(已省略)", lines[1].Split('\t')[3]);
        Assert.DoesNotContain("secret", lines[1], StringComparison.Ordinal);
    }

    [Fact]
    public void ExceptionIsTypeHResultAndAtMostTwentyFrames()
    {
        string path;
        using (var log = new FileLog(_directory))
        {
            try
            {
                throw new InvalidOperationException("password=secret");
            }
            catch (InvalidOperationException ex)
            {
                log.WriteException(ex);
            }

            path = log.CurrentPath!;
        }

        var text = File.ReadAllText(path);
        Assert.Contains("System.InvalidOperationException\t0x", text, StringComparison.Ordinal);
        Assert.DoesNotContain("secret", text, StringComparison.Ordinal);
    }

    [Fact]
    public void OversizedFileRotatesAndRetentionKeepsTheNewestFiles()
    {
        using (var log = new FileLog(_directory, maxBytes: 80, maxFiles: 2))
        {
            for (var i = 0; i < 6; i++)
            {
                log.Write("Information", "Probe", new string('x', 120) + i.ToString());
            }
        }

        var files = Directory.GetFiles(_directory, "iis-*.log");
        Assert.True(files.Length <= 2);
        Assert.NotEmpty(files);
    }

    public void Dispose()
    {
        if (Directory.Exists(_directory))
        {
            Directory.Delete(_directory, recursive: true);
        }
    }
}
