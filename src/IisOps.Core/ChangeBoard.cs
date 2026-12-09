namespace IisOps.Core;

public static class ChangeKind
{
    public const string Added = "added";

    public const string Updated = "updated";

    public const string Deleted = "deleted";

    /// <summary>完整读取时的占位。这条数据还在，不是本次增量。</summary>
    public const string Current = "current";
}

public sealed record ChangeEntry<T>(T Value, string Kind, long Revision, string Fingerprint);

/// <summary>
/// 不可变的变更表。对比在调用方线程上生成一份新表，读者始终拿上一份完整引用，两边互不等待。
/// 指纹相同的条目保持原修订号；只有新增、删除和指纹变化才把修订号加一。
/// </summary>
public sealed class ChangeBoard<T>
{
    public static ChangeBoard<T> Empty { get; } = new(0, new Dictionary<string, ChangeEntry<T>>(StringComparer.Ordinal));

    private ChangeBoard(long revision, Dictionary<string, ChangeEntry<T>> items)
    {
        Revision = revision;
        Items = items;
    }

    public long Revision { get; }

    public IReadOnlyDictionary<string, ChangeEntry<T>> Items { get; }

    public static ChangeBoard<T> Diff(
        ChangeBoard<T> previous,
        IReadOnlyList<(string Key, T Value, string Fingerprint)> next,
        Func<T, T, bool>? hasChanged = null)
    {
        var incoming = new Dictionary<string, (T Value, string Fingerprint)>(StringComparer.Ordinal);
        foreach (var row in next)
        {
            incoming[row.Key] = (row.Value, row.Fingerprint);
        }

        var items = new Dictionary<string, ChangeEntry<T>>(previous.Items.Count + incoming.Count, StringComparer.Ordinal);
        var changed = new List<string>();
        foreach (var pair in incoming)
        {
            if (previous.Items.TryGetValue(pair.Key, out var existing)
                && existing.Kind != ChangeKind.Deleted
                && string.Equals(existing.Fingerprint, pair.Value.Fingerprint, StringComparison.Ordinal)
                && (hasChanged is null || !hasChanged(existing.Value, pair.Value.Value)))
            {
                items[pair.Key] = existing;
                continue;
            }

            var kind = !previous.Items.ContainsKey(pair.Key) || previous.Items[pair.Key].Kind == ChangeKind.Deleted
                ? ChangeKind.Added
                : ChangeKind.Updated;
            items[pair.Key] = new ChangeEntry<T>(pair.Value.Value, kind, 0, pair.Value.Fingerprint);
            changed.Add(pair.Key);
        }

        foreach (var pair in previous.Items)
        {
            if (incoming.ContainsKey(pair.Key))
            {
                continue;
            }

            if (pair.Value.Kind == ChangeKind.Deleted)
            {
                items[pair.Key] = pair.Value;
                continue;
            }

            items[pair.Key] = new ChangeEntry<T>(pair.Value.Value, ChangeKind.Deleted, 0, pair.Value.Fingerprint);
            changed.Add(pair.Key);
        }

        if (changed.Count == 0)
        {
            return previous;
        }

        var revision = previous.Revision + 1;
        foreach (var key in changed)
        {
            var entry = items[key];
            items[key] = entry with { Revision = revision };
        }

        return new ChangeBoard<T>(revision, items);
    }

    public IReadOnlyList<ChangeEntry<T>> Select(bool full, long since)
    {
        var rows = new List<ChangeEntry<T>>();
        foreach (var entry in Items.Values)
        {
            if (full)
            {
                if (entry.Kind != ChangeKind.Deleted)
                {
                    rows.Add(entry);
                }
            }
            else if (entry.Revision > since)
            {
                rows.Add(entry);
            }
        }

        return rows;
    }
}
