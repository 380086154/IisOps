using System.Globalization;

namespace IisOps.Core;

public static class DirectoryListing
{
    public static IReadOnlyList<IReadOnlyList<TextPiece>> Columns(IReadOnlyList<ShellEntry> entries, int viewWidth)
    {
        if (entries.Count == 0)
        {
            return [];
        }

        var width = Math.Max(20, viewWidth);
        var nameWidth = entries.Max(entry => entry.Name.Length);
        var columnWidth = nameWidth + 2;
        var columns = Math.Max(1, width / columnWidth);
        if (nameWidth >= width)
        {
            columns = 1;
        }

        var rows = (entries.Count + columns - 1) / columns;
        var lines = new List<IReadOnlyList<TextPiece>>(rows);
        for (var row = 0; row < rows; row++)
        {
            var pieces = new List<TextPiece>();
            for (var column = 0; column < columns; column++)
            {
                var index = column * rows + row;
                if (index >= entries.Count)
                {
                    break;
                }

                var entry = entries[index];
                var pad = column == columns - 1 ? "" : new string(' ', Math.Max(1, columnWidth - entry.Name.Length));
                pieces.Add(new TextPiece(entry.Name + pad, entry.Directory ? "Directory" : null));
            }

            lines.Add(pieces);
        }

        return lines;
    }

    public static IReadOnlyList<IReadOnlyList<TextPiece>> Long(IReadOnlyList<ShellEntry> entries, bool showTotal)
    {
        var lines = new List<IReadOnlyList<TextPiece>>();
        if (showTotal)
        {
            long blocks = 0;
            foreach (var entry in entries)
            {
                blocks += (entry.Size + 1023) / 1024;
            }

            lines.Add([new TextPiece("total " + blocks.ToString(CultureInfo.InvariantCulture), null)]);
        }

        if (entries.Count == 0)
        {
            return lines;
        }

        var linkWidth = entries.Max(entry => entry.Links.ToString(CultureInfo.InvariantCulture).Length);
        var ownerWidth = Math.Max(1, entries.Max(entry => Display(entry.Owner).Length));
        var groupWidth = Math.Max(1, entries.Max(entry => Display(entry.Group).Length));
        var sizeWidth = entries.Max(entry => entry.Size.ToString(CultureInfo.InvariantCulture).Length);
        foreach (var entry in entries)
        {
            var prefix = string.Concat(
                string.IsNullOrEmpty(entry.Mode) ? "----------" : entry.Mode,
                " ",
                entry.Links.ToString(CultureInfo.InvariantCulture).PadLeft(linkWidth),
                " ",
                Display(entry.Owner).PadRight(ownerWidth),
                " ",
                Display(entry.Group).PadRight(groupWidth),
                " ",
                entry.Size.ToString(CultureInfo.InvariantCulture).PadLeft(sizeWidth),
                " ",
                When(entry.Modified),
                " ");
            lines.Add(
            [
                new TextPiece(prefix, null),
                new TextPiece(entry.Name, entry.Directory ? "Directory" : null),
            ]);
        }

        return lines;
    }

    private static string Display(string value) => string.IsNullOrEmpty(value) ? "-" : value;

    private static string When(DateTimeOffset modified)
    {
        if (modified == default)
        {
            return "------------";
        }

        var local = modified.LocalDateTime;
        var recent = Math.Abs((DateTime.Now - local).TotalDays) < 182.5;
        var month = local.ToString("MMM", CultureInfo.CurrentCulture);
        var day = local.Day.ToString(CultureInfo.InvariantCulture).PadLeft(2);
        var tail = recent
            ? local.ToString("HH:mm", CultureInfo.InvariantCulture)
            : local.Year.ToString(CultureInfo.InvariantCulture).PadLeft(5);
        return month + " " + day + " " + tail;
    }
}
