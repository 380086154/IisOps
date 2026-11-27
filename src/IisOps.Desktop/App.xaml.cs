using System.IO;
using System.Reflection;
using System.Windows;
using IisOps.Core;
using IisOps.Data;
using IisOps.Infrastructure;

namespace IisOps.Desktop;

public partial class App : Application
{
    private FileLog? _log;

    protected override void OnStartup(StartupEventArgs e)
    {
        _log = new FileLog(Path.Combine(AppContext.BaseDirectory, "logs"));
        DispatcherUnhandledException += (_, args) =>
        {
            try
            {
                _log?.Write("Error", "Terminal", "界面没有完成这次操作");
                _log?.WriteException(args.Exception);
                if (MainWindow is MainWindow window)
                {
                    window.ReportUiFault();
                }
            }
            catch (Exception ex) when (ex is IOException or InvalidOperationException)
            {
            }

            args.Handled = true;
        };
        StartupLog.Write(_log, ProductVersion());
        var provider = new IisStatusProvider(_log);
        var history = new CommandHistory(CommandHistory.DefaultPath);
        var database = OpsDatabase.Open();
        var sites = new IisSiteOperations(_log, database, database);
        Func<TerminalSession> sessions = () => new TerminalSession(
            provider,
            _log,
            () => provider.Source,
            new ShellDirectory(),
            history,
            sites,
            MachineMemory.TotalPhysicalBytes);
        var window = new MainWindow(sessions, sites, _log);
        MainWindow = window;
        window.Show();
        base.OnStartup(e);
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _log?.Dispose();
        base.OnExit(e);
    }

    private static string ProductVersion()
    {
        var version = Assembly.GetExecutingAssembly()
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()
            ?.InformationalVersion;
        return string.IsNullOrWhiteSpace(version) ? "0.1.0" : version;
    }
}
