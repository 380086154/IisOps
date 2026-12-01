using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using Microsoft.Web.Administration;

namespace IisOps.Infrastructure;

internal static class IisInspect
{
    private static readonly ReferenceComparer Identity = new();

    public static string Format(
        Site site,
        IReadOnlyList<(string Name, ApplicationPool? Pool)> pools,
        IReadOnlyList<(string Path, string Status)> applications)
    {
        using var stream = new MemoryStream();
        using var writer = new Utf8JsonWriter(stream, new JsonWriterOptions
        {
            Indented = true,
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        });
        writer.WriteStartArray();
        writer.WriteStartObject();
        writer.WritePropertyName("site");
        WriteElement(
            writer,
            site,
            [("state", Read(() => site.State.ToString()))],
            0,
            new HashSet<ConfigurationElement>(Identity),
            () => WriteApplications(writer, applications));
        writer.WritePropertyName("applicationPools");
        writer.WriteStartArray();
        foreach (var (name, pool) in pools)
        {
            if (pool is null)
            {
                writer.WriteStartObject();
                writer.WriteString("name", name);
                writer.WriteBoolean("missing", true);
                writer.WriteEndObject();
                continue;
            }

            WriteElement(writer, pool, [("state", Read(() => pool.State.ToString()))], 0, new HashSet<ConfigurationElement>(Identity));
        }

        writer.WriteEndArray();
        writer.WriteEndObject();
        writer.WriteEndArray();
        writer.Flush();
        return Encoding.UTF8.GetString(stream.ToArray());
    }

    private static void WriteElement(
        Utf8JsonWriter writer,
        ConfigurationElement element,
        IReadOnlyList<(string Name, object? Value)> extras,
        int depth,
        HashSet<ConfigurationElement> stack,
        Action? beforeEnd = null)
    {
        writer.WriteStartObject();
        if (depth > 12 || !stack.Add(element))
        {
            writer.WriteString("readError", depth > 12 ? "too deep" : "cycle");
            writer.WriteEndObject();
            return;
        }

        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (name, value) in extras)
        {
            if (used.Add(name))
            {
                WriteValue(writer, name, value);
            }
        }

        try
        {
            foreach (ConfigurationAttribute attribute in element.Attributes)
            {
                var name = attribute.Name;
                if (string.IsNullOrEmpty(name) || !used.Add(name))
                {
                    continue;
                }

                WriteValue(writer, name, ReadAttribute(attribute));
            }
        }
        catch (Exception)
        {
        }

        foreach (var group in Children(element))
        {
            var name = group.Key;
            if (!used.Add(name))
            {
                name += "Items";
                if (!used.Add(name))
                {
                    continue;
                }
            }

            writer.WritePropertyName(name);
            if (group.Value.Count == 1)
            {
                WriteElement(writer, group.Value[0], [], depth + 1, stack);
            }
            else
            {
                writer.WriteStartArray();
                foreach (var child in group.Value)
                {
                    WriteElement(writer, child, [], depth + 1, stack);
                }

                writer.WriteEndArray();
            }
        }

        if (beforeEnd is not null && used.Add("applications"))
        {
            beforeEnd();
        }

        writer.WriteEndObject();
    }

    private static void WriteApplications(Utf8JsonWriter writer, IReadOnlyList<(string Path, string Status)> applications)
    {
        writer.WritePropertyName("applications");
        writer.WriteStartArray();
        foreach (var (path, status) in applications)
        {
            writer.WriteStartObject();
            writer.WriteString("path", path);
            writer.WriteString("status", status);
            writer.WriteEndObject();
        }

        writer.WriteEndArray();
    }

    private static List<KeyValuePair<string, List<ConfigurationElement>>> Children(ConfigurationElement element)
    {
        var order = new List<string>();
        var groups = new Dictionary<string, List<ConfigurationElement>>(StringComparer.OrdinalIgnoreCase);
        var seen = new HashSet<ConfigurationElement>(Identity);
        void Add(ConfigurationElement? child)
        {
            if (child is null || !seen.Add(child))
            {
                return;
            }

            var name = child.ElementTagName;
            if (string.IsNullOrEmpty(name))
            {
                name = "item";
            }

            if (!groups.TryGetValue(name, out var list))
            {
                list = [];
                groups[name] = list;
                order.Add(name);
            }

            list.Add(child);
        }

        try
        {
            foreach (ConfigurationElement child in element.ChildElements)
            {
                Add(child);
            }
        }
        catch (Exception)
        {
        }

        if (element is ConfigurationElementCollection collection)
        {
            var count = 0;
            try
            {
                count = collection.Count;
            }
            catch (Exception)
            {
            }

            for (var i = 0; i < count; i++)
            {
                try
                {
                    Add(collection[i]);
                }
                catch (Exception)
                {
                }
            }
        }

        return order.Select(name => new KeyValuePair<string, List<ConfigurationElement>>(name, groups[name])).ToList();
    }

    private static object? ReadAttribute(ConfigurationAttribute attribute)
    {
        if (IsSecret(attribute.Name))
        {
            try
            {
                var value = attribute.Value;
                return value is null || Convert.ToString(value, CultureInfo.InvariantCulture)?.Length == 0 ? "" : "***";
            }
            catch (Exception)
            {
                return "***";
            }
        }

        return Read(() => attribute.Value);
    }

    private static object? Read(Func<object?> read)
    {
        try
        {
            return read();
        }
        catch (Exception)
        {
            return "<unavailable>";
        }
    }

    private static bool IsSecret(string name) =>
        name.ContainsAnyIgnoreCase("password");

    private static void WriteValue(Utf8JsonWriter writer, string name, object? value)
    {
        switch (value)
        {
            case null:
                writer.WriteNull(name);
                break;
            case bool flag:
                writer.WriteBoolean(name, flag);
                break;
            case byte number:
                writer.WriteNumber(name, number);
                break;
            case short number:
                writer.WriteNumber(name, number);
                break;
            case int number:
                writer.WriteNumber(name, number);
                break;
            case long number:
                writer.WriteNumber(name, number);
                break;
            case float number:
                writer.WriteNumber(name, number);
                break;
            case double number:
                writer.WriteNumber(name, number);
                break;
            case decimal number:
                writer.WriteNumber(name, number);
                break;
            case byte[] bytes:
                writer.WriteString(name, Convert.ToHexString(bytes));
                break;
            default:
                writer.WriteString(name, Convert.ToString(value, CultureInfo.InvariantCulture));
                break;
        }
    }

    private sealed class ReferenceComparer : IEqualityComparer<ConfigurationElement>
    {
        public bool Equals(ConfigurationElement? left, ConfigurationElement? right) => ReferenceEquals(left, right);

        public int GetHashCode(ConfigurationElement element) => RuntimeHelpers.GetHashCode(element);
    }
}
