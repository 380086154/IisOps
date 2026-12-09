using System.Globalization;
using System.Text;

namespace IisOps.Core;

/// <summary>
/// 站点是否发生变化主要看运行结构：状态、绑定、应用程序、进程号和启动时间；
/// 另外内存变化超过 5 MB 时也视为有变化，以便页面看到贴近真实的内存数据。
/// </summary>
public static class SiteChangeFingerprint
{
    public const long MemoryDeltaThresholdBytes = 5L * 1024 * 1024;

    public static bool MemoryChanged(SiteModel previous, SiteModel current) =>
        Math.Abs((previous.WorkingSetBytes ?? 0) - (current.WorkingSetBytes ?? 0)) > MemoryDeltaThresholdBytes;

    public static string Of(SiteModel site)
    {
        var builder = new StringBuilder();
        builder.Append(site.Id.ToString(CultureInfo.InvariantCulture)).Append('\u001f')
            .Append(site.Name).Append('\u001f')
            .Append(site.RawState).Append('\u001f')
            .Append(site.Status).Append('\u001f')
            .Append(site.BindingsRead).Append('\n');

        foreach (var application in site.Applications
            .OrderBy(item => item.Path, StringComparer.OrdinalIgnoreCase)
            .ThenBy(item => item.PoolName, StringComparer.OrdinalIgnoreCase))
        {
            builder.Append(application.Path).Append('\u001f')
                .Append(application.PoolName).Append('\u001f')
                .Append(application.Status).Append('\n');
        }

        builder.Append('\u001e');
        if (site.BindingsRead)
        {
            foreach (var binding in site.Bindings
                .OrderBy(item => item.Protocol, StringComparer.OrdinalIgnoreCase)
                .ThenBy(item => item.Information, StringComparer.Ordinal))
            {
                builder.Append(binding.Protocol).Append('\u001f').Append(binding.Information).Append('\n');
            }
        }

        builder.Append('\u001e');
        foreach (var worker in site.AttachedWorkers
            .OrderBy(item => item.ProcessId)
            .ThenBy(item => item.ProcessGuid, StringComparer.Ordinal))
        {
            builder.Append(worker.ProcessId.ToString(CultureInfo.InvariantCulture)).Append('\u001f')
                .Append(worker.ProcessGuid).Append('\u001f')
                .Append(worker.RawState).Append('\u001f')
                .Append(worker.StartedAt?.UtcTicks.ToString(CultureInfo.InvariantCulture)).Append('\n');
        }

        return builder.ToString();
    }
}
