using System.Reflection;
using System.Runtime.InteropServices;

using IisOps.Core;

namespace IisOps.Infrastructure;

public static class FailureClassification
{
    private const int EAccessDenied = unchecked((int)0x80070005);
    private const int RegdbEClassNotReg = unchecked((int)0x80040154);
    private const int ClassEClassNotAvailable = unchecked((int)0x80040111);
    private const int ErrorFileNotFound = unchecked((int)0x80070002);
    private const int ErrorPathNotFound = unchecked((int)0x80070003);
    private const int ErrorServiceNotActive = unchecked((int)0x80070426);
    private const int RpcServerUnavailable = unchecked((int)0x800706BA);

    public static IisFailure Classify(Exception exception)
    {
        ArgumentNullException.ThrowIfNull(exception);
        var code = IisErrorCodes.Unexpected;
        for (var current = exception; current is not null; current = current.InnerException)
        {
            var found = ClassifyOne(current);
            if (found == IisErrorCodes.AccessDenied)
            {
                return IisFailure.For(found);
            }

            if (found == IisErrorCodes.WasNotRunning)
            {
                code = found;
            }
            else if (found == IisErrorCodes.IisNotInstalled && code == IisErrorCodes.Unexpected)
            {
                code = found;
            }
        }

        return IisFailure.For(code);
    }

    public static bool IsAssemblyIncompatible(Exception exception)
    {
        for (var current = exception; current is not null; current = current.InnerException)
        {
            if (IsLoadFailure(current))
            {
                return true;
            }
        }

        return false;
    }

    public static Exception Unwrap(Exception exception) =>
        exception is TargetInvocationException { InnerException: { } inner } ? inner : exception;

    internal static ReadFault ToFault(Exception exception)
    {
        var actual = Unwrap(exception);
        var failure = Classify(actual);
        return new ReadFault(actual.GetType().FullName ?? actual.GetType().Name, actual.HResult, failure.ExitCode);
    }

    private static int ClassifyOne(Exception exception)
    {
        if (exception is UnauthorizedAccessException)
        {
            return IisErrorCodes.AccessDenied;
        }

        var byResult = FromHResult(exception.HResult);
        if (byResult != IisErrorCodes.Unexpected)
        {
            return byResult;
        }

        if (exception is DllNotFoundException)
        {
            return IisErrorCodes.IisNotInstalled;
        }

        if (MentionsIisConfig(exception))
        {
            return LooksLikeAccessDenied(exception) ? IisErrorCodes.AccessDenied : IisErrorCodes.IisNotInstalled;
        }

        if (exception is FileNotFoundException file && IsMwaAssembly(file.FileName))
        {
            return IisErrorCodes.IisNotInstalled;
        }

        return IisErrorCodes.Unexpected;
    }

    private static int FromHResult(int hresult) => hresult switch
    {
        EAccessDenied => IisErrorCodes.AccessDenied,
        RegdbEClassNotReg or ClassEClassNotAvailable or ErrorFileNotFound or ErrorPathNotFound => IisErrorCodes.IisNotInstalled,
        ErrorServiceNotActive or RpcServerUnavailable => IisErrorCodes.WasNotRunning,
        _ => IisErrorCodes.Unexpected,
    };

    private static bool IsLoadFailure(Exception exception)
    {
        if (exception is TypeLoadException or MissingMethodException or BadImageFormatException or FileLoadException or DllNotFoundException)
        {
            return true;
        }

        return exception is FileNotFoundException file
            && IsMwaAssembly(file.FileName)
            && !MentionsIisConfig(file);
    }

    private static bool IsMwaAssembly(string? fileName) =>
        !string.IsNullOrEmpty(fileName)
        && fileName.ContainsAnyIgnoreCase("Microsoft.Web.Administration");

    private static bool MentionsIisConfig(Exception exception)
    {
        var fileName = (exception as FileNotFoundException)?.FileName;
        return ContainsConfigName(fileName) || ContainsConfigName(exception.Message);
    }

    private static bool ContainsConfigName(string? text) =>
        !string.IsNullOrEmpty(text)
        && text.ContainsAnyIgnoreCase("redirection.config", "applicationHost.config");

    private static bool LooksLikeAccessDenied(Exception exception) =>
        exception.Message.ContainsAnyIgnoreCase("access is denied")
        || exception.Message.Contains("拒绝访问", StringComparison.Ordinal);
}

internal readonly record struct ReadFault(string TypeName, int HResult, int KindCode);
