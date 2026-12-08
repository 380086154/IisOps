using System.Text.Json;
using IisOps.Core;

namespace IisOps.Web;

public sealed class LanguageStore
{
    private readonly Lock _gate = new();

    public LanguageStore(string root, string builtin)
    {
        Root = root;
        Builtin = builtin;
        Directory.CreateDirectory(root);
    }

    public string Root { get; }

    public string Builtin { get; }

    public IReadOnlyList<InstalledLanguage> Installed()
    {
        lock (_gate)
        {
            if (!Directory.Exists(Root))
            {
                return [];
            }

            var list = new List<InstalledLanguage>();
            foreach (var file in Directory.EnumerateFiles(Root, "*.json"))
            {
                try
                {
                    var document = JsonDocument.Parse(File.ReadAllText(file));
                    var code = document.RootElement.GetProperty("code").GetString() ?? "";
                    var name = document.RootElement.GetProperty("name").GetString() ?? code;
                    var count = document.RootElement.GetProperty("strings").EnumerateObject().Count();
                    list.Add(new InstalledLanguage(code, name, count));
                }
                catch (JsonException)
                {
                }
            }

            return list;
        }
    }

    public string? Read(string code)
    {
        if (code is "zh" or "en")
        {
            var builtin = Path.Combine(Builtin, code + ".json");
            return File.Exists(builtin) ? File.ReadAllText(builtin) : null;
        }

        var path = Path.Combine(Root, code + ".json");
        return File.Exists(path) ? File.ReadAllText(path) : null;
    }

    public string? Save(LanguageDocument document)
    {
        lock (_gate)
        {
            var payload = JsonSerializer.Serialize(new
            {
                code = document.Code,
                name = document.Name,
                strings = document.Strings,
            });
            File.WriteAllText(Path.Combine(Root, document.Code + ".json"), payload);
            return null;
        }
    }

    public bool Delete(string code)
    {
        if (code is "zh" or "en")
        {
            return false;
        }

        var path = Path.Combine(Root, code + ".json");
        if (!File.Exists(path))
        {
            return false;
        }

        File.Delete(path);
        return true;
    }

    public IReadOnlyDictionary<string, string> English()
    {
        var text = Read("en");
        if (text is null)
        {
            return new Dictionary<string, string>();
        }

        using var document = JsonDocument.Parse(text);
        return document.RootElement.GetProperty("strings").EnumerateObject()
            .ToDictionary(item => item.Name, item => item.Value.GetString() ?? "", StringComparer.Ordinal);
    }
}

public sealed record InstalledLanguage(string Code, string Name, int Count);
