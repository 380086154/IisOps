using System.Globalization;

namespace IisOps.Core;

public readonly record struct CpuMark(DateTimeOffset At, TimeSpan Cpu);

public static class StatsTable
{
    public readonly record struct StatsPage(IReadOnlyList<IReadOnlyList<TextPiece>> Lines, int[] Widths);

    private static readonly int[] MinimumWidths = [8, 7, 7, 10, 8, 12, 7, 5];

    public static StatsPage Page(
        IisSnapshot snapshot,
        IReadOnlyDictionary<int, CpuMark> previous,
        long totalPhysicalBytes,
        string? filter,
        int[]? lockedWidths)
    {
        var header = new[] { "APP POOL", "PID", "CPU %", "MEMORY", "MEMORY %", "UPTIME", "THREADS", "SITES" };
        var rows = new List<string[]>();
        foreach (var pool in snapshot.ApplicationPools.OrderBy(pool => pool.Name, StringComparer.OrdinalIgnoreCase))
        {
            var sites = snapshot.Sites
                .Where(site => site.Status == DisplayStatus.Running && site.Applications.Any(app => app.PoolName.EqualsIgnoreCase(pool.Name)))
                .Select(site => site.Name)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Order(StringComparer.OrdinalIgnoreCase)
                .ToArray();
            foreach (var worker in pool.Workers.OrderBy(worker => worker.ProcessId))
            {
                rows.Add(
                [
                    pool.Name,
                    worker.ProcessId.ToString(CultureInfo.InvariantCulture),
                    CpuText(worker, previous, snapshot.CollectedAt),
                    MemoryText.Format(worker.WorkingSetBytes),
                    Percent(worker.WorkingSetBytes, totalPhysicalBytes),
                    Clock(worker.StartedAt, snapshot.CollectedAt),
                    worker.ThreadCount?.ToString(CultureInfo.InvariantCulture) ?? DisplayStatusRules.Missing,
                    sites.Length == 0 ? DisplayStatusRules.Missing : string.Join(", ", sites),
                ]);
            }
        }

        return Render(header, rows, filter, lockedWidths);
    }

    public static void Remember(IisSnapshot snapshot, Dictionary<int, CpuMark> previous)
    {
        foreach (var worker in snapshot.ApplicationPools.SelectMany(pool => pool.Workers))
        {
            if (worker.CpuTime is TimeSpan cpu)
            {
                previous[worker.ProcessId] = new CpuMark(snapshot.CollectedAt, cpu);
            }
        }
    }

    private static string CpuText(WorkerModel worker, IReadOnlyDictionary<int, CpuMark> previous, DateTimeOffset now)
    {
        if (worker.CpuTime is not TimeSpan cpu || !previous.TryGetValue(worker.ProcessId, out var mark))
        {
            return DisplayStatusRules.Missing;
        }

        var wall = (now - mark.At).TotalSeconds;
        if (wall <= 0)
        {
            return DisplayStatusRules.Missing;
        }

        var percent = (cpu - mark.Cpu).TotalSeconds / wall * 100;
        if (percent < 0)
        {
            percent = 0;
        }

        return percent.ToString("0.00", CultureInfo.InvariantCulture) + "%";
    }

    private static string Percent(long? part, long total)
    {
        if (part is not long bytes || total <= 0)
        {
            return DisplayStatusRules.Missing;
        }

        return (bytes * 100d / total).ToString("0.00", CultureInfo.InvariantCulture) + "%";
    }

    private static string Clock(DateTimeOffset? started, DateTimeOffset now)
    {
        if (started is not DateTimeOffset start || start > now)
        {
            return DisplayStatusRules.Missing;
        }

        var span = now - start;
        var hours = (int)span.TotalHours;
        return string.Create(CultureInfo.InvariantCulture, $"{hours:00}:{span.Minutes:00}:{span.Seconds:00}");
    }

    private static StatsPage Render(string[] header, List<string[]> rows, string? filter, int[]? lockedWidths)
    {
        var widths = lockedWidths is { Length: var count } && count == header.Length
            ? lockedWidths
            : Measure(header, rows);
        var lines = new List<IReadOnlyList<TextPiece>> { Pieces(header, widths, header: true, header) };
        foreach (var row in rows)
        {
            var line = Pieces(row, widths, header: false, header);
            if (string.IsNullOrEmpty(filter) || string.Concat(line.Select(piece => piece.Text)).ContainsAnyIgnoreCase(filter))
            {
                lines.Add(line);
            }
        }

        return new StatsPage(lines, widths);
    }

    private static int[] Measure(string[] header, List<string[]> rows)
    {
        var widths = new int[header.Length];
        for (var i = 0; i < header.Length; i++)
        {
            widths[i] = Math.Max(header[i].Length, MinimumWidths[i]);
        }

        foreach (var row in rows)
        {
            for (var i = 0; i < row.Length && i < widths.Length; i++)
            {
                widths[i] = Math.Max(widths[i], row[i].Length);
            }
        }

        return widths;
    }

    private static IReadOnlyList<TextPiece> Pieces(IReadOnlyList<string> cells, IReadOnlyList<int> widths, bool header, IReadOnlyList<string> titles)
    {
        var pieces = new List<TextPiece>(cells.Count);
        for (var i = 0; i < cells.Count; i++)
        {
            var separator = i == cells.Count - 1 ? "" : "  ";
            var value = cells[i];
            if (i < widths.Count && value.Length > widths[i])
            {
                value = value[..widths[i]];
            }

            var width = i < widths.Count ? widths[i] : value.Length;
            var fitted = i < titles.Count && IsMemoryColumn(titles[i]) ? value.PadLeft(width) : value.PadRight(width);
            pieces.Add(new TextPiece(fitted + separator, header ? "Header" : null));
        }

        if (pieces.Count > 0)
        {
            var last = pieces[^1];
            pieces[^1] = last with { Text = last.Text.TrimEnd() };
        }

        return pieces;
    }

    private static bool IsMemoryColumn(string title) =>
        title.EqualsAnyIgnoreCase("MEMORY", "MEMORY %");
}
