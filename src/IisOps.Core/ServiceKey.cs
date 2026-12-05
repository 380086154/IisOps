using System.Security.Cryptography;
using System.Text;

namespace IisOps.Core;

/// <summary>Web 与 Service 之间的共享密钥。没有显式配置时，同一台机器上通过 Data/service.key 共用。</summary>
public static class ServiceKey
{
    public static string? Resolve(string? configured, string file, bool create)
    {
        if (!string.IsNullOrWhiteSpace(configured))
        {
            return configured.Trim();
        }

        try
        {
            if (File.Exists(file))
            {
                var saved = File.ReadAllText(file).Trim();
                if (saved.Length > 0)
                {
                    return saved;
                }
            }

            if (!create)
            {
                return null;
            }

            var directory = Path.GetDirectoryName(file);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            var key = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
            File.WriteAllText(file, key);
            return key;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    public static bool Matches(string? expected, string? actual)
    {
        if (string.IsNullOrEmpty(expected) || string.IsNullOrEmpty(actual))
        {
            return false;
        }

        return CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(expected), Encoding.UTF8.GetBytes(actual));
    }
}
