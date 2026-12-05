using System.Globalization;

namespace IisOps.Core;

public static class SnapshotLog
{
    public static void Write(IDiagnosticLog log, IisSnapshot snapshot)
    {
        foreach (var site in snapshot.Sites)
        {
            var bindings = site.BindingsRead
                ? site.Bindings.Count.ToString(CultureInfo.InvariantCulture)
                : "未读";
            log.Write(
                "Information",
                "Site",
                $"Id={site.Id.ToString(CultureInfo.InvariantCulture)} 名称={LogText.Flat(site.Name)} 原始状态={site.RawState ?? "未读"} 显示状态={site.Status} 绑定数={bindings}");
            foreach (var app in site.Applications)
            {
                log.Write(
                    "Information",
                    "Application",
                    $"站点Id={site.Id.ToString(CultureInfo.InvariantCulture)} 路径={LogText.Flat(app.Path)} 应用程序池={LogText.Flat(app.PoolName)} 显示状态={app.Status}");
            }
        }

        foreach (var pool in snapshot.ApplicationPools)
        {
            var workerCount = pool.WorkersRead
                ? pool.Workers.Count.ToString(CultureInfo.InvariantCulture)
                : "未读";
            log.Write(
                "Information",
                "Pool",
                $"名称={LogText.Flat(pool.Name)} 原始状态={pool.RawState ?? "未读"} 工作进程数={workerCount}");

            foreach (var worker in pool.Workers)
            {
                log.Write(
                    "Information",
                    "Worker",
                    $"应用程序池={LogText.Flat(pool.Name)} PID={worker.ProcessId.ToString(CultureInfo.InvariantCulture)} ProcessGuid={worker.ProcessGuid ?? "未读"} 原始状态={worker.RawState ?? "未读"} {FormatMetrics(worker)}");
            }
        }

        foreach (var warning in snapshot.Warnings)
        {
            log.Write("Warning", "Snapshot", warning);
        }

        log.Write(
            "Information",
            "Snapshot",
            $"站点数={snapshot.Sites.Count.ToString(CultureInfo.InvariantCulture)} 应用程序池数={snapshot.ApplicationPools.Count.ToString(CultureInfo.InvariantCulture)} 警告数={snapshot.Warnings.Count.ToString(CultureInfo.InvariantCulture)}");
    }

    private static string FormatMetrics(WorkerModel worker)
    {
        return string.Join(
            ' ',
            FormatMetric("启动时间", worker.StartedAt?.ToString("yyyy-MM-ddTHH:mm:ss.fffzzz", CultureInfo.InvariantCulture), worker.StartTimeError),
            FormatMetric("工作集", worker.WorkingSetBytes?.ToString(CultureInfo.InvariantCulture), worker.WorkingSetError),
            FormatMetric("私有字节", worker.PrivateBytes?.ToString(CultureInfo.InvariantCulture), worker.PrivateBytesError));
    }

    private static string FormatMetric(string name, string? value, int? error)
    {
        if (value is not null)
        {
            return $"{name}={value}";
        }

        return error is int code
            ? $"{name}=未读 {name}Win32={code.ToString(CultureInfo.InvariantCulture)}"
            : $"{name}=未读";
    }
}
