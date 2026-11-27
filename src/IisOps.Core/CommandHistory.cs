using System.Globalization;
using System.Text.Json;

namespace IisOps.Core;

public sealed class CommandHistory
{
    public const int Capacity = 1000;

    private readonly string? _path;
    private readonly List<string> _entries = [];

    public CommandHistory(string? path = null)
    {
        _path = path;
        if (path is null)
        {
            return;
        }

        if (File.Exists(path))
        {
            Load(path);
        }
    }

    public static string DefaultPath => AppPaths.HistoryFile;

    public IReadOnlyList<string> Entries => _entries;

    public void Append(string? command)
    {
        if (string.IsNullOrWhiteSpace(command))
        {
            return;
        }

        _entries.Add(command.Trim());
        if (_entries.Count > Capacity)
        {
            _entries.RemoveRange(0, _entries.Count - Capacity);
        }

        Save();
    }

    public bool TryExpand(string? input, out string expanded, out string? error)
    {
        expanded = input ?? "";
        error = null;
        var trimmed = expanded.Trim();
        if (!TryBang(trimmed, out var index))
        {
            return true;
        }

        if (index < 1 || index > _entries.Count)
        {
            error = $"!{index.ToString(CultureInfo.InvariantCulture)}：没有这条记录。";
            expanded = trimmed;
            return false;
        }

        expanded = _entries[index - 1];
        return true;
    }

    public IReadOnlyList<string> Format()
    {
        if (_entries.Count == 0)
        {
            return ["还没有命令记录。"];
        }

        var width = _entries.Count.ToString(CultureInfo.InvariantCulture).Length;
        var lines = new string[_entries.Count];
        for (var i = 0; i < _entries.Count; i++)
        {
            var number = (i + 1).ToString(CultureInfo.InvariantCulture).PadLeft(width);
            lines[i] = number + "  " + _entries[i];
        }

        return lines;
    }

    private static bool TryBang(string trimmed, out int index)
    {
        index = 0;
        if (trimmed.Length < 2 || trimmed[0] != '!')
        {
            return false;
        }

        return int.TryParse(trimmed.AsSpan(1), NumberStyles.None, CultureInfo.InvariantCulture, out index);
    }

    private void Load(string path)
    {
        try
        {
            if (!File.Exists(path))
            {
                return;
            }

            var stored = JsonSerializer.Deserialize<List<string>>(File.ReadAllText(path));
            if (stored is null)
            {
                return;
            }

            foreach (var entry in stored)
            {
                if (!string.IsNullOrWhiteSpace(entry))
                {
                    _entries.Add(entry.Trim());
                }
            }

            if (_entries.Count > Capacity)
            {
                _entries.RemoveRange(0, _entries.Count - Capacity);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
        }
    }

    private void Save()
    {
        if (string.IsNullOrEmpty(_path))
        {
            return;
        }

        try
        {
            var directory = Path.GetDirectoryName(_path);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            var json = JsonSerializer.Serialize(_entries);
            var temporary = _path + ".tmp";
            File.WriteAllText(temporary, json);
            File.Move(temporary, _path, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }
}
