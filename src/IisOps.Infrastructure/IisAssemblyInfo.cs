using System.Reflection;
using Microsoft.Web.Administration;

namespace IisOps.Infrastructure;

public static class IisAssemblyInfo
{
    public const string PackageVersion = "11.1.0";

    public static string Describe()
    {
        var assembly = typeof(ServerManager).Assembly;
        var version = assembly.GetName().Version?.ToString() ?? "未知";
        var location = string.IsNullOrEmpty(assembly.Location) ? "未知" : assembly.Location;
        return $"包版本={PackageVersion} 程序集版本={version} 位置={location}";
    }
}
