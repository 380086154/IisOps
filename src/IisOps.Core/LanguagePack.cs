using System.Text.Json;
using System.Text.RegularExpressions;

namespace IisOps.Core;

public sealed record LanguageDocument(string Code, string Name, IReadOnlyDictionary<string, string> Strings, int Missing);

public static partial class LanguagePack
{
    public const int MaxBytes = 1024 * 1024;

    public static bool TryRead(string json, IReadOnlyDictionary<string, string> english, out LanguageDocument? document, out string? error)
    {
        document = null;
        error = null;
        if (EncodingLength(json) > MaxBytes)
        {
            error = "language.size";
            return false;
        }

        JsonDocument parsed;
        try
        {
            parsed = JsonDocument.Parse(json);
        }
        catch (JsonException)
        {
            error = "language.file";
            return false;
        }

        using (parsed)
        {
            var root = parsed.RootElement;
            if (!root.TryGetProperty("code", out var codeNode) || !root.TryGetProperty("strings", out var stringsNode) || stringsNode.ValueKind != JsonValueKind.Object)
            {
                error = "language.file";
                return false;
            }

            var code = codeNode.GetString()?.Trim().ToLowerInvariant() ?? "";
            if (!CodePattern().IsMatch(code) || code is "zh" or "en")
            {
                error = "language.code";
                return false;
            }

            var name = root.TryGetProperty("name", out var nameNode) ? nameNode.GetString()?.Trim() ?? "" : "";
            if (name.Length == 0 || name.Length > 40)
            {
                error = "language.file";
                return false;
            }

            var strings = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var item in stringsNode.EnumerateObject())
            {
                var text = item.Value.ValueKind == JsonValueKind.String
                    ? item.Value.GetString()
                    : item.Value.ValueKind == JsonValueKind.Object && item.Value.TryGetProperty("text", out var textNode)
                        ? textNode.GetString()
                        : null;
                if (string.IsNullOrWhiteSpace(text))
                {
                    continue;
                }

                if (english.TryGetValue(item.Name, out var source) && !PlaceholdersKept(source, text))
                {
                    error = "language.placeholder";
                    return false;
                }

                strings[item.Name] = text;
            }

            var missing = english.Keys.Count(key => !strings.ContainsKey(key));
            document = new LanguageDocument(code, name, strings, missing);
            return true;
        }
    }

    private static bool PlaceholdersKept(string source, string translation)
    {
        foreach (Match match in Placeholder().Matches(source))
        {
            if (!translation.Contains(match.Value, StringComparison.Ordinal))
            {
                return false;
            }
        }

        return true;
    }

    private static int EncodingLength(string json) => System.Text.Encoding.UTF8.GetByteCount(json);

    [GeneratedRegex("^[a-z]{2,8}$", RegexOptions.CultureInvariant)]
    private static partial Regex CodePattern();

    [GeneratedRegex(@"\{[A-Za-z0-9]+\}", RegexOptions.CultureInvariant)]
    private static partial Regex Placeholder();
}
