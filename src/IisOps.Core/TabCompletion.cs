namespace IisOps.Core;

public static class TabCompletion
{
    private static readonly string[] Commands =
    [
        "help",
        "clear",
        "exit",
        "history",
        "pwd",
        "cd",
        "ls",
        "ls -a",
        "ls -l",
        "ls -la",
        "docker ps",
        "docker ps -a",
        "docker start",
        "docker stop",
        "docker restart",
        "docker inspect",
        "docker stats",
        "iis ps",
        "iis ps -a",
        "iis deploy",
    ];

    public static (string Text, int Caret) Complete(string? text, int caret, int cycle, string currentDirectory, IReadOnlyList<string> sites)
    {
        text ??= "";
        caret = Math.Clamp(caret, 0, text.Length);
        var start = caret;
        while (start > 0 && !char.IsWhiteSpace(text[start - 1]))
        {
            start--;
        }

        var end = caret;
        while (end < text.Length && !char.IsWhiteSpace(text[end]))
        {
            end++;
        }

        var word = text[start..end];
        var before = text[..start];
        var previous = before.Trim();
        var matches = Matches(word, previous, currentDirectory, sites);
        if (matches.Count == 0)
        {
            return (text, caret);
        }

        string chosen;
        if (matches.Count == 1)
        {
            chosen = matches[0];
        }
        else
        {
            var common = CommonPrefix(matches);
            chosen = common.Length > word.Length ? common : matches[cycle % matches.Count];
        }

        if (matches.Count == 1 && !chosen.EndsWith('\\') && !chosen.EndsWith('/'))
        {
            chosen += " ";
        }

        var updated = string.Concat(text.AsSpan(0, start), chosen, text.AsSpan(end));
        return (updated, start + chosen.Length);
    }

    private static List<string> Matches(string word, string previous, string currentDirectory, IReadOnlyList<string> sites)
    {
        if (previous.Length == 0)
        {
            return Commands.Where(command => command.StartsWith(word, StringComparison.OrdinalIgnoreCase)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        }

        var head = previous.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var last = head.Length == 0 ? "" : head[^1];
        if (last.EqualsAnyIgnoreCase("cd", "ls"))
        {
            return PathMatches(word, currentDirectory);
        }

        if (last.EqualsAnyIgnoreCase("start", "stop", "restart", "inspect", "deploy"))
        {
            return sites.Where(site => site.StartsWith(word, StringComparison.OrdinalIgnoreCase)).ToList();
        }

        if (last.EqualsAnyIgnoreCase("docker", "iis"))
        {
            var verbs = last.EqualsIgnoreCase("docker")
                ? new[] { "ps", "ps -a", "start", "stop", "restart", "inspect", "stats" }
                : new[] { "ps", "ps -a", "start", "stop", "restart", "inspect", "stats", "deploy" };
            return verbs.Where(verb => verb.StartsWith(word, StringComparison.OrdinalIgnoreCase)).ToList();
        }

        return [];
    }

    private static List<string> PathMatches(string word, string currentDirectory)
    {
        var matches = new List<string>();
        try
        {
            var expanded = word;
            var directory = currentDirectory;
            var prefix = expanded;
            if (expanded.Contains('\\') || expanded.Contains('/'))
            {
                var folder = Path.GetDirectoryName(expanded);
                prefix = Path.GetFileName(expanded);
                directory = string.IsNullOrEmpty(folder)
                    ? currentDirectory
                    : Path.GetFullPath(Path.IsPathRooted(folder) ? folder : Path.Combine(currentDirectory, folder));
            }

            if (!Directory.Exists(directory))
            {
                return matches;
            }

            foreach (var entry in Directory.EnumerateFileSystemEntries(directory))
            {
                var name = Path.GetFileName(entry);
                if (!name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var display = Directory.Exists(entry) ? name + "\\" : name;
                if (word.Contains('\\') || word.Contains('/'))
                {
                    var folder = Path.GetDirectoryName(word) ?? "";
                    display = string.IsNullOrEmpty(folder) ? display : folder.TrimEnd('\\', '/') + "\\" + display;
                }

                matches.Add(display);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
        }

        matches.Sort(StringComparer.OrdinalIgnoreCase);
        return matches;
    }

    private static string CommonPrefix(IReadOnlyList<string> values)
    {
        var prefix = values[0];
        foreach (var value in values)
        {
            var length = 0;
            var limit = Math.Min(prefix.Length, value.Length);
            while (length < limit && char.ToUpperInvariant(prefix[length]) == char.ToUpperInvariant(value[length]))
            {
                length++;
            }

            prefix = prefix[..length];
        }

        return prefix;
    }
}
