using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using IisOps.Core;
using IisOps.Desktop.Remote;
using Microsoft.Win32;

namespace IisOps.Desktop;

public partial class DeployWindow : Window
{
    private readonly ISiteOperations _sites;
    private readonly string _site;
    private readonly bool _remote;
    private readonly List<string> _log = [];
    private readonly List<StagedFile> _files = [];
    private List<DeployTarget> _targets = [];
    private long _siteId;
    private int _selected;
    private bool _fromFolder;
    private bool _deploying;
    private bool _aligning;
    private double _alignedWidth = -1;

    public DeployWindow(ISiteOperations sites, string site, string target, bool remote = false)
    {
        _sites = sites;
        _site = site;
        _remote = remote;
        InitializeComponent();
        SiteName.Text = site;
        ReloadTargets(target);
        TargetPanel.SizeChanged += (_, _) => AlignTargetCards();
        Loaded += (_, _) => AlignTargetCards();
        Loaded += (_, _) => AttachScrollChrome();
        Loaded += (_, _) =>
        {
            if (string.IsNullOrWhiteSpace(CurrentPath()) && !ChoosePath())
            {
                DialogResult = false;
                Close();
            }
        };
    }

    public IReadOnlyList<string> Lines { get; private set; } = [];

    private DeployTarget Current => _targets[Math.Clamp(_selected, 0, Math.Max(0, _targets.Count - 1))];

    private string? CurrentPath() => _targets.Count == 0 ? null : Current.Path;

    private void ReloadTargets(string? selectName)
    {
        try
        {
            _siteId = _sites.SiteId(_site);
            _targets = _siteId == 0
                ? []
                : _sites.Targets(_siteId).OrderBy(item => item.Sort).ThenBy(item => item.Name, StringComparer.OrdinalIgnoreCase).ToList();
        }
        catch (Exception ex) when (ex is RemoteException or IOException)
        {
            StatusLine.Text = ex.Message;
            _targets = [];
        }

        if (_siteId == 0 && string.IsNullOrWhiteSpace(StatusLine.Text))
        {
            StatusLine.Text = "找不到这个站点。";
        }

        if (_targets.Count == 0)
        {
            _targets = DeployTargetRules.Defaults(null, null).ToList();
        }

        var index = string.IsNullOrWhiteSpace(selectName)
            ? 0
            : _targets.FindIndex(item => DeployTargetRules.Same(item.Name, selectName));
        _selected = index < 0 ? 0 : index;
        BuildTargets();
    }

    private void BuildTargets()
    {
        TargetPanel.Children.Clear();
        for (var index = 0; index < _targets.Count; index++)
        {
            TargetPanel.Children.Add(BuildCard(index));
        }

        _alignedWidth = -1;
        AlignTargetCards();
    }

    /// <summary>同一行的卡片拉成一样高，操作行贴在卡片底部。</summary>
    private void AlignTargetCards()
    {
        if (_aligning || !IsLoaded || TargetPanel.ActualWidth <= 0 || Math.Abs(TargetPanel.ActualWidth - _alignedWidth) < 0.5)
        {
            return;
        }

        _aligning = true;
        try
        {
            var cards = TargetPanel.Children.OfType<Border>().ToList();
            foreach (var card in cards)
            {
                card.ClearValue(FrameworkElement.HeightProperty);
            }

            TargetPanel.UpdateLayout();
            foreach (var group in cards.GroupBy(card => Math.Round(card.TranslatePoint(new System.Windows.Point(0, 0), TargetPanel).Y)))
            {
                var height = group.Max(card => card.ActualHeight);
                foreach (var card in group)
                {
                    card.Height = height;
                }
            }

            _alignedWidth = TargetPanel.ActualWidth;
        }
        finally
        {
            _aligning = false;
        }
    }

