using System.Collections;
using System.Globalization;
using System.Reflection;
using System.Runtime.Loader;

namespace IisOps.Infrastructure;

internal static class ReflectionReader
{
    private static readonly HashSet<string> AllowedProperties = new(StringComparer.Ordinal)
    {
        "ApplicationPools",
        "Sites",
        "Name",
        "State",
        "WorkerProcesses",
        "ProcessId",
        "ProcessGuid",
        "Id",
        "Applications",
        "Path",
        "ApplicationPoolName",
        "Bindings",
        "Count",
        "Protocol",
        "BindingInformation",
        "ProcessModel",
        "IdleTimeout",
    };

    public static (IReadOnlyList<RawPool> Pools, IReadOnlyList<RawSite> Sites) Read(object manager, CancellationToken cancellationToken = default)
    {
        var pools = new List<RawPool>();
        foreach (var pool in Items(Property(manager, "ApplicationPools")))
        {
            cancellationToken.ThrowIfCancellationRequested();
            pools.Add(ReadPool(pool));
        }

        var sites = new List<RawSite>();
        foreach (var site in Items(Property(manager, "Sites")))
        {
            cancellationToken.ThrowIfCancellationRequested();
            sites.Add(ReadSite(site));
        }

        return (pools, sites);
    }

    private static RawPool ReadPool(object pool)
    {
        var name = Property(pool, "Name") as string ?? "";
        var state = Try(() => Property(pool, "State")?.ToString(), out var stateFault);
        IReadOnlyList<RawWorker>? workers = null;
        ReadFault? workersFault = null;
        var workerFaults = new List<ReadFault>();
        var list = new List<RawWorker>();
        if (!Try(() => Property(pool, "WorkerProcesses"), out var workerCollection, out var collectionFault))
        {
            workersFault = collectionFault;
        }
        else
        {
            try
            {
                foreach (var worker in Items(workerCollection))
                {
                    if (!Try(() => Property(worker, "ProcessId"), out var processIdValue, out var processFault))
                    {
                        workerFaults.Add(processFault!.Value);
                        continue;
                    }

                    var processGuid = Try(() => FormatGuid(Property(worker, "ProcessGuid")), out var guidFault);
                    if (guidFault is not null)
                    {
                        workerFaults.Add(guidFault.Value);
                    }

                    var workerState = Try(() => Property(worker, "State")?.ToString(), out var workerStateFault);
                    if (workerStateFault is not null)
                    {
                        workerFaults.Add(workerStateFault.Value);
                    }

                    list.Add(new RawWorker(Convert.ToInt32(processIdValue, CultureInfo.InvariantCulture), processGuid, workerState));
                }

                workers = list;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                workersFault = FailureClassification.ToFault(ex);
                workers = list.Count == 0 ? null : list;
            }
        }

        return new RawPool(name, state, stateFault, workers, workersFault, workerFaults, IdleOf(pool));
    }

    private static RawSite ReadSite(object site)
    {
        var id = Convert.ToInt64(Property(site, "Id"), CultureInfo.InvariantCulture);
        var name = Property(site, "Name") as string ?? "";
        var state = Try(() => Property(site, "State")?.ToString(), out var stateFault);
        IReadOnlyList<RawBinding>? bindings = null;
        ReadFault? bindingFault = null;
        if (!Try(() => Property(site, "Bindings"), out var bindingCollection, out var bindingsFault))
        {
            bindingFault = bindingsFault;
        }
        else
        {
            try
            {
                var list = new List<RawBinding>();
                foreach (var binding in Items(bindingCollection))
                {
                    var protocol = Property(binding, "Protocol") as string ?? "";
                    var information = Property(binding, "BindingInformation") as string ?? "";
                    list.Add(new RawBinding(protocol, information));
                }

                bindings = list;
            }
            catch (Exception ex)
            {
                bindingFault = FailureClassification.ToFault(ex);
            }
        }

        var apps = new List<RawApp>();
        foreach (var application in Items(Property(site, "Applications")))
        {
            var path = Property(application, "Path") as string ?? "";
            var poolName = Property(application, "ApplicationPoolName") as string ?? "";
            apps.Add(new RawApp(path, poolName));
        }

        return new RawSite(id, name, state, stateFault, apps, bindings, bindingFault);
    }

    private static string? FormatGuid(object? value) => value switch
    {
        null => null,
        Guid guid => guid.ToString("D"),
        _ => value.ToString(),
    };

    private static TimeSpan? IdleOf(object pool)
    {
        try
        {
            var model = Property(pool, "ProcessModel");
            return model is null ? null : Property(model, "IdleTimeout") as TimeSpan?;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return null;
        }
    }

    private static object? Property(object instance, string name)
    {
        if (!AllowedProperties.Contains(name))
        {
            throw new InvalidOperationException("请求了不允许读取的属性。");
        }

        var property = instance.GetType().GetProperty(name, BindingFlags.Instance | BindingFlags.Public)
            ?? throw new MissingMemberException(instance.GetType().FullName, name);
        return property.GetValue(instance);
    }

    private static List<object> Items(object? collection)
    {
        if (collection is not IEnumerable enumerable)
        {
            return [];
        }

        var list = new List<object>();
        foreach (var item in enumerable)
        {
            if (item is not null)
            {
                list.Add(item);
            }
        }

        return list;
    }

    private static string? Try(Func<string?> read, out ReadFault? fault)
    {
        try
        {
            fault = null;
            return read();
        }
        catch (Exception ex)
        {
            fault = FailureClassification.ToFault(ex);
            return null;
        }
    }

    private static bool Try(Func<object?> read, out object? value, out ReadFault? fault)
    {
        try
        {
            value = read();
            fault = null;
            return true;
        }
        catch (Exception ex)
        {
            value = null;
            fault = FailureClassification.ToFault(ex);
            return false;
        }
    }
}

internal sealed class LocalMwaSession : IDisposable
{
    private readonly AssemblyLoadContext _context;
    private readonly object _manager;

    private LocalMwaSession(AssemblyLoadContext context, object manager)
    {
        _context = context;
        _manager = manager;
    }

    public object Manager => _manager;

    public static LocalMwaSession Open(string path)
    {
        var context = new AssemblyLoadContext("IisOps.LocalMwa", isCollectible: true);
        try
        {
            var assembly = context.LoadFromAssemblyPath(path);
            var type = assembly.GetType("Microsoft.Web.Administration.ServerManager", throwOnError: true)
                ?? throw new TypeLoadException("Microsoft.Web.Administration.ServerManager");
            var manager = Activator.CreateInstance(type) ?? throw new InvalidOperationException("无法构造 ServerManager。");
            return new LocalMwaSession(context, manager);
        }
        catch
        {
            context.Unload();
            throw;
        }
    }

    public void Dispose()
    {
        try
        {
            if (_manager is IDisposable disposable)
            {
                disposable.Dispose();
            }
        }
        finally
        {
            try
            {
                _context.Unload();
            }
            catch (InvalidOperationException)
            {
                // 本机 COM 句柄可能仍被运行时引用。进程退出时一起释放。
            }
        }
    }
}
