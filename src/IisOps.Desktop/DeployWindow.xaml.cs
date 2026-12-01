using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using IisOps.Core;
using IisOps.Infrastructure;
using Microsoft.Win32;

namespace IisOps.Desktop;

public partial class DeployWindow : Window
{
    private readonly ISiteOperations _sites;
    private readonly string _site;
    private readonly List<string> _log = [];
    private DeployKind _kind;
    private string? _archive;
    private bool _deploying;

    public DeployWindow(ISiteOperations sites, string site, DeployKind kind)
    {
        _sites = sites;
        _site = site;
        _kind = kind == DeployKind.Path ? DeployKind.Frontend : kind;
        InitializeComponent();
        SiteName.Text = site;
        RefreshPaths();
        Select(_kind);
        Loaded += async (_, _) =>
        {
            if (CurrentPath() is null && !ChoosePath())
            {
                DialogResult = false;
                Close();
                return;
            }

            RefreshPaths();
            Select(_kind);
            await Task.CompletedTask;
        };
    }

    public IReadOnlyList<string> Lines { get; private set; } = [];

    private void RefreshPaths()
    {
        FrontendPath.Text = _sites.DeployPath(_site, true) ?? "未设置";
        BackendPath.Text = _sites.DeployPath(_site, false) ?? "未设置";
    }

    private void Select(DeployKind kind)
    {
        _kind = kind;
        Paint(FrontendCard, kind == DeployKind.Frontend);
        Paint(BackendCard, kind == DeployKind.Backend);
        var card = kind == DeployKind.Frontend ? FrontendCard : BackendCard;
        card.Focus();
    }

    private static void Paint(System.Windows.Controls.Border card, bool selected)
    {
        card.BorderBrush = new SolidColorBrush(selected ? Color.FromRgb(58, 150, 221) : Color.FromRgb(58, 58, 58));
        card.Background = new SolidColorBrush(selected ? Color.FromRgb(22, 36, 48) : Color.FromRgb(28, 28, 28));
    }

    private string? CurrentPath() => _sites.DeployPath(_site, _kind == DeployKind.Frontend);

    private void Frontend_Click(object sender, MouseButtonEventArgs e)
    {
        Select(DeployKind.Frontend);
        if (CurrentPath() is null)
        {
            ChoosePath();
        }
    }

    private void Backend_Click(object sender, MouseButtonEventArgs e)
    {
        Select(DeployKind.Backend);
        if (CurrentPath() is null)
        {
            ChoosePath();
        }
    }

    private void Path_Click(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount < 2)
        {
            return;
        }