    private Border BuildCard(int index)
    {
        var target = _targets[index];
        var selected = index == _selected;
        var card = new Border
        {
            Width = 280,
            Margin = new Thickness(0, 0, 8, 8),
            Padding = new Thickness(12),
            CornerRadius = new CornerRadius(8),
            BorderThickness = new Thickness(1),
            BorderBrush = BrushOf(selected ? "#3A96DD" : "#3A3A3A"),
            Background = BrushOf(selected ? "#162430" : "#1C1C1C"),
            Cursor = Cursors.Hand,
        };
        var name = new TextBlock
        {
            Text = DeployTargetRules.Display(target.Name),
            FontSize = 15,
            FontWeight = FontWeights.SemiBold,
            Foreground = BrushOf("#E5E5E5"),
            TextTrimming = TextTrimming.CharacterEllipsis,
            ToolTip = target.Name,
        };
        var captured = index;
        var path = new TextBlock
        {
            Text = string.IsNullOrWhiteSpace(target.Path) ? "未设置" : target.Path,
            Margin = new Thickness(0, 6, 0, 0),
            Foreground = BrushOf("#8A8A8A"),
            TextWrapping = TextWrapping.Wrap,
        };
        path.MouseLeftButtonDown += (_, e) =>
        {
            if (e.ClickCount < 2)
            {
                return;
            }

            e.Handled = true;
            Select(captured);
            OpenOrCopy(target.Path);
        };

        var tags = new WrapPanel { Margin = new Thickness(0, 6, 0, 0) };
        if (target.Restart)
        {
            tags.Children.Add(Badge("部署后重启"));
        }

        var versionRule = VersionBumpRules.Parse(target.VersionRule);
        if (versionRule is not null)
        {
            tags.Children.Add(Badge("版本号更新", versionRule.File));
        }

        var links = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        links.Children.Add(Link("编辑", () => EditTarget(captured)));
        var moreButton = Link("▾", () => { });
        moreButton.Click += (sender, e) =>
        {
            e.Handled = true;
            var menu = new ContextMenu { PlacementTarget = (UIElement)sender, Placement = PlacementMode.Bottom };
            var left = new MenuItem { Header = "左移", IsEnabled = captured > 0 };
            left.Click += (_, _) => Move(captured, -1);
            var right = new MenuItem { Header = "右移", IsEnabled = captured < _targets.Count - 1 };
            right.Click += (_, _) => Move(captured, 1);
            var del = new MenuItem { Header = "删除", IsEnabled = _targets.Count > 1 };
            del.Click += (_, _) => Remove(captured);
            menu.Items.Add(left);
            menu.Items.Add(right);
            menu.Items.Add(del);
            menu.IsOpen = true;
        };
        links.Children.Add(moreButton);

        var tools = new DockPanel { Margin = new Thickness(0, 8, 0, 0), LastChildFill = false };
        DockPanel.SetDock(links, Dock.Left);
        tools.Children.Add(links);

        var body = new StackPanel();
        body.Children.Add(path);
        if (tags.Children.Count > 0)
        {
            body.Children.Add(tags);
        }

        var stack = new Grid();
        stack.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        stack.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        stack.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Grid.SetRow(body, 1);
        Grid.SetRow(tools, 2);
        body.VerticalAlignment = VerticalAlignment.Top;
        stack.Children.Add(name);
        stack.Children.Add(body);
        stack.Children.Add(tools);
        card.Child = stack;
        card.MouseLeftButtonDown += (_, _) => Select(captured);
        return card;
    }

    private static Border Badge(string text, string? tip = null) => new()
    {
        Margin = new Thickness(0, 0, 6, 4),
        Padding = new Thickness(7, 1, 7, 1),
        CornerRadius = new CornerRadius(999),
        Background = BrushOf("#262626"),
        BorderBrush = BrushOf("#3A3A3A"),
        BorderThickness = new Thickness(1),
        ToolTip = tip,
        Child = new TextBlock { Text = text, FontSize = 11, Foreground = BrushOf("#A8A8A8") },
    };

    private void EditTarget(int index)
    {
        if (index < 0 || index >= _targets.Count)
        {
            return;
        }

        Select(index);
        var previous = _targets[index];
        var dialog = new TargetEditWindow(previous, creating: false, _remote) { Owner = this };
        if (dialog.ShowDialog() != true || dialog.Result is null)
        {
            return;
        }

        _targets[index] = dialog.Result;
        if (!PersistItem(index))
        {
            _targets[index] = previous;
        }

        BuildTargets();
    }

    private Button Link(string text, Action action)
    {
        var button = new Button
        {
            Content = text,
            Margin = new Thickness(0, 0, 8, 0),
            Padding = new Thickness(0),
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Foreground = BrushOf("#3A96DD"),
            Cursor = Cursors.Hand,
            Focusable = false,
        };
        button.Click += (_, e) =>
        {
            e.Handled = true;
            action();
        };
        return button;
    }

