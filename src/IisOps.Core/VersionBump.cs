using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace IisOps.Core;

public sealed record VersionBumpItem(string Target, bool Always);

public sealed record VersionBumpRule(string File, IReadOnlyList<VersionBumpItem> Items);

public sealed record VersionBumpChange(string Label, string From, string To);

public sealed record VersionBumpOutcome(string FilePath, IReadOnlyList<VersionBumpChange> Changes, string? Warning = null);

public static class VersionBumpRules
{
    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
    };

    public static VersionBumpRule? Normalize(VersionBumpRule? rule)
    {
        if (rule is null || string.IsNullOrWhiteSpace(rule.File))
        {
            return null;
        }

        var file = rule.File.Trim();
        var items = new List<VersionBumpItem>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (rule.Items is not null)
        {
            foreach (var item in rule.Items)
            {
                var target = (item?.Target ?? "").Trim();
                if (target.Length == 0 || !seen.Add(target))
                {
                    continue;
                }

                items.Add(new VersionBumpItem(target, item!.Always));
            }
        }

        return new VersionBumpRule(file, items);
    }

    public static VersionBumpRule? Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return null;
        }

        try
        {
            var parsed = JsonSerializer.Deserialize<VersionBumpRule>(json, Json);
            return Normalize(parsed);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public static string? Serialize(VersionBumpRule? rule)
    {
        var cleaned = Normalize(rule);
        return cleaned is null ? null : JsonSerializer.Serialize(cleaned, Json);
    }

    public static string? NormalizeJson(string? json) => Serialize(Parse(json));
}

public static class VersionBumpEngine
{
    private static readonly Regex VersionPattern = new(@"^(?<day>\d{8})\.(?<seq>\d+)$", RegexOptions.CultureInvariant);

    public static string NextVersion(string? current, DateOnly today)
    {
        var todayText = today.ToString("yyyyMMdd", CultureInfo.InvariantCulture);
        if (!string.IsNullOrWhiteSpace(current))
        {
            var match = VersionPattern.Match(current.Trim());
            if (match.Success
                && string.Equals(match.Groups["day"].Value, todayText, StringComparison.Ordinal)
                && int.TryParse(match.Groups["seq"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var seq))
            {
                var digits = Math.Max(2, match.Groups["seq"].Value.Length);
                return todayText + "." + (seq + 1).ToString("D" + digits.ToString(CultureInfo.InvariantCulture), CultureInfo.InvariantCulture);
            }
        }

        return todayText + ".01";
    }

    public static VersionBumpOutcome ApplyFile(
        string destination,
        VersionBumpRule rule,
        IReadOnlyList<string> deployedFiles,
        DateOnly today)
    {
        var cleaned = VersionBumpRules.Normalize(rule);
        if (cleaned is null || cleaned.Items.Count == 0)
        {
            return new VersionBumpOutcome("", []);
        }

        var filePath = Path.IsPathRooted(cleaned.File)
            ? cleaned.File
            : Path.GetFullPath(Path.Combine(destination, cleaned.File));
        if (!File.Exists(filePath))
        {
            return new VersionBumpOutcome(filePath, [], $"未找到版本号文件：{filePath}，已跳过版本号更新。");
        }

        try
        {
            var bytes = File.ReadAllBytes(filePath);
            var encoding = DetectEncoding(bytes, out var preambleLength);
            var content = encoding.GetString(bytes, preambleLength, bytes.Length - preambleLength);
            var changes = ApplyContent(content, cleaned, deployedFiles, today, out var updated);
            if (changes.Count > 0 && !string.Equals(content, updated, StringComparison.Ordinal))
            {
                var payload = encoding.GetBytes(updated);
                if (preambleLength > 0)
                {
                    var combined = new byte[preambleLength + payload.Length];
                    Buffer.BlockCopy(bytes, 0, combined, 0, preambleLength);
                    Buffer.BlockCopy(payload, 0, combined, preambleLength, payload.Length);
                    File.WriteAllBytes(filePath, combined);
                }
                else
                {
                    File.WriteAllBytes(filePath, payload);
                }
            }

            return new VersionBumpOutcome(filePath, changes);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            return new VersionBumpOutcome(filePath, [], $"更新版本号文件失败：{ex.Message}");
        }
    }

    public static IReadOnlyList<VersionBumpChange> ApplyContent(
        string content,
        VersionBumpRule rule,
        IReadOnlyList<string> deployedFiles,
        DateOnly today,
        out string updated)
    {
        updated = content;
        var cleaned = VersionBumpRules.Normalize(rule);
        if (cleaned is null || cleaned.Items.Count == 0)
        {
            return [];
        }

        var extensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in deployedFiles)
        {
            var ext = Path.GetExtension(file);
            if (!string.IsNullOrEmpty(ext))
            {
                extensions.Add(ext);
            }
        }

        var changes = new List<VersionBumpChange>();
        var text = content;
        foreach (var item in cleaned.Items)
        {
            var target = item.Target;
            if (target.StartsWith('.'))
            {
                if (!item.Always && !extensions.Contains(target))
                {
                    continue;
                }

                var label = target.TrimStart('.').ToUpperInvariant();
                if (ReplaceExtensionVersions(text, target, today, out var nextText, out var from, out var to))
                {
                    text = nextText;
                    changes.Add(new VersionBumpChange(label, from, to));
                }
            }
            else
            {
                if (!item.Always && !deployedFiles.Any(file => file.Contains(target, StringComparison.OrdinalIgnoreCase)))
                {
                    continue;
                }

                if (ReplaceKeyVersions(text, target, today, out var nextText, out var from, out var to))
                {
                    text = nextText;
                    changes.Add(new VersionBumpChange(target, from, to));
                }
            }
        }

        updated = text;
        return changes;
    }

