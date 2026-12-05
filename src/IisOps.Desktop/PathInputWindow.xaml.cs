using System.IO;
using System.Windows;
using System.Windows.Input;

namespace IisOps.Desktop;

public partial class PathInputWindow : Window
{
    public PathInputWindow(string title, string? initial, string? siteRoot)
    {
        InitializeComponent();
        Title = title;
        Caption.Text = title;
        PathText.Text = initial ?? siteRoot ?? "";
        Hint.Text = string.IsNullOrWhiteSpace(siteRoot) ? "" : $"站点目录：{siteRoot}";
        Loaded += (_, _) =>
        {
            PathText.Focus();
            PathText.SelectAll();
        };
    }

    public string Value { get; private set; } = "";

    private void Ok_Click(object sender, RoutedEventArgs e)
    {
        var text = PathText.Text.Trim().Trim('"');
        if (text.Length == 0 || !Path.IsPathFullyQualified(text))
        {
            Hint.Text = "需要完整的目录，例如 D:\\Sites\\App 或 \\\\server\\share\\App。";
            return;
        }

        Value = text;
        DialogResult = true;
        Close();
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }

    private void Title_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is System.Windows.Controls.Button)
        {
            return;
        }

        DragMove();
    }
}
