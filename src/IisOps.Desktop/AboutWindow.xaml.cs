using System.Diagnostics;
using System.Windows;
using System.Windows.Input;
using IisOps.Core;

namespace IisOps.Desktop;

public partial class AboutWindow : Window
{
    public AboutWindow()
    {
        InitializeComponent();
        GitHub.Text = ProjectLinks.GitHub;
        Gitee.Text = ProjectLinks.Gitee;
        GitHub.Tag = ProjectLinks.GitHub;
        Gitee.Tag = ProjectLinks.Gitee;
    }

    private void Link_Click(object sender, MouseButtonEventArgs e)
    {
        if (sender is FrameworkElement element && element.Tag is string url)
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();

    private void Title_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is System.Windows.Controls.Button)
        {
            return;
        }

        DragMove();
    }
}