    private void Select(int index)
    {
        if (index < 0 || index >= _targets.Count || index == _selected)
        {
            _selected = Math.Clamp(index, 0, Math.Max(0, _targets.Count - 1));
            return;
        }

        _selected = index;
        BuildTargets();
    }

    private void Rename(int index, string name)
    {
        if (index < 0 || index >= _targets.Count)
        {
            return;
        }

        var next = name.Trim();
        var previous = _targets[index].Name;
        if (next == previous)
        {
            return;
        }

        _targets[index] = _targets[index] with { Name = next };
        if (!PersistItem(index))
        {
            ReloadTargets(previous);
        }
        else
        {
            BuildTargets();
        }
    }

    private void SetRestart(int index, bool restart)
    {
        if (index < 0 || index >= _targets.Count || _targets[index].Restart == restart)
        {
            return;
        }

        _targets[index] = _targets[index] with { Restart = restart };
        if (!PersistItem(index))
        {
            ReloadTargets(_targets[index].Name);
        }
        else
        {
            BuildTargets();
        }
    }

    private void Move(int index, int delta)
    {
        var next = index + delta;
        if (index < 0 || next < 0 || next >= _targets.Count)
        {
            return;
        }

        var moving = _targets[index];
        var other = _targets[next];
        _targets[index] = other with { Sort = moving.Sort };
        _targets[next] = moving with { Sort = other.Sort };
        _selected = next;
        var orders = new List<TargetOrder>();
        if (_targets[index].Id > 0)
        {
            orders.Add(new TargetOrder(_targets[index].Id, _targets[index].Sort));
        }

        if (_targets[next].Id > 0)
        {
            orders.Add(new TargetOrder(_targets[next].Id, _targets[next].Sort));
        }

        if (orders.Count > 0 && !PersistOrder(orders))
        {
            ReloadTargets(moving.Name);
            return;
        }

        BuildTargets();
    }

    private void Remove(int index)
    {
        if (_targets.Count <= 1)
        {
            StatusLine.Text = "至少保留一个部署项。";
            return;
        }

        var target = _targets[index];
        var select = index == _selected ? null : Current.Name;
        if (target.Id > 0)
        {
            try
            {
                _sites.DeleteTarget(target.Id);
            }
            catch (Exception ex) when (ex is RemoteException or IOException or UnauthorizedAccessException)
            {
                StatusLine.Text = "部署项没有删除：" + ex.Message;
                return;
            }
        }

        _targets.RemoveAt(index);
        _selected = Math.Clamp(index == _selected ? index : _targets.FindIndex(item => DeployTargetRules.Same(item.Name, select)), 0, _targets.Count - 1);
        BuildTargets();
    }

    private void AddTarget_Click(object sender, RoutedEventArgs e)
    {
        var sort = _targets.Count == 0 ? 0 : _targets.Max(item => item.Sort) + 1;
        var name = "_Item";
        var suffix = 2;
        while (_targets.Any(item => DeployTargetRules.Same(item.Name, name)))
        {
            name = "_Item" + suffix.ToString(System.Globalization.CultureInfo.InvariantCulture);
            suffix++;
        }

        var draft = new DeployTarget(name, null, false, sort);
        var dialog = new TargetEditWindow(draft, creating: true, _remote) { Owner = this };
        if (dialog.ShowDialog() != true || dialog.Result is null)
        {
            return;
        }

        _targets.Add(dialog.Result);
        _selected = _targets.Count - 1;
        if (!PersistItem(_selected))
        {
            _targets.RemoveAt(_selected);
            _selected = Math.Clamp(_selected, 0, Math.Max(0, _targets.Count - 1));
        }

        BuildTargets();
    }

    private bool PersistItem(int index)
    {
        if (index < 0 || index >= _targets.Count)
        {
            return false;
        }

        TargetSave saved;
        try
        {
            saved = _sites.SaveTarget(_siteId, _targets[index]);
        }
        catch (Exception ex) when (ex is RemoteException or IOException or UnauthorizedAccessException)
        {
            StatusLine.Text = "部署项没有保存：" + ex.Message;
            return false;
        }

        if (saved.Error is not null)
        {
            StatusLine.Text = saved.Error;
            return false;
        }

        _targets[index] = _targets[index] with { Id = saved.Id };
        return true;
    }