        e.Handled = true;
        var frontend = ReferenceEquals(sender, FrontendPath);
        Select(frontend ? DeployKind.Frontend : DeployKind.Backend);
        OpenFolder(_sites.DeployPath(_site, frontend));
    }

    private void OpenFolder(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            StatusLine.Text = "还没有设置目录。";
            return;
        }

        Process.Start(new ProcessStartInfo("explorer.exe", "\"" + path + "\"") { UseShellExecute = true });
    }

    private void CopyPath_Executed(object sender, ExecutedRoutedEventArgs e)
    {
        var path = CurrentPath();
        if (string.IsNullOrWhiteSpace(path))
        {
            return;
        }

        Clipboard.SetText(path);
        e.Handled = true;
    }

    private void ChangeFrontend_Click(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        Select(DeployKind.Frontend);
        ChoosePath();
    }

    private void ChangeBackend_Click(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        Select(DeployKind.Backend);
        ChoosePath();
    }

    private bool ChoosePath()
    {
        var dialog = new OpenFolderDialog { Title = _kind == DeployKind.Frontend ? "设置 Frontend 目录" : "设置 Backend 目录" };
        var start = FolderStart();
        if (!string.IsNullOrWhiteSpace(start))
        {
            dialog.InitialDirectory = start;
        }

        if (dialog.ShowDialog(this) != true || string.IsNullOrWhiteSpace(dialog.FolderName))
        {
            return false;
        }

        _sites.SetDeployPath(_site, _kind == DeployKind.Frontend, dialog.FolderName);
        RefreshPaths();
        return true;
    }

    private string? FolderStart()
    {
        var root = _sites.RootPath(_site);
        if (!string.IsNullOrWhiteSpace(root) && Directory.Exists(root))
        {
            return root;
        }

        var current = CurrentPath();
        if (string.IsNullOrWhiteSpace(current))
        {
            return null;
        }

        var parent = Directory.GetParent(current)?.FullName;
        if (!string.IsNullOrWhiteSpace(parent) && Directory.Exists(parent))
        {
            return parent;
        }

        return Directory.Exists(current) ? current : null;
    }

    private void Browse_Click(object sender, MouseButtonEventArgs e)
    {
        var dialog = new OpenFileDialog { Filter = "ZIP, 7Z, RAR|*.zip;*.7z;*.rar" };
        if (dialog.ShowDialog(this) == true)
        {
            SetArchive(dialog.FileName);
        }
    }

    private void DropZone_DragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private void DropZone_Drop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(DataFormats.FileDrop) is string[] files && files.Length > 0)
        {
            SetArchive(files[0]);
        }
    }

    private void SetArchive(string path)
    {
        _archive = path;
        ArchiveName.Text = Path.GetFileName(path);
    }

    private async void Deploy_Click(object sender, RoutedEventArgs e)
    {
        var hasFile = !string.IsNullOrWhiteSpace(_archive) && File.Exists(_archive);
        var url = ArchiveUrl.Text.Trim();
        var hasUrl = url.Length > 0;
        if (hasFile == hasUrl)
        {
            StatusLine.Text = hasFile ? "压缩包和 URL 只能填一个。" : "请拖放压缩包，或填写 URL。";
            return;
        }

        if (hasUrl && !ArchiveUrls.IsRemote(url))
        {
            StatusLine.Text = "URL 需要以 http 或 https 开头。";
            return;
        }

        var destination = CurrentPath();
        if (string.IsNullOrWhiteSpace(destination))
        {
            if (!ChoosePath())
            {
                return;
            }

            destination = CurrentPath();
        }

        if (string.IsNullOrWhiteSpace(destination))
        {
            return;
        }

        DeployButton.IsEnabled = false;
        _deploying = true;
        _log.Clear();
        try
        {
            var frontend = _sites.DeployPath(_site, true);
            var backend = _sites.DeployPath(_site, false);
            var same = !string.IsNullOrWhiteSpace(frontend) && string.Equals(frontend, backend, StringComparison.OrdinalIgnoreCase);
            var warn = _kind == DeployKind.Frontend && !same;
            var deployed = await _sites.DeployAsync(
                new DeployCall(
                    _site,
                    hasUrl ? url : _archive ?? "",
                    destination,
                    _kind != DeployKind.Frontend,
                    warn,
                    () => Dispatcher.Invoke(() => MessageBox.Show(this, "压缩包含有 dll，确认覆盖到 Frontend 目录？", "Deploy", MessageBoxButton.YesNo, MessageBoxImage.Warning) == MessageBoxResult.Yes),
                    _kind == DeployKind.Backend ? "backend" : "frontend",
                    Report));
            Lines = deployed;
            ShowLog(Lines);
            _deploying = false;
            DialogResult = true;
            Close();
        }
        catch (Exception ex) when (ex is IOException or HttpRequestException or InvalidOperationException or TaskCanceledException)
        {
            Report("下载没有完成。", false);
            DeployButton.IsEnabled = true;
            _deploying = false;
        }
    }

    private void Report(string line, bool replace)
    {
        Dispatcher.Invoke(() =>
        {
            if (replace && _log.Count > 0)
            {
                _log[^1] = line;
            }
            else
            {
                _log.Add(line);
            }

            ShowLog(_log);
        });
    }

    private void ShowLog(IReadOnlyList<string> lines)
    {
        StatusLine.Text = string.Join(Environment.NewLine, lines);
        StatusLine.ScrollToEnd();
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        if (_deploying)
        {
            return;
        }

        DialogResult = false;
        Close();
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Cancel_Click(sender, e);

    private void Window_Closing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        if (_deploying)
        {
            e.Cancel = true;
        }
    }

    private void Title_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is System.Windows.Controls.Button)
        {
            return;
        }

        DragMove();
    }

    private void Window_SourceInitialized(object? sender, EventArgs e)
    {
        var preference = 2;
        _ = DwmSetWindowAttribute(new System.Windows.Interop.WindowInteropHelper(this).Handle, 33, ref preference, sizeof(int));
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);
}
