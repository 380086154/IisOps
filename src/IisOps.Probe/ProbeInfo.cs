using System.Reflection;

namespace IisOps.Probe;

internal static class ProbeInfo
{
    public const string PackageVersion = "11.1.0";

    public static string ProductVersion()
    {
        var version = Assembly.GetExecutingAssembly()
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()
            ?.InformationalVersion;
        return string.IsNullOrWhiteSpace(version) ? "0.1.0" : version;
    }
}
