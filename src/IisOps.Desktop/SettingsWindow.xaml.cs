using System.Windows;
using System.Windows.Input;
using IisOps.Desktop.Remote;

namespace IisOps.Desktop;

public partial class SettingsWindow : Window
{
    private readonly ClientSettings _current;
    private readonly Func<ClientSettings, TerminalEnvironment> _probe;
    private CancellationTokenSource? _test;

    public SettingsWindow(ClientSettings current, Func<ClientSettings, TerminalEnvironment> probe)
    {
        _current = current;
        _probe = probe;
        InitializeComponent();
        ServerMode.IsChecked = current.ServerMode;
        WebUrl.Text = current.WebUrl;
        Email.Text = current.Email;
        StatusLine.Text = current.ServerMode ? "当前：服务端执行。" : "当前：本机执行。";
        UpdateFields();
        Closed += (_, _) => _test?.Cancel();
    }

    public ClientSettings Result { get; private set; } = ClientSettings.Empty;

    private ClientSettings Collect()
    {
        var url = WebUrl.Text.Trim();
        if (ClientSettings.TryNormalizeUrl(url, out var normalized) && normalized is not null)
        {
            url = normalized.ToString();
        }

        var settings = _current with
        {
            ServerMode = ServerMode.IsChecked == true,
            WebUrl = url,
            Email = Email.Text.Trim(),
        };
        return Password.Password.Length > 0 ? settings.WithPassword(Password.Password) : settings;
    }

    private string? Validate(ClientSettings settings)
    {
        if (!settings.ServerMode)
        {
            return null;
        }

        if (!ClientSettings.TryNormalizeUrl(settings.WebUrl, out _))
        {
            return "请填写 IisOps.Web 地址，以 http:// 或 https:// 开头。";
        }

        if (settings.Email.Length == 0 || settings.Password.Length == 0)
        {
            return "请填写 IisOps.Web 帐号和密码。";
        }

        return null;
    }

    private async void Test_Click(object sender, RoutedEventArgs e)
    {
        var settings = Collect() with { ServerMode = true };
        if (Validate(settings) is { } problem)
        {
            StatusLine.Text = problem;
            return;
        }

        _test?.Cancel();
        _test = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var token = _test.Token;
        TestButton.IsEnabled = false;
        StatusLine.Text = "正在连接…";
        try
        {
            using var environment = _probe(settings);
            var check = await environment.CheckAsync(token);
            StatusLine.Text = string.Join(Environment.NewLine, check.Lines);
        }
        catch (OperationCanceledException)
        {
            StatusLine.Text = "连接超时。";
        }
        finally
        {
            TestButton.IsEnabled = true;
        }
    }

    private void Apply_Click(object sender, RoutedEventArgs e)
    {
        var settings = Collect();
        if (Validate(settings) is { } problem)
        {
            StatusLine.Text = problem;
            return;
        }

        Result = settings;
        DialogResult = true;
        Close();
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }

    private void ServerMode_Changed(object sender, RoutedEventArgs e) => UpdateFields();

    private void UpdateFields()
    {
        if (ServerFields is null)
        {
            return;
        }

        ServerFields.IsEnabled = ServerMode.IsChecked == true;
        ServerFields.Opacity = ServerFields.IsEnabled ? 1 : 0.5;
        TestButton.IsEnabled = ServerFields.IsEnabled;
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
