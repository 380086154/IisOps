using System.Globalization;

namespace IisOps.Core;

public static class UptimeText
{
    public static string Format(DateTimeOffset collectedAt, DateTimeOffset? startedAt)
    {
        if (startedAt is not DateTimeOffset started)
        {
            return DisplayStatusRules.Missing;
        }

        var elapsed = collectedAt.UtcDateTime - started.UtcDateTime;
        if (elapsed < TimeSpan.Zero)
        {
            elapsed = TimeSpan.Zero;
        }

        return Format(elapsed);
    }

    public static string Format(TimeSpan elapsed)
    {
        if (elapsed < TimeSpan.Zero)
        {
            elapsed = TimeSpan.Zero;
        }

        if (elapsed.TotalDays >= 1)
        {
            return Join(DayPart(elapsed), HourPart(elapsed), MinutePart(elapsed));
        }

        if (elapsed.TotalHours >= 1)
        {
            return Join(TotalHourPart(elapsed), MinutePart(elapsed));
        }

        if (elapsed.TotalMinutes >= 1)
        {
            return Join(TotalMinutePart(elapsed), SecondPart(elapsed));
        }

        return $"{((int)elapsed.TotalSeconds).ToString(CultureInfo.InvariantCulture)}s";
    }

    private static string? DayPart(TimeSpan elapsed) => Unit((int)elapsed.TotalDays, "d");

    private static string? HourPart(TimeSpan elapsed) => Unit(elapsed.Hours, "h");

    private static string? TotalHourPart(TimeSpan elapsed) => Unit((int)elapsed.TotalHours, "h");

    private static string? MinutePart(TimeSpan elapsed) => Unit(elapsed.Minutes, "m");

    private static string? TotalMinutePart(TimeSpan elapsed) => Unit((int)elapsed.TotalMinutes, "m");

    private static string? SecondPart(TimeSpan elapsed) => Unit(elapsed.Seconds, "s");

    private static string? Unit(int value, string suffix) =>
        value == 0 ? null : value.ToString(CultureInfo.InvariantCulture) + suffix;

    private static string Join(params string?[] parts)
    {
        var text = string.Join(' ', parts.Where(part => part is not null));
        return text.Length == 0 ? "0s" : text;
    }
}
