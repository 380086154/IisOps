namespace IisOps.Core;

public static class IisErrorCodes
{
    public const int Success = 0;
    public const int Unexpected = 1;
    public const int IisNotInstalled = 2;
    public const int AccessDenied = 3;
    public const int WasNotRunning = 4;
    public const int ServiceUnavailable = 5;

    public static string Name(int code) => code switch
    {
        IisNotInstalled => nameof(IisNotInstalled),
        AccessDenied => nameof(AccessDenied),
        WasNotRunning => nameof(WasNotRunning),
        ServiceUnavailable => nameof(ServiceUnavailable),
        Success => nameof(Success),
        _ => nameof(Unexpected),
    };
}

public readonly record struct IisFailure(int ExitCode, string Code, string Message)
{
    public static IisFailure For(int exitCode) => exitCode switch
    {
        IisErrorCodes.IisNotInstalled => new(
            exitCode,
            IisErrorCodes.Name(exitCode),
            "IIS 管理组件不可用。这次失败不是空站点列表。"),
        IisErrorCodes.AccessDenied => new(
            exitCode,
            IisErrorCodes.Name(exitCode),
            "当前进程读不到 IIS 配置。请用已经提升的管理员身份重新运行。"),
        IisErrorCodes.WasNotRunning => new(
            exitCode,
            IisErrorCodes.Name(exitCode),
            "Windows Process Activation Service 没有提供可读的 IIS 运行时状态。"),
        IisErrorCodes.ServiceUnavailable => new(
            exitCode,
            IisErrorCodes.Name(exitCode),
            "连接不到 IisOps.Service。请确认服务已启动，并检查服务地址和密钥。"),
        _ => new(
            IisErrorCodes.Unexpected,
            IisErrorCodes.Name(IisErrorCodes.Unexpected),
            "采集失败。日志里有异常类型和 HResult。"),
    };
}

public static class CollectionResult
{
    public static IisFailure? HardFailure(int attempts, int successes, bool sawAccessDenied, bool sawWasNotRunning)
    {
        if (attempts <= 0 || successes > 0)
        {
            return null;
        }

        var code = sawAccessDenied && !sawWasNotRunning
            ? IisErrorCodes.AccessDenied
            : sawWasNotRunning
                ? IisErrorCodes.WasNotRunning
                : IisErrorCodes.Unexpected;
        return IisFailure.For(code);
    }
}

public sealed class IisCollectionException : Exception
{
    public IisCollectionException(IisFailure failure, Exception? inner = null, IisSnapshot? partial = null)
        : base(failure.Message, inner)
    {
        Failure = failure;
        Partial = partial;
    }

    public IisFailure Failure { get; }

    public IisSnapshot? Partial { get; }
}
