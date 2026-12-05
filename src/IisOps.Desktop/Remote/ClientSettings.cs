using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace IisOps.Desktop.Remote;

/// <summary>桌面端自己的设置，按 Windows 用户保存。密码用 DPAPI 加密，只有当前用户能解开。</summary>
public sealed record ClientSettings(bool ServerMode, string WebUrl, string Email, string? ProtectedPassword)
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    public static ClientSettings Empty { get; } = new(false, "", "", null);

    [JsonIgnore]
    public string Password => Unprotect(ProtectedPassword);

    public ClientSettings WithPassword(string password) => this with { ProtectedPassword = Protect(password) };

    public static ClientSettings Load(string path)
    {
        try
        {
            return File.Exists(path) ? JsonSerializer.Deserialize<ClientSettings>(File.ReadAllText(path)) ?? Empty : Empty;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return Empty;
        }
    }

    public bool TrySave(string path)
    {
        try
        {
            var directory = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            File.WriteAllText(path, JsonSerializer.Serialize(this, Json));
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    public static bool TryNormalizeUrl(string? text, out Uri? url)
    {
        url = null;
        var value = (text ?? "").Trim();
        if (value.Length == 0)
        {
            return false;
        }

        if (!value.Contains("://", StringComparison.Ordinal))
        {
            value = "http://" + value;
        }

        if (!Uri.TryCreate(value, UriKind.Absolute, out var parsed) || (parsed.Scheme != Uri.UriSchemeHttp && parsed.Scheme != Uri.UriSchemeHttps))
        {
            return false;
        }

        var builder = new UriBuilder(parsed) { Query = "", Fragment = "" };
        var path = builder.Path;
        foreach (var page in new[] { "index.html", "login", "login.html", "deployments.html", "users.html" })
        {
            if (path.EndsWith("/" + page, StringComparison.OrdinalIgnoreCase))
            {
                path = path[..^page.Length];
            }
        }

        builder.Path = path.EndsWith('/') ? path : path + "/";
        url = builder.Uri;
        return true;
    }

    private static string? Protect(string password) =>
        password.Length == 0
            ? null
            : Convert.ToBase64String(ProtectedData.Protect(Encoding.UTF8.GetBytes(password), null, DataProtectionScope.CurrentUser));

    private static string Unprotect(string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return "";
        }

        try
        {
            return Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(value), null, DataProtectionScope.CurrentUser));
        }
        catch (Exception ex) when (ex is CryptographicException or FormatException)
        {
            return "";
        }
    }
}
