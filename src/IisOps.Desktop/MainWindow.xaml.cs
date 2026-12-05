using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shell;
using IisOps.Core;
using IisOps.Desktop.Remote;

namespace IisOps.Desktop;

public partial class MainWindow : Window
{
    // Tab strip sizes. Edit these if the tabs, close mark, or add button feel off.
    private const double TabMinWidth = 200;
    private const double TabCloseSize = 30;
    private const double TabAddSize = 34;
    private const double TabMoreSize = 34;

    private readonly Func<ClientSettings, TerminalEnvironment> _environments;
    private readonly FileLog _log;
    private readonly string _windowSizePath;
    private readonly List<TerminalTab> _tabs = [];
    private ClientSettings _settings;
    private TerminalEnvironment _environment;
    private CancellationTokenSource? _check;

    public MainWindow(ClientSettings settings, Func<ClientSettings, TerminalEnvironment> environments, FileLog log)
        : this(settings, environments, log, WindowSizeStore.DefaultPath)
    {
    }

    public MainWindow(ClientSettings settings, Func<ClientSettings, TerminalEnvironment> environments, FileLog log, string windowSizePath)
    {
        _settings = settings;
        _environments = environments;
        _environment = environments(settings);
        _log = log;
        _windowSizePath = windowSizePath;
        InitializeComponent();
        StateChanged += (_, _) =>
        {
            UpdateChrome();
            Dispatcher.BeginInvoke(FocusActiveTerminal, System.Windows.Threading.DispatcherPriority.Input);
        };
        Closed += (_, _) =>
        {
            _check?.Cancel();
            _environment.Dispose();
        };
        ApplySavedSize();
        UpdateChrome();
        AddTab();
        ReportEnvironment();
    }

    private ISiteOperations Sites => _environment.Sites;

    /// <summary>切换本机 / 服务端环境：关掉所有选项卡，按新环境重新开一个，相当于终端回到初始状态。</summary>
    private void SwitchEnvironment(ClientSettings settings)
    {
        _check?.Cancel();
        var previous = _environment;
        _settings = settings;
        _environment = _environments(settings);
        foreach (var tab in _tabs.ToArray())
        {
            tab.View.CancelRun();
            TabStrip.Children.Remove(tab.Header);
            Pages.Children.Remove(tab.View);
        }

        _tabs.Clear();
        previous.Dispose();
        _log.Write("Information", "Terminal", settings.ServerMode ? $"切换到服务端执行 {settings.WebUrl}" : "切换到本机执行");
        AddTab();
        ReportEnvironment();
    }

    private async void ReportEnvironment()
    {
        if (!_environment.Remote)
        {
            return;
        }

        var view = _tabs.LastOrDefault()?.View;
        view?.WriteLines([$"服务端执行：正在连接 {_settings.WebUrl} …"]);
        _check = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var token = _check.Token;
        var environment = _environment;
        EnvironmentCheck check;
        try
        {
            check = await environment.CheckAsync(token);
        }
        catch (OperationCanceledException)
        {
            if (!ReferenceEquals(environment, _environment))
            {
                return;
            }

            check = new EnvironmentCheck(false, ["服务端执行：连接超时。"]);
        }

        if (ReferenceEquals(environment, _environment) && view is not null && _tabs.Any(tab => tab.View == view))
        {
            view.WriteLines(check.Lines, check.Ok ? "Running" : "Error");
        }
    }

    private void OpenSettings()
    {
        var window = new SettingsWindow(_settings, _environments) { Owner = this };
        if (window.ShowDialog() != true)
        {
            return;
        }

        if (!window.Result.TrySave(AppPaths.SettingsFile))
        {
            MessageBox.Show(this, $"设置没有保存到 {AppPaths.SettingsFile}，这次切换只在本次运行有效。", "Settings", MessageBoxButton.OK, MessageBoxImage.Warning);
        }

        SwitchEnvironment(window.Result);
    }

    public void ReportUiFault()
    {
        var view = _tabs.FirstOrDefault(tab => tab.View.Visibility == Visibility.Visible)?.View;
        view?.WriteLines(["这次鼠标操作没有完成，进程还在。"]);
    }

