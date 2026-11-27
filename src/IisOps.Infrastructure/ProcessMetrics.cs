using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;

namespace IisOps.Infrastructure;

public readonly record struct Metric<T>(bool Ok, T Value, int? Win32, int? HResult)
    where T : struct
{
    public static Metric<T> Read(T value) => new(true, value, null, null);

    public static Metric<T> Unread(Exception exception)
    {
        if (exception is Win32Exception win32)
        {
            return new(false, default, win32.NativeErrorCode, exception.HResult);
        }

        return new(false, default, null, exception.HResult);
    }
}

public readonly record struct ProcessRead(
    Metric<DateTimeOffset> StartTime,
    Metric<long> WorkingSet,
    Metric<long> PrivateBytes,
    Metric<int> Threads,
    Metric<TimeSpan> Cpu)
{
    public static ProcessRead Read(int processId)
    {
        try
        {
            using var process = Process.GetProcessById(processId);
            return new ProcessRead(
                ReadStartTime(process),
                ReadInt64(() => process.WorkingSet64),
                ReadInt64(() => process.PrivateMemorySize64),
                ReadInt32(() => process.Threads.Count),
                ReadCpu(process));
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or Win32Exception)
        {
            return new ProcessRead(
                Metric<DateTimeOffset>.Unread(ex),
                Metric<long>.Unread(ex),
                Metric<long>.Unread(ex),
                Metric<int>.Unread(ex),
                Metric<TimeSpan>.Unread(ex));
        }
    }

    public string Format() =>
        string.Join(
            ' ',
            FormatMetric("启动时间", StartTime, static value => value.ToString("yyyy-MM-ddTHH:mm:ss.fffzzz", CultureInfo.InvariantCulture)),
            FormatMetric("工作集", WorkingSet, static value => value.ToString(CultureInfo.InvariantCulture)),
            FormatMetric("私有字节", PrivateBytes, static value => value.ToString(CultureInfo.InvariantCulture)),
            FormatMetric("线程", Threads, static value => value.ToString(CultureInfo.InvariantCulture)));

    private static Metric<DateTimeOffset> ReadStartTime(Process process)
    {
        try
        {
            var local = DateTime.SpecifyKind(process.StartTime, DateTimeKind.Local);
            return Metric<DateTimeOffset>.Read(new DateTimeOffset(local));
        }
        catch (Exception ex) when (ex is InvalidOperationException or Win32Exception)
        {
            return Metric<DateTimeOffset>.Unread(ex);
        }
    }

    private static Metric<TimeSpan> ReadCpu(Process process)
    {
        try
        {
            return Metric<TimeSpan>.Read(process.TotalProcessorTime);
        }
        catch (Exception ex) when (ex is InvalidOperationException or Win32Exception or NotSupportedException)
        {
            return Metric<TimeSpan>.Unread(ex);
        }
    }

    private static Metric<int> ReadInt32(Func<int> read)
    {
        try
        {
            return Metric<int>.Read(read());
        }
        catch (Exception ex) when (ex is InvalidOperationException or Win32Exception)
        {
            return Metric<int>.Unread(ex);
        }
    }

    private static Metric<long> ReadInt64(Func<long> read)
    {
        try
        {
            return Metric<long>.Read(read());
        }
        catch (Exception ex) when (ex is InvalidOperationException or Win32Exception)
        {
            return Metric<long>.Unread(ex);
        }
    }

    private static string FormatMetric<T>(string name, Metric<T> metric, Func<T, string> format)
        where T : struct
    {
        if (metric.Ok)
        {
            return $"{name}={format(metric.Value)}";
        }

        if (metric.Win32 is int win32)
        {
            return $"{name}=未读 {name}Win32={win32.ToString(CultureInfo.InvariantCulture)}";
        }

        if (metric.HResult is int hresult)
        {
            return $"{name}=未读 {name}HResult=0x{hresult:X8}";
        }

        return $"{name}=未读";
    }
}