    private bool PersistOrder(IReadOnlyList<TargetOrder> orders)
    {
        try
        {
            var error = _sites.ReorderTargets(orders);
            if (error is not null)
            {
                StatusLine.Text = error;
                return false;
            }

            return true;
        }
        catch (Exception ex) when (ex is RemoteException or IOException or UnauthorizedAccessException)
        {
            StatusLine.Text = "顺序没有保存：" + ex.Message;
            return false;
        }
    }

    private bool ChoosePath()
    {
        if (_targets.Count == 0)
        {
            return false;
        }

        var label = DeployTargetRules.Display(Current.Name);
        string? chosen;
        if (_remote)
        {
            var input = new PathInputWindow("设置 " + label + " 目录", Current.Path, _sites.RootPath(_site)) { Owner = this };
            if (input.ShowDialog() != true)
            {
                return false;
            }

            chosen = input.Value;
        }
        else
        {
            var dialog = new OpenFolderDialog { Title = "设置 " + label + " 目录" };
            var start = FolderStart();
            if (!string.IsNullOrWhiteSpace(start))
            {
                dialog.InitialDirectory = start;
            }

            if (dialog.ShowDialog(this) != true || string.IsNullOrWhiteSpace(dialog.FolderName))
            {
                return false;
            }

            chosen = dialog.FolderName;
        }

        _targets[_selected] = Current with { Path = chosen };
        if (!PersistItem(_selected))
        {
            ReloadTargets(Current.Name);
            return false;
        }

        BuildTargets();
        return true;
    }

    private void OpenOrCopy(string? path)
    {
        if (_remote)
        {
            if (!string.IsNullOrWhiteSpace(path))
            {
                Clipboard.SetText(path);
                StatusLine.Text = "这是服务器上的目录，已复制到剪贴板。";
            }

            return;
        }

        if (string.IsNullOrWhiteSpace(path))
        {
            StatusLine.Text = "还没有设置目录。";
            return;
        }

        Process.Start(new ProcessStartInfo("explorer.exe", "\"" + path + "\"") { UseShellExecute = true });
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

    private void Browse_Click(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject source && IsUnder(FilePanel, source))
        {
            return;
        }

        var dialog = new OpenFileDialog
        {
            Filter = "所有文件|*.*|ZIP, 7Z, RAR|*.zip;*.7z;*.rar",
            Multiselect = true,
        };
        if (dialog.ShowDialog(this) == true)
        {
            AcceptPaths(dialog.FileNames, fromFolder: false);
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
            AcceptPaths(files, files.Any(Directory.Exists));
        }
    }

