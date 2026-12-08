using System.Globalization;

namespace IisOps.Core;

public static class DeployText
{
    public static string At(DateTimeOffset moment, string text) =>
        moment.ToUniversalTime().ToString("yyyy-MM-dd HH:mm:ss'Z'", CultureInfo.InvariantCulture) + " " + text;

    public static string Command(string site, string archive, string target, string destination) =>
        $"iis deploy {site}  {archive} --target {target} {destination}";

    public static string Waiting(TimeSpan elapsed, int dots)
    {
        var mark = new string('.', Math.Clamp(dots, 0, 3)).PadRight(3);
        var seconds = Math.Max(0, (int)elapsed.TotalSeconds).ToString(CultureInfo.InvariantCulture);
        return $"正在等待占用文件释放中{mark} {seconds}s";
    }

    public static string Duration(TimeSpan elapsed) =>
        $"部署耗时：{elapsed.TotalSeconds.ToString("0.00", CultureInfo.InvariantCulture)} 秒。";
}
