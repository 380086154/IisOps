namespace IisOps.Core;

public static class LineContinuation
{
    public static string Join(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return text ?? "";
        }

        var source = text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
        var joined = new System.Text.StringBuilder();
        var start = 0;
        for (var i = 0; i < source.Length; i++)
        {
            if (source[i] != '\n')
            {
                continue;
            }

            var line = source[start..i];
            if (IsContinuation(line))
            {
                joined.Append(line.AsSpan(0, line.Length - 1));
            }
            else
            {
                joined.Append(line);
                joined.Append('\n');
            }

            start = i + 1;
        }

        joined.Append(source.AsSpan(start));
        return joined.ToString();
    }

    public static bool EndsWithContinuation(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return false;
        }

        var source = text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
        var start = source.LastIndexOf('\n') + 1;
        return IsContinuation(source[start..]);
    }

    private static bool IsContinuation(string line)
    {
        var quote = '\0';
        for (var i = 0; i < line.Length; i++)
        {
            var ch = line[i];
            if (quote == '\'')
            {
                if (ch == '\'')
                {
                    quote = '\0';
                }

                continue;
            }

            if (ch == '\\')
            {
                if (i == line.Length - 1)
                {
                    return quote != '\'';
                }

                i++;
                continue;
            }

            if (quote == '"')
            {
                if (ch == '"')
                {
                    quote = '\0';
                }

                continue;
            }

            if (ch is '\'' or '"')
            {
                quote = ch;
            }
        }

        return false;
    }
}