    private void AddTab()
    {
        var session = _environment.Sessions();
        session.Confirm = message => Dispatcher.Invoke(() =>
            MessageBox.Show(this, message, "Deploy", MessageBoxButton.YesNo, MessageBoxImage.Warning) == MessageBoxResult.Yes);
        var view = new TerminalView(session, _log);
        var tab = new TerminalTab(view);
        view.DeployRequested = (site, target) => OpenDeploy(site, target, view);
        view.ExploreRequested = site => Explore(site, view);
        tab.Title.Text = _environment.Title;
        tab.Close.Click += (_, _) => CloseTab(tab);
        TabStrip.Children.Add(tab.Header);
        var add = TabStrip.Children.OfType<Button>().FirstOrDefault(button => button.Tag as string == "+");
        if (add is null)
        {
            add = new Button
            {
                Content = "+",
                Width = TabAddSize,
                Height = TabAddSize,
                Margin = new Thickness(4, 0, 0, 0),
                Tag = "+",
                FontSize = 18,
                Style = (Style)Application.Current.FindResource("CaptionButton"),
            };
            add.Click += (_, _) => AddTab();
            TabStrip.Children.Add(add);
        }

        var more = TabStrip.Children.OfType<Button>().FirstOrDefault(button => button.Tag as string == "more");
        if (more is null)
        {
            more = new Button
            {
                Content = "▾",
                Width = TabMoreSize,
                Height = TabMoreSize,
                Margin = new Thickness(2, 0, 0, 0),
                Tag = "more",
                FontSize = 16,
                Style = (Style)Application.Current.FindResource("CaptionButton"),
            };
            more.Click += (_, _) => OpenMoreMenu(more);
            TabStrip.Children.Add(more);
        }

        TabStrip.Children.Remove(add);
        TabStrip.Children.Remove(more);
        TabStrip.Children.Add(add);
        TabStrip.Children.Add(more);
        Pages.Children.Add(view);
        _tabs.Add(tab);
        Select(tab);
    }

    private void Select(TerminalTab tab)
    {
        foreach (var item in _tabs)
        {
            item.View.Visibility = item == tab ? Visibility.Visible : Visibility.Collapsed;
            item.Header.Background = new SolidColorBrush(item == tab ? Color.FromRgb(12, 12, 12) : Color.FromRgb(32, 32, 32));
        }

        tab.View.FocusInput();
    }

    private void CloseTab(TerminalTab tab)
    {
        TabStrip.Children.Remove(tab.Header);
        Pages.Children.Remove(tab.View);
        var index = _tabs.IndexOf(tab);
        _tabs.Remove(tab);
        if (_tabs.Count == 0)
        {
            Close();
            return;
        }

        Select(_tabs[Math.Clamp(index, 0, _tabs.Count - 1)]);
    }

    private void OpenDeploy(string site, string target, TerminalView view)
    {
        var window = new DeployWindow(Sites, site, target, _environment.Remote) { Owner = this };
        if (window.ShowDialog() == true)
        {
            view.WriteLines(window.Lines);
        }
    }

    private void OpenMoreMenu(Button owner)
    {
        var menu = new ContextMenu { Style = (Style)FindResource("SiteMenu"), PlacementTarget = owner, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
        var settings = new MenuItem { Header = "Settings", Style = (Style)FindResource("SiteMenuItem") };
        settings.Click += (_, _) => OpenSettings();
        menu.Items.Add(settings);
        var about = new MenuItem { Header = "About", Style = (Style)FindResource("SiteMenuItem") };
        about.Click += (_, _) => new AboutWindow { Owner = this }.ShowDialog();
        menu.Items.Add(about);
        menu.IsOpen = true;
    }

    private void Explore(string site, TerminalView view)
    {
        var path = Sites.RootPath(site);
        if (string.IsNullOrWhiteSpace(path))
        {
            view.WriteLines(["找不到站点目录。"]);
            return;
        }

        if (_environment.Remote)
        {
            view.WriteLines([$"服务端站点目录：{path}", "服务端执行模式下不能在本机资源管理器里打开服务器目录。"]);
            return;
        }

        Process.Start(new ProcessStartInfo("explorer.exe", "\"" + path + "\"") { UseShellExecute = true });
        //view.WriteLines(["已打开站点目录。"]);
    }

    private void Title_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject source && Inside(TabStrip, source))
        {
            return;
        }

        if (e.ClickCount == 2)
        {
            ToggleMax();
            return;
        }