    private void AcceptPaths(IReadOnlyList<string> paths, bool fromFolder)
    {
        foreach (var path in paths)
        {
            if (Directory.Exists(path))
            {
                var full = Path.GetFullPath(path);
                var folderName = Path.GetFileName(full.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
                var options = new EnumerationOptions
                {
                    RecurseSubdirectories = true,
                    AttributesToSkip = FileAttributes.ReparsePoint,
                };
                foreach (var file in Directory.EnumerateFiles(full, "*", options))
                {
                    var relative = DeployFiles.InsideFolder(folderName, Path.GetRelativePath(full, file));
                    if (relative is null)
                    {
                        continue;
                    }

                    AddFile(file, relative, fromFolder: true);
                }
            }
            else if (File.Exists(path))
            {
                var name = DeployFiles.SafeRelative(Path.GetFileName(path));
                if (name is null)
                {
                    continue;
                }

                AddFile(path, name, fromFolder);
            }
        }

        ShowFiles();
    }

    private void AddFile(string fullPath, string relative, bool fromFolder)
    {
        if (_files.Any(item => string.Equals(item.FullPath, fullPath, StringComparison.OrdinalIgnoreCase)))
        {
            return;
        }

        _files.Add(new StagedFile(fullPath, relative, new FileInfo(fullPath).Length, fromFolder));
        _fromFolder = _files.Any(item => item.FromFolder);
    }

    private void ShowFiles()
    {
        FilePanel.Children.Clear();
        DropHint.Text = _files.Count == 0
            ? "把文件或文件夹拖到这里。单个压缩包会解压覆盖，文件夹会保留目录。也可以继续往这里拖。"
            : $"{_files.Count.ToString(System.Globalization.CultureInfo.InvariantCulture)} 个文件。可以继续拖入，确认后才上传。";
        foreach (var file in _files.ToArray())
        {
            var grid = new Grid { Margin = new Thickness(0, 4, 0, 0) };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var name = new TextBlock
            {
                Text = file.Relative,
                TextTrimming = TextTrimming.CharacterEllipsis,
                Foreground = new SolidColorBrush(Color.FromRgb(0xCC, 0xCC, 0xCC)),
            };
            var size = new TextBlock
            {
                Text = MemoryText.Format(file.Size),
                Margin = new Thickness(12, 0, 0, 0),
                HorizontalAlignment = HorizontalAlignment.Right,
                Foreground = new SolidColorBrush(Color.FromRgb(0x8A, 0x8A, 0x8A)),
            };
            var current = file;
            var remove = Link("删除", () =>
            {
                _files.Remove(current);
                _fromFolder = _files.Any(item => item.FromFolder);
                ShowFiles();
            });
            remove.Margin = new Thickness(12, 0, 10, 0);
            remove.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(size, 1);
            Grid.SetColumn(remove, 2);
            grid.Children.Add(name);
            grid.Children.Add(size);
            grid.Children.Add(remove);
            FilePanel.Children.Add(grid);
        }

        var packed = _files.Any(file => DeployFiles.IsArchive(file.Relative));
        ArchiveWarning.Visibility = !IsArchiveMode() && packed ? Visibility.Visible : Visibility.Collapsed;
    }

    private static bool IsUnder(DependencyObject parent, DependencyObject source)
    {
        while (source is not null)
        {
            if (ReferenceEquals(source, parent))
            {
                return true;
            }

            source = VisualTreeHelper.GetParent(source);
        }

        return false;
    }

    private bool IsArchiveMode() =>
        _files.Count == 1 && !_fromFolder && DeployFiles.IsArchive(_files[0].Relative);

    private async void Deploy_Click(object sender, RoutedEventArgs e)
    {
        var url = ArchiveUrl.Text.Trim();
        var hasUrl = url.Length > 0;
        var hasFiles = _files.Count > 0;
        if (hasFiles == hasUrl)
        {
            StatusLine.Text = hasFiles ? "文件和 URL 只能填一个。" : "请拖放文件，或填写 URL。";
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

        var archiveMode = hasUrl || IsArchiveMode();
        var current = Current;
        var other = _targets.FirstOrDefault(item => item.Restart && !DeployTargetRules.Same(item.Name, current.Name));
        var same = other is not null && string.Equals(other.Path, destination, StringComparison.OrdinalIgnoreCase);
        var warn = !current.Restart && other is not null && !same;
        DeployButton.IsEnabled = false;
        _deploying = true;
        _log.Clear();
        try
        {
            var files = archiveMode
                ? null
                : _files.Select(file => new DeployFile(file.Relative, file.FullPath)).ToArray();
            var deployed = await _sites.DeployAsync(
                new DeployCall(
                    _site,
                    archiveMode ? (hasUrl ? url : _files[0].FullPath) : "",
                    destination,
                    current.Restart,
                    warn,
                    () => Dispatcher.Invoke(() => MessageBox.Show(this, "包含 dll，确认覆盖到这个目录？", "Deploy", MessageBoxButton.YesNo, MessageBoxImage.Warning) == MessageBoxResult.Yes),
                    DeployTargetRules.Display(current.Name),
                    Report,
                    null,
                    files,
                    TerminalKind.Desktop,
                    VersionRule: current.VersionRule));
            Lines = deployed;
            ShowLog(Lines);
            _deploying = false;
            DialogResult = true;
            Close();
        }
        catch (Exception ex) when (ex is IOException or HttpRequestException or InvalidOperationException or TaskCanceledException or RemoteException)
        {
            Report(ex is RemoteException ? ex.Message : "部署没有完成。", false);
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

    private void AttachScrollChrome()
    {
        AttachChrome(BodyScroller);
        AttachChrome(FileScroller);
        StatusLine.ApplyTemplate();
        if (StatusLine.Template.FindName("PART_ContentHost", StatusLine) is ScrollViewer host)
        {
            AttachChrome(host);
        }
    }

    private static void AttachChrome(ScrollViewer viewer)
    {
        viewer.ApplyTemplate();
        ScrollChrome.Attach(viewer.Template.FindName("PART_VerticalScrollBar", viewer) as ScrollBar);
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
        if (e.OriginalSource is Button)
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

    private static SolidColorBrush BrushOf(string hex)
    {
        var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
        brush.Freeze();
        return brush;
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    private sealed record StagedFile(string FullPath, string Relative, long Size, bool FromFolder);
}
