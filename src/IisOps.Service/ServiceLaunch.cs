using System.ServiceProcess;
using IisOps.Core;
using Microsoft.Extensions.Hosting.WindowsServices;

namespace IisOps.Service;

/// <summary>
/// 等 Windows 把本服务标成已运行，再开始会碰到 IIS 的工作。
/// 启动握手还没结束时去打开 ServerManager，会和只处理一条控制请求的服务控制管理器互相等待，直到 30 秒超时（事件 7000 / 1053）。
/// </summary>
internal static class ServiceLaunch
{
    public static void AfterRunning(string serviceName, FileLog log, CancellationToken cancellationToken, Action start)
    {
        var thread = new Thread(() => Run(serviceName, log, cancellationToken, start))
        {
            IsBackground = true,
            Name = "IisOps.AfterRunning",
        };
        thread.Start();
    }

    private static void Run(string serviceName, FileLog log, CancellationToken cancellationToken, Action start)
    {
        try
        {
            if (!WaitUntilRunning(serviceName, cancellationToken))
            {
                return;
            }

            start();
            log.Write("Information", "Startup", "服务已运行，采集和保活开始。");
        }
        catch (Exception ex)
        {
            log.WriteException(ex);
        }
    }

    private static bool WaitUntilRunning(string serviceName, CancellationToken cancellationToken)
    {
        if (!OperatingSystem.IsWindows() || !WindowsServiceHelpers.IsWindowsService())
        {
            return !cancellationToken.IsCancellationRequested;
        }

        using var controller = new ServiceController(serviceName);
        var until = DateTimeOffset.UtcNow + TimeSpan.FromSeconds(45);
        while (controller.Status != ServiceControllerStatus.Running)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (DateTimeOffset.UtcNow >= until)
            {
                throw new System.TimeoutException("等待服务进入运行状态超时，采集和保活不会在启动握手期间开始。");
            }

            Thread.Sleep(200);
            controller.Refresh();
        }

        return true;
    }
}
