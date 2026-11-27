using System.Globalization;

namespace IisOps.Core;

public static class MemoryText
{
    public static string Format(long? bytes)
    {
        if (bytes is not long value)
        {
            return DisplayStatusRules.Missing;
        }

        if (value < 0)
        {
            value = 0;
        }

        const double kib = 1024;
        const double mib = 1024 * 1024;
        const double gib = 1024d * 1024 * 1024;
        if (value >= gib)
        {
            return $"{(value / gib).ToString("0.0", CultureInfo.InvariantCulture)} GiB";
        }

        if (value >= mib)
        {
            return $"{(value / mib).ToString("0.0", CultureInfo.InvariantCulture)} MiB";
        }

        if (value >= kib)
        {
            return $"{(value / kib).ToString("0.0", CultureInfo.InvariantCulture)} KiB";
        }

        return $"{value.ToString(CultureInfo.InvariantCulture)} B";
    }
}
