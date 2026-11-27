namespace IisOps.Infrastructure;

public static class IisPaths
{
    public static string LocalWebAdministrationDll
    {
        get
        {
            var windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            return Path.Combine(windows, "System32", "inetsrv", "Microsoft.Web.Administration.dll");
        }
    }
}
