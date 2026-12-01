using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using IisOps.Core;

namespace IisOps.Desktop;

public partial class ApplicationsWindow : Window
{
    public ApplicationsWindow(string site, IReadOnlyList<ApplicationModel> applications)
    {
        InitializeComponent();
        TitleText.Text = site;
        var width = Math.Max("Path".Length, applications.Count == 0 ? 0 : applications.Max(item => item.Path.Length));
        var lines = new List<string> { "Path".PadRight(width) + "  Status" };
        if (applications.Count == 0)
        {
            lines.Add("没有应用程序。");
        }
        else
        {
            lines.AddRange(applications.Select(item => item.Path.PadRight(width) + "  " + item.Status));
        }

        Body.Text = string.Join(Environment.NewLine, lines);
        Loaded += (_, _) =>
        {
            Body.Focus();
            Body.Select(0, 0);
        };
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            Close();
            e.Handled = true;
            return;
        }

        if (e.Key == Key.A && Keyboard.Modifiers == ModifierKeys.Control)
        {
            Body.Focus();
            Body.SelectAll();
            e.Handled = true;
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