        DragMove();
    }

    private static bool Inside(DependencyObject parent, DependencyObject child)
    {
        for (var node = child; node is not null; node = VisualTreeHelper.GetParent(node))
        {
            if (ReferenceEquals(node, parent) || node is Button)
            {
                return true;
            }
        }

        return false;
    }

    private void Min_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    private void Max_Click(object sender, RoutedEventArgs e) => ToggleMax();

    private void Close_Click(object sender, RoutedEventArgs e) => Close();

    private void ToggleMax()
    {
        if (WindowState == WindowState.Maximized)
        {
            WindowState = WindowState.Normal;
            return;
        }

        if (WindowChrome.GetWindowChrome(this) is { } chrome)
        {
            chrome.ResizeBorderThickness = new Thickness(0);
        }

        WindowState = WindowState.Maximized;
    }

    private void UpdateChrome()
    {
        var maximized = WindowState == WindowState.Maximized;
        MaxButton.FontFamily = new FontFamily("Segoe MDL2 Assets");
        MaxButton.Content = maximized ? "\uE923" : "\uE922";
        if (WindowChrome.GetWindowChrome(this) is { } chrome)
        {
            chrome.ResizeBorderThickness = maximized ? new Thickness(0) : new Thickness(6);
        }

        if (!maximized)
        {
            Shell.Margin = new Thickness(0);
            Shell.BorderThickness = new Thickness(1);
            return;
        }

        Shell.BorderThickness = new Thickness(0);
        Dispatcher.BeginInvoke(FitMaximizedWorkArea, System.Windows.Threading.DispatcherPriority.Loaded);
    }

    private void FocusActiveTerminal()
    {
        if (WindowState == WindowState.Minimized)
        {
            return;
        }

        _tabs.FirstOrDefault(tab => tab.View.Visibility == Visibility.Visible)?.View.FocusInput();
    }

    private void FitMaximizedWorkArea()
    {
        if (WindowState != WindowState.Maximized)
        {
            return;
        }

        var work = SystemParameters.WorkArea;
        var extraWidth = Math.Max(0, ActualWidth - work.Width);
        var extraHeight = Math.Max(0, ActualHeight - work.Height);
        Shell.Margin = new Thickness(extraWidth / 2, extraHeight / 2, extraWidth - extraWidth / 2, extraHeight - extraHeight / 2);
    }

    private void Window_SourceInitialized(object? sender, EventArgs e)
    {
        var hwnd = new System.Windows.Interop.WindowInteropHelper(this).Handle;
        var preference = 2;
        _ = DwmSetWindowAttribute(hwnd, 33, ref preference, sizeof(int));
        if (System.Windows.Interop.HwndSource.FromHwnd(hwnd) is { } source)
        {
            source.AddHook(WndProc);
        }
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == 0x0024)
        {
            var monitor = MonitorFromWindow(hwnd, 2);
            var info = new MonitorInfo { cbSize = Marshal.SizeOf<MonitorInfo>() };
            if (monitor != IntPtr.Zero && GetMonitorInfo(monitor, ref info))
            {
                var mmi = Marshal.PtrToStructure<MinMaxInfo>(lParam);
                mmi.ptMaxPosition.x = info.rcWork.left - info.rcMonitor.left;
                mmi.ptMaxPosition.y = info.rcWork.top - info.rcMonitor.top;
                mmi.ptMaxSize.x = info.rcWork.right - info.rcWork.left;
                mmi.ptMaxSize.y = info.rcWork.bottom - info.rcWork.top;
                Marshal.StructureToPtr(mmi, lParam, true);
                handled = true;
            }
        }

        return IntPtr.Zero;
    }

    private void ApplySavedSize()
    {
        var saved = WindowSizeStore.TryRead(_windowSizePath);
        if (saved is null)
        {
            return;
        }

        Width = saved.Width;
        Height = saved.Height;
        if (saved.Maximized)
        {
            WindowState = WindowState.Maximized;
        }
    }

    private void Window_Closing(object sender, System.ComponentModel.CancelEventArgs e)
    {
        var normal = WindowState == WindowState.Normal
            ? new WindowSize(Width, Height, false)
            : new WindowSize(RestoreBounds.Width, RestoreBounds.Height, WindowState == WindowState.Maximized);
        WindowSizeStore.TryWrite(_windowSizePath, normal);
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);

    [DllImport("user32.dll", CharSet = CharSet.Auto)]
    private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);

    [StructLayout(LayoutKind.Sequential)]
    private struct PointNative
    {
        public int x;
        public int y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MinMaxInfo
    {
        public PointNative ptReserved;
        public PointNative ptMaxSize;
        public PointNative ptMaxPosition;
        public PointNative ptMinTrackSize;
        public PointNative ptMaxTrackSize;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RectNative
    {
        public int left;
        public int top;
        public int right;
        public int bottom;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
    private struct MonitorInfo
    {
        public int cbSize;
        public RectNative rcMonitor;
        public RectNative rcWork;
        public int dwFlags;
    }

    private sealed class TerminalTab
    {
        public TerminalTab(TerminalView view)
        {
            View = view;
            Title = new TextBlock
            {
                Margin = new Thickness(6, 0, 6, 0),
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Left,
                Foreground = Brushes.Gainsboro,
                TextTrimming = TextTrimming.CharacterEllipsis,
            };
            Close = new Button
            {
                Content = "×",
                Width = TabCloseSize,
                Height = TabCloseSize,
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Center,
                FontSize = 16,
                Style = (Style)Application.Current.FindResource("CaptionButton"),
            };
            var icon = new Image { Width = 14, Height = 14, Source = AppIcon.Create(), VerticalAlignment = VerticalAlignment.Center };
            var row = new Grid { HorizontalAlignment = HorizontalAlignment.Stretch };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            Grid.SetColumn(icon, 0);
            Grid.SetColumn(Title, 1);
            Grid.SetColumn(Close, 2);
            row.Children.Add(icon);
            row.Children.Add(Title);
            row.Children.Add(Close);
            Header = new Border
            {
                MinWidth = TabMinWidth,
                Margin = new Thickness(0, 0, 4, 0),
                Padding = new Thickness(8, 4, 4, 4),
                CornerRadius = new CornerRadius(7, 7, 0, 0),
                Child = row,
                Cursor = Cursors.Hand,
            };
            Header.MouseLeftButtonDown += (_, args) =>
            {
                if (args.OriginalSource is not Button && Header.Parent is Panel panel)
                {
                    var window = Window.GetWindow(panel);
                    if (window is MainWindow main)
                    {
                        main.Select(this);
                    }
                }
            };
        }

        public TerminalView View { get; }

        public Border Header { get; }

        public TextBlock Title { get; }

        public Button Close { get; }
    }
}
