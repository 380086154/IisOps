namespace IisOps.Core;

public static class AppPaths
{
    public static string DataDirectory => DirectoryFor(AppContext.BaseDirectory);

    public static string DatabaseFile => Path.Combine(DataDirectory, "iisops.db");

    public static string ServiceKeyFile => Path.Combine(DataDirectory, "service.key");

    public static string DeployFilesDirectory => Path.Combine(DataDirectory, "deploy-files");

    public static string UserDirectory =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "IisOps");

    public static string HistoryFile => Path.Combine(UserDirectory, "history.json");

    public static string WindowFile => Path.Combine(UserDirectory, "window.json");

    public static string SettingsFile => Path.Combine(UserDirectory, "settings.json");

    public static string DirectoryFor(string baseDirectory)
    {
        var current = Path.GetFullPath(baseDirectory);
        while (!string.IsNullOrEmpty(current))
        {
            var trimmed = Path.TrimEndingDirectorySeparator(current);
            var name = Path.GetFileName(trimmed);
            if (IsProductFolder(name))
            {
                var parent = Path.GetDirectoryName(trimmed);
                if (string.IsNullOrEmpty(parent))
                {
                    break;
                }

                if (string.Equals(Path.GetFileName(parent), "src", StringComparison.OrdinalIgnoreCase))
                {
                    var repository = Path.GetDirectoryName(parent);
                    if (!string.IsNullOrEmpty(repository))
                    {
                        return Path.Combine(repository, "docs", "Data");
                    }
                }

                return Path.Combine(parent, "Data");
            }

            var next = Path.GetDirectoryName(trimmed);
            if (string.IsNullOrEmpty(next) || next.EqualsIgnoreCase(current))
            {
                break;
            }

            current = next;
        }

        var fallback = Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(Path.GetFullPath(baseDirectory)));
        return Path.Combine(string.IsNullOrEmpty(fallback) ? Path.GetFullPath(baseDirectory) : fallback, "Data");
    }

    private static bool IsProductFolder(string name) =>
        name.EqualsAnyIgnoreCase("IisOps.Desktop", "IisOps.Web", "IisOps.Probe", "IisOps.Service");
}
