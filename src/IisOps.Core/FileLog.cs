using System.Globalization;
using System.Text;

namespace IisOps.Core;

public sealed class FileLog : IDisposable, IDiagnosticLog
{
    private readonly string _directory;
    private readonly long _maxBytes;
    private readonly int _maxFiles;
    private readonly Lock _gate = new();
    private StreamWriter? _writer;
    private string? _path;

    public FileLog(string directory, long maxBytes = 10 * 1024 * 1024, int maxFiles = 7)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxBytes);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxFiles);
        _directory = directory;
        _maxBytes = maxBytes;
        _maxFiles = maxFiles;
    }

    public string? CurrentPath
    {
        get
        {
            lock (_gate)
            {
                return _path;
            }
        }
    }

    public void Write(string level, string category, string message)
    {
        lock (_gate)
        {
            WriteUnlocked(level, category, message);
        }
    }

    public void WriteException(Exception exception)
    {
        ArgumentNullException.ThrowIfNull(exception);
        lock (_gate)
        {
            WriteExceptionUnlocked(exception, 0);
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            _writer?.Dispose();
            _writer = null;
        }
    }

    private void WriteUnlocked(string level, string category, string message)
    {
        EnsureWriter();
        var line = string.Join(
            '\t',
            Timestamp(),
            LogText.Flat(level),
            LogText.Flat(category),
            LogText.Flat(message));
        _writer!.WriteLine(line);
        RotateIfNeeded();
    }

    private void WriteExceptionUnlocked(Exception exception, int depth)
    {
        if (depth >= 8)
        {
            return;
        }

        EnsureWriter();
        _writer!.WriteLine($"{exception.GetType().FullName}\t0x{exception.HResult:X8}");
        var frames = exception.StackTrace?.Split(["\r\n", "\n"], StringSplitOptions.None) ?? [];
        var written = 0;
        foreach (var frame in frames)
        {
            if (written == 20)
            {
                break;
            }

            _writer.WriteLine(LogText.Flat(frame));
            written++;
        }

        if (exception.InnerException is not null)
        {
            WriteExceptionUnlocked(exception.InnerException, depth + 1);
        }

        RotateIfNeeded();
    }

    private void EnsureWriter()
    {
        if (_writer is not null)
        {
            return;
        }

        Directory.CreateDirectory(_directory);
        _path = NextPath(DateTime.UtcNow);
        var stream = new FileStream(_path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite);
        _writer = new StreamWriter(stream, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false))
        {
            AutoFlush = true,
            NewLine = "\n",
        };
        PruneUnlocked();
    }

    private void RotateIfNeeded()
    {
        if (_writer is null || _writer.BaseStream.Length < _maxBytes)
        {
            return;
        }

        _writer.Dispose();
        _writer = null;
        PruneUnlocked();
    }

    private string NextPath(DateTime now)
    {
        var date = now.ToString("yyyyMMdd", CultureInfo.InvariantCulture);
        for (var sequence = 1; ; sequence++)
        {
            var path = PathFor(date, sequence);
            if (!File.Exists(path) || new FileInfo(path).Length < _maxBytes)
            {
                return path;
            }
        }
    }

    private string PathFor(string date, int sequence)
    {
        var name = sequence == 1
            ? $"iis-{date}.log"
            : $"iis-{date}-{sequence.ToString(CultureInfo.InvariantCulture)}.log";
        return Path.Combine(_directory, name);
    }

    private void PruneUnlocked()
    {
        var files = Directory.GetFiles(_directory, "iis-*.log")
            .Select(path => (Path: path, Key: LogFileKey.Parse(Path.GetFileName(path))))
            .Where(item => item.Key is not null)
            .OrderByDescending(item => item.Key)
            .ToList();

        while (files.Count > _maxFiles)
        {
            var victimIndex = files.Count - 1;
            if (string.Equals(files[victimIndex].Path, _path, StringComparison.OrdinalIgnoreCase) && files.Count > 1)
            {
                victimIndex = files.Count - 2;
            }

            if (string.Equals(files[victimIndex].Path, _path, StringComparison.OrdinalIgnoreCase))
            {
                break;
            }

            try
            {
                File.Delete(files[victimIndex].Path);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }

            files.RemoveAt(victimIndex);
        }
    }

    private static string Timestamp() =>
        DateTimeOffset.UtcNow.ToString("yyyy-MM-ddTHH:mm:ss.fffzzz", CultureInfo.InvariantCulture);
}

internal readonly record struct LogFileKey(string Date, int Sequence) : IComparable<LogFileKey>
{
    public int CompareTo(LogFileKey other)
    {
        var date = string.CompareOrdinal(Date, other.Date);
        return date != 0 ? date : Sequence.CompareTo(other.Sequence);
    }

    public static LogFileKey? Parse(string? fileName)
    {
        if (string.IsNullOrEmpty(fileName)
            || !fileName.StartsWith("iis-", StringComparison.Ordinal)
            || !fileName.EndsWith(".log", StringComparison.Ordinal))
        {
            return null;
        }

        var stem = fileName["iis-".Length..^".log".Length];
        var dash = stem.IndexOf('-', StringComparison.Ordinal);
        if (dash < 0)
        {
            return stem.Length == 8 ? new LogFileKey(stem, 1) : null;
        }

        var date = stem[..dash];
        if (date.Length != 8
            || !int.TryParse(stem[(dash + 1)..], NumberStyles.None, CultureInfo.InvariantCulture, out var sequence)
            || sequence < 2)
        {
            return null;
        }

        return new LogFileKey(date, sequence);
    }
}
