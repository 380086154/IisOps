namespace IisOps.Core;

public static class LogText
{
    public static string Flat(string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return "";
        }

        if (value.ContainsAnyIgnoreCase("password"))
        {
            return "(已省略)";
        }

        return value
            .Replace('\r', ' ')
            .Replace('\n', ' ')
            .Replace('\t', ' ');
    }
}
