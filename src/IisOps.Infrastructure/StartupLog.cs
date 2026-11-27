namespace IisOps.Infrastructure;

public static class StartupLog
{
    public static void Write(IisOps.Core.IDiagnosticLog log, string productVersion)
    {
        log.Write("Information", "Startup", $"产品版本 {productVersion}");
        log.Write("Information", "Startup", $"运行时 {System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription}");
        log.Write("Information", "Startup", $"操作系统 {System.Runtime.InteropServices.RuntimeInformation.OSDescription}");
        log.Write("Information", "Startup", $"进程位数 {(Environment.Is64BitProcess ? "64" : "32")}");
        log.Write("Information", "Startup", $"用户 {ReadFact(WindowsFacts.UserName)}");
        log.Write("Information", "Startup", $"Administrators 角色 {ReadFact(WindowsFacts.AdministratorsRole)}");
        log.Write("Information", "Startup", $"Administrators 组成员 {ReadFact(WindowsFacts.AdministratorMembership)}");
        log.Write("Information", "Startup", $"令牌已提升 {ReadFact(WindowsFacts.TokenElevated)}");
        log.Write("Information", "Startup", ReadFact(IisAssemblyInfo.Describe));
        var localDll = IisPaths.LocalWebAdministrationDll;
        log.Write("Information", "Startup", $"本机 DLL 存在={(File.Exists(localDll) ? "true" : "false")} 路径={localDll}");
        log.Write("Information", "Startup", $"服务 WAS 状态={ReadFact(() => WindowsFacts.ServiceStatus("WAS"))}");
        log.Write("Information", "Startup", $"服务 W3SVC 状态={ReadFact(() => WindowsFacts.ServiceStatus("W3SVC"))}");
    }

    private static string ReadFact(Func<string> read)
    {
        try
        {
            return read();
        }
        catch (Exception ex)
        {
            return $"未知 类型={ex.GetType().FullName} HResult=0x{ex.HResult:X8}";
        }
    }
}
