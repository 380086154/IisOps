namespace IisOps.Core;

public sealed record DeployTarget(string Name, string? Path, bool Restart, int Sort, long Id = 0, string? VersionRule = null);

/// <summary>
/// 每个站点的部署项。默认是 _Frontend（不重启）和 _Backend（部署后重启）。
/// 名称里的第一个下划线是快捷键标记，和 WPF 菜单一样：_Frontend 的快捷键是 F，显示为 Frontend。
/// 这两项只在用户设置后才写入数据库，名称以这里的常量为准。
/// </summary>
public static class DeployTargetRules
{
    public const string FrontendName = "_Frontend";

    public const string BackendName = "_Backend";

    public static IReadOnlyList<DeployTarget> Defaults(string? frontend, string? backend) =>
    [
        new(FrontendName, Blank(frontend), false, 0),
        new(BackendName, Blank(backend), true, 1),
    ];

    public static string Display(string? name)
    {
        var text = name ?? "";
        var chars = new System.Text.StringBuilder(text.Length);
        var skipped = false;
        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] == '_' && i + 1 < text.Length && text[i + 1] == '_')
            {
                chars.Append('_');
                i++;
                continue;
            }

            if (!skipped && text[i] == '_')
            {
                skipped = true;
                continue;
            }

            chars.Append(text[i]);
        }

        var shown = chars.ToString().Trim();
        return shown.Length == 0 ? text.Trim() : shown;
    }

    public static bool Same(string? left, string? right) =>
        Display(left).Equals(Display(right), StringComparison.OrdinalIgnoreCase);

    public static DeployTarget? Find(IReadOnlyList<DeployTarget> targets, string? name) =>
        string.IsNullOrWhiteSpace(name) ? null : targets.FirstOrDefault(item => Same(item.Name, name));

    public static string? PathOf(IReadOnlyList<DeployTarget> targets, bool frontend)
    {
        var named = Find(targets, frontend ? FrontendName : BackendName);
        if (named is not null)
        {
            return Blank(named.Path);
        }

        var fallback = frontend
            ? targets.FirstOrDefault(item => !item.Restart) ?? targets.FirstOrDefault()
            : targets.FirstOrDefault(item => item.Restart) ?? (targets.Count > 1 ? targets[1] : null);
        return Blank(fallback?.Path);
    }

    public static IReadOnlyList<DeployTarget> WithPath(IReadOnlyList<DeployTarget> targets, bool frontend, string path)
    {
        var list = targets.Count == 0 ? Defaults(null, null).ToList() : targets.ToList();
        var wanted = frontend ? FrontendName : BackendName;
        var index = list.FindIndex(item => Same(item.Name, wanted));
        if (index < 0)
        {
            index = frontend ? list.FindIndex(item => !item.Restart) : list.FindIndex(item => item.Restart);
        }

        if (index < 0)
        {
            list.Add(new DeployTarget(wanted, path, !frontend, list.Count));
            return list;
        }

        list[index] = list[index] with { Path = path };
        return list;
    }

    public static bool TryOne(DeployTarget target, out DeployTarget cleaned, out string error)
    {
        var name = (target.Name ?? "").Trim();
        if (Display(name).Length == 0)
        {
            cleaned = target;
            error = "部署项需要名称。";
            return false;
        }

        cleaned = new DeployTarget(name, Blank(target.Path), target.Restart, target.Sort, target.Id, VersionBumpRules.NormalizeJson(target.VersionRule));
        error = "";
        return true;
    }

    public static bool TryNormalize(IReadOnlyList<DeployTarget> targets, out IReadOnlyList<DeployTarget> cleaned, out string error)
    {
        cleaned = [];
        error = "";
        if (targets.Count == 0)
        {
            error = "至少保留一个部署项。";
            return false;
        }

        var ordered = targets
            .Select((item, index) => (item, index))
            .OrderBy(pair => pair.item.Sort)
            .ThenBy(pair => pair.index)
            .ToArray();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var list = new List<DeployTarget>(ordered.Length);
        for (var i = 0; i < ordered.Length; i++)
        {
            if (!TryOne(ordered[i].item, out var item, out error))
            {
                return false;
            }

            if (!seen.Add(Display(item.Name)))
            {
                error = "部署项名称不能重复。";
                return false;
            }

            list.Add(item with { Sort = i });
        }

        cleaned = list;
        return true;
    }

    private static string? Blank(string? path) => string.IsNullOrWhiteSpace(path) ? null : path.Trim();
}