    private static bool ReplaceExtensionVersions(string text, string extension, DateOnly today, out string updated, out string from, out string to)
    {
        var escaped = Regex.Escape(extension);
        var regex = new Regex($@"(?<prefix>{escaped}\?v=)(?<ver>\d{{8}}\.\d+)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        var matches = regex.Matches(text);
        if (matches.Count == 0)
        {
            updated = text;
            from = "";
            to = "";
            return false;
        }

        from = MaxVersion(matches.Select(m => m.Groups["ver"].Value));
        to = NextVersion(from, today);
        var replacement = to;
        updated = regex.Replace(text, m => m.Groups["prefix"].Value + replacement);
        return true;
    }

    private static bool ReplaceKeyVersions(string text, string key, DateOnly today, out string updated, out string from, out string to)
    {
        var escaped = Regex.Escape(key);
        // 支持 <input id/name="key" ... value="yyyyMMdd.NN">（属性顺序任意）、<meta name="key" ... content="yyyyMMdd.NN">、以及 JS/JSON 里的 key = "yyyyMMdd.NN" / key: "yyyyMMdd.NN"。
        Regex[] patterns =
        [
            new Regex($@"(?<before><input\b[^>]*\b(?:id|name)\s*=\s*['""]{escaped}['""][^>]*\bvalue\s*=\s*['""])(?<ver>\d{{8}}\.\d+)(?<after>['""])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant),
            new Regex($@"(?<before><input\b[^>]*\bvalue\s*=\s*['""])(?<ver>\d{{8}}\.\d+)(?<after>['""][^>]*\b(?:id|name)\s*=\s*['""]{escaped}['""])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant),
            new Regex($@"(?<before><meta\b[^>]*\bname\s*=\s*['""]{escaped}['""][^>]*\bcontent\s*=\s*['""])(?<ver>\d{{8}}\.\d+)(?<after>['""])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant),
            new Regex($@"(?<before><meta\b[^>]*\bcontent\s*=\s*['""])(?<ver>\d{{8}}\.\d+)(?<after>['""][^>]*\bname\s*=\s*['""]{escaped}['""])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant),
            new Regex($@"(?<before>(?:^|[^\w$]){escaped}\s*[:=]\s*['""])(?<ver>\d{{8}}\.\d+)(?<after>['""])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Multiline),
        ];

        var versions = new List<string>();
        foreach (var pattern in patterns)
        {
            foreach (Match match in pattern.Matches(text))
            {
                versions.Add(match.Groups["ver"].Value);
            }
        }

        if (versions.Count == 0)
        {
            updated = text;
            from = "";
            to = "";
            return false;
        }

        from = MaxVersion(versions);
        to = NextVersion(from, today);
        var replacement = to;
        var current = text;
        foreach (var pattern in patterns)
        {
            current = pattern.Replace(current, m => m.Groups["before"].Value + replacement + m.Groups["after"].Value);
        }

        updated = current;
        return true;
    }

    private static string MaxVersion(IEnumerable<string> versions)
    {
        var best = "";
        var bestDay = -1;
        var bestSeq = -1;
        foreach (var version in versions)
        {
            var match = VersionPattern.Match(version);
            if (!match.Success) continue;
            if (!int.TryParse(match.Groups["day"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var day)) continue;
            if (!int.TryParse(match.Groups["seq"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var seq)) continue;
            if (day > bestDay || (day == bestDay && seq > bestSeq))
            {
                bestDay = day;
                bestSeq = seq;
                best = version;
            }
        }

        return best;
    }

    private static Encoding DetectEncoding(byte[] bytes, out int preambleLength)
    {
        if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
        {
            preambleLength = 3;
            return new UTF8Encoding(encoderShouldEmitUTF8Identifier: true);
        }

        if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE)
        {
            preambleLength = 2;
            return Encoding.Unicode;
        }

        if (bytes.Length >= 2 && bytes[0] == 0xFE && bytes[1] == 0xFF)
        {
            preambleLength = 2;
            return Encoding.BigEndianUnicode;
        }

        preambleLength = 0;
        return new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
    }
}
