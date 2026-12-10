using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using IisOps.Core;
using Microsoft.Win32;

namespace IisOps.Desktop;

/// <summary>编辑或新增部署项（含版本号更新配置）。</summary>
internal sealed class TargetEditWindow : Window
{
    private readonly bool _remote;
    private readonly TextBox _nameBox;
    private readonly TextBox _pathBox;
    private readonly CheckBox _restartBox;
    private readonly TextBox _versionFileBox;
    private readonly StackPanel _itemsPanel;
    private readonly TextBlock _errorText;
    private readonly List<VersionItemRow> _rows = [];

    public TargetEditWindow(DeployTarget initial, bool creating, bool remote)
    {
        _remote = remote;
        Title = creating ? "新增部署项" : "编辑部署项";
        Width = 540;
        SizeToContent = SizeToContent.Height;
        MaxHeight = 640;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ResizeMode = ResizeMode.NoResize;
        Background = BrushOf("#121212");
        Foreground = BrushOf("#CCCCCC");
        FontFamily = new FontFamily("Segoe UI");
        FontSize = 13;

        var root = new StackPanel { Margin = new Thickness(18) };

        root.Children.Add(Label("名称（_ 后的字母为快捷键）"));
        _nameBox = Input(initial.Name);
        root.Children.Add(_nameBox);

        root.Children.Add(Label("服务器上的目录"));
        var pathRow = new DockPanel { Margin = new Thickness(0, 0, 0, 10) };
        if (!_remote)
        {
            var browse = GhostButton("选择…");
            browse.Margin = new Thickness(8, 0, 0, 0);
            browse.Click += (_, _) => BrowseFolder();
            DockPanel.SetDock(browse, Dock.Right);
            pathRow.Children.Add(browse);
        }

        _pathBox = Input(initial.Path ?? "", marginBottom: 0);
        pathRow.Children.Add(_pathBox);
        root.Children.Add(pathRow);

        _restartBox = new CheckBox
        {
            Content = "部署后重启",
            IsChecked = initial.Restart,
            Foreground = BrushOf("#CCCCCC"),
            Margin = new Thickness(0, 2, 0, 12),
        };
        root.Children.Add(_restartBox);

        var divider = new Border
        {
            BorderBrush = BrushOf("#2E2E2E"),
            BorderThickness = new Thickness(0, 1, 0, 0),
            Padding = new Thickness(0, 12, 0, 0),
        };
        var versionPanel = new StackPanel();
        versionPanel.Children.Add(new TextBlock
        {
            Text = "版本号更新（可选）",
            FontWeight = FontWeights.SemiBold,
            Foreground = BrushOf("#E5E5E5"),
            Margin = new Thickness(0, 0, 0, 8),
        });

        versionPanel.Children.Add(Label("版本号文件（留空不启用，允许指向部署目录外的绝对路径）"));
        var rule = VersionBumpRules.Parse(initial.VersionRule);
        _versionFileBox = Input(rule?.File ?? "");
        _versionFileBox.TextChanged += (_, _) =>
        {
            if (!string.IsNullOrWhiteSpace(_versionFileBox.Text) && _rows.Count == 0)
            {
                AddRow(".css", always: false);
                AddRow(".js", always: false);
            }
        };
        versionPanel.Children.Add(_versionFileBox);

        var itemsHeader = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
        var addItem = GhostButton("添加修改项");
        addItem.Click += (_, _) => AddRow("", always: true);
        DockPanel.SetDock(addItem, Dock.Right);
        itemsHeader.Children.Add(addItem);
        itemsHeader.Children.Add(new TextBlock
        {
            Text = "修改项（以 . 开头按后缀匹配，其余按页面标识匹配）",
            Foreground = BrushOf("#8A8A8A"),
            VerticalAlignment = VerticalAlignment.Center,
            TextWrapping = TextWrapping.Wrap,
        });
        versionPanel.Children.Add(itemsHeader);

        _itemsPanel = new StackPanel();
        var scroll = new ScrollViewer
        {
            MaxHeight = 160,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Content = _itemsPanel,
        };
        versionPanel.Children.Add(scroll);

        if (rule is not null)
        {
            foreach (var item in rule.Items)
            {
                AddRow(item.Target, item.Always);
            }
        }

        divider.Child = versionPanel;
        root.Children.Add(divider);

        _errorText = new TextBlock
        {
            Foreground = BrushOf("#E07A6A"),
            Margin = new Thickness(0, 8, 0, 0),
            Visibility = Visibility.Collapsed,
            TextWrapping = TextWrapping.Wrap,
        };
        root.Children.Add(_errorText);

        var footer = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 16, 0, 0),
        };
        var cancel = GhostButton("取消");
        cancel.Margin = new Thickness(0, 0, 8, 0);
        cancel.Click += (_, _) => { DialogResult = false; Close(); };
        var save = new Button
        {
            Content = "保存",
            Padding = new Thickness(16, 6, 16, 6),
            Background = BrushOf("#1F7A3A"),
            Foreground = BrushOf("#F4FFF6"),
            BorderThickness = new Thickness(0),
            Cursor = System.Windows.Input.Cursors.Hand,
            IsDefault = true,
        };
        save.Click += (_, _) => SaveAndClose(initial);
        footer.Children.Add(cancel);
        footer.Children.Add(save);
        root.Children.Add(footer);

        Content = root;
        Loaded += (_, _) => _nameBox.Focus();
    }

    public DeployTarget? Result { get; private set; }

    private void BrowseFolder()
    {
        var dialog = new OpenFolderDialog { Title = "选择部署目录" };
        if (System.IO.Directory.Exists(_pathBox.Text))
        {
            dialog.InitialDirectory = _pathBox.Text;
        }

        if (dialog.ShowDialog(this) == true)
        {
            _pathBox.Text = dialog.FolderName;
        }
    }

    private void AddRow(string target, bool always)
    {
        var container = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
        var remove = GhostButton("删除");
        remove.Margin = new Thickness(8, 0, 0, 0);
        DockPanel.SetDock(remove, Dock.Right);

        var alwaysBox = new CheckBox
        {
            Content = "每次更新",
            IsChecked = always,
            Foreground = BrushOf("#CCCCCC"),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(8, 0, 0, 0),
        };
        DockPanel.SetDock(alwaysBox, Dock.Right);

        var targetBox = Input(target, marginBottom: 0);

        var row = new VersionItemRow(container, targetBox, alwaysBox);
        remove.Click += (_, _) =>
        {
            _rows.Remove(row);
            _itemsPanel.Children.Remove(container);
        };

        container.Children.Add(remove);
        container.Children.Add(alwaysBox);
        container.Children.Add(targetBox);
        _rows.Add(row);
        _itemsPanel.Children.Add(container);
    }

    private void SaveAndClose(DeployTarget initial)
    {
        var name = _nameBox.Text.Trim();
        if (DeployTargetRules.Display(name).Length == 0)
        {
            _errorText.Text = "部署项需要名称。";
            _errorText.Visibility = Visibility.Visible;
            return;
        }

        var path = string.IsNullOrWhiteSpace(_pathBox.Text) ? null : _pathBox.Text.Trim();
        var file = _versionFileBox.Text.Trim();
        string? versionRule = null;
        if (file.Length > 0)
        {
            var items = _rows
                .Select(row => new VersionBumpItem(row.Target.Text.Trim(), row.Always.IsChecked == true))
                .Where(item => item.Target.Length > 0)
                .ToArray();
            versionRule = VersionBumpRules.Serialize(new VersionBumpRule(file, items));
        }

        Result = initial with
        {
            Name = name,
            Path = path,
            Restart = _restartBox.IsChecked == true,
            VersionRule = versionRule,
        };
        DialogResult = true;
        Close();
    }

    private static TextBlock Label(string text) => new()
    {
        Text = text,
        Foreground = BrushOf("#9A9A9A"),
        Margin = new Thickness(0, 0, 0, 4),
    };

    private static TextBox Input(string text, double marginBottom = 10) => new()
    {
        Text = text,
        Padding = new Thickness(8, 5, 8, 5),
        Margin = new Thickness(0, 0, 0, marginBottom),
        Background = BrushOf("#1C1C1C"),
        Foreground = BrushOf("#E5E5E5"),
        BorderBrush = BrushOf("#3A3A3A"),
        BorderThickness = new Thickness(1),
        CaretBrush = BrushOf("#E5E5E5"),
    };

    private static Button GhostButton(string text) => new()
    {
        Content = text,
        Padding = new Thickness(10, 5, 10, 5),
        Background = BrushOf("#1C1C1C"),
        Foreground = BrushOf("#CCCCCC"),
        BorderBrush = BrushOf("#3A3A3A"),
        BorderThickness = new Thickness(1),
        Cursor = System.Windows.Input.Cursors.Hand,
    };

    private static SolidColorBrush BrushOf(string hex)
    {
        var brush = (SolidColorBrush)new BrushConverter().ConvertFromString(hex)!;
        brush.Freeze();
        return brush;
    }

    private sealed record VersionItemRow(DockPanel Container, TextBox Target, CheckBox Always);
}
