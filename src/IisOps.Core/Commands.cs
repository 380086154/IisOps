using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace IisOps.Core;

public abstract record CommandRequest
{
    public sealed record Ps(bool All, bool Json, bool Watch, string? Filter, IReadOnlyList<PsSelector>? Selectors = null) : CommandRequest;

    public sealed record Help : CommandRequest;

    public sealed record Clear : CommandRequest;

    public sealed record Exit : CommandRequest;

    public sealed record History : CommandRequest;

    public sealed record Pwd : CommandRequest;

    public sealed record Cd(bool ChangeDrive, string? Path) : CommandRequest;

    public sealed record Drive(char Letter) : CommandRequest;

    public sealed record Ls(bool All, bool Long, string? Path, string? Filter) : CommandRequest;

    public sealed record Inspect(string Site, string? Filter) : CommandRequest;

    public sealed record Empty : CommandRequest;

    public sealed record Start(string Site) : CommandRequest;

    public sealed record Stop(string Site) : CommandRequest;

    public sealed record Restart(string Site) : CommandRequest;

    public sealed record Stats(string? Filter) : CommandRequest;

    public sealed record Deploy(string Site, string Archive, DeployKind Kind, string? Destination) : CommandRequest;

    public sealed record Unrecognized(string Line) : CommandRequest;
}

public sealed record PsSelector(string Key, string Value);

public enum DeployKind
{
    Frontend,
    Backend,
    Path,
}

public static class CommandParser
{
    public const string UnrecognizedLine = "无法识别。输入 help 查看用法。";

    public static CommandRequest Parse(string? input)
    {
        input = LineContinuation.Join(input);
        if (string.IsNullOrWhiteSpace(input))
        {
            return new CommandRequest.Empty();
        }

        if (!TrySplitPipe(input, out var left, out var right, out var pipeError))
        {
            return new CommandRequest.Unrecognized(pipeError ?? UnrecognizedLine);
        }

        string? filter = null;
        if (right is not null && !TryParseFilter(right, out filter, out var filterError))
        {
            return new CommandRequest.Unrecognized(filterError ?? UnrecognizedLine);
        }

        if (!TryTokenize(left, out var tokens))
        {
            return new CommandRequest.Unrecognized(UnrecognizedLine);
        }

        if (tokens.Count == 1 && filter is null)
        {
            if (tokens[0].EqualsIgnoreCase("help"))
            {
                return new CommandRequest.Help();
            }

            if (tokens[0].EqualsIgnoreCase("clear"))
            {
                return new CommandRequest.Clear();
            }

            if (tokens[0].EqualsIgnoreCase("exit"))
            {
                return new CommandRequest.Exit();
            }

            if (tokens[0].EqualsIgnoreCase("history"))
            {
                return new CommandRequest.History();
            }

            if (tokens[0].EqualsIgnoreCase("pwd"))
            {
                return new CommandRequest.Pwd();
            }

            if (TryDriveToken(tokens[0], out var letter))
            {
                return new CommandRequest.Drive(letter);
            }
        }

        if (TryParseCd(tokens, filter, out var cd))
        {
            return cd;
        }

        if (TryParseLs(tokens, filter, out var ls))
        {
            return ls;
        }

        if (TryParseDeploy(tokens, filter, out var deploy))
        {
            return deploy;
        }

        if (TryParseSite(tokens, filter, out var site))
        {
            return site;
        }

        if (TryParsePs(tokens, filter, out var ps, out var psError))
        {
            return ps;
        }

        return new CommandRequest.Unrecognized(psError ?? UnrecognizedLine);
    }

    public static string HelpText() =>
        """
        可用命令：
          iis ps
          iis ps -a
          iis ps | grep 文本
          iis ps --filter "status=Idle"
          iis ps -a --filter "status=Idle" --filter "name=站点"
          iis start 站点
          iis stop 站点
          iis restart 站点
          iis inspect 站点
          iis stats
          iis deploy 站点 压缩包 --frontend
          iis deploy 站点 压缩包 --backend
          iis deploy 站点 URL --frontend
          docker 同 iis
          pwd
          cd
          cd 目录
          cd /d 目录
          D:
          ls
          ls -a
          ls -l
          ls -la
          ls 目录
          history
          !9
          help
          clear
          exit
        findstr 与 grep 相同。docker 开头的命令和对应的 iis 命令是同一件事，只是写法。ls 的 -a 与 --all 相同，会列出点文件和隐藏文件。-l 与 --long 相同，按长格式列出权限、链接数、所有者、组、大小和修改时间。短选项可以写在一起，例如 -la。权限位按目录、只读和常见可执行扩展名近似。ps 的 -a 与 --all 相同，默认隐藏 Stopped。--filter、-f、--f 相同，可以重复。同一字段取并集，不同字段同时满足。可用字段是 name、id、status。name 的值是正则。指定了 status 时不再套用默认的 Stopped 隐藏。表里有 Ports。inspect 打印站点和它用到的应用程序池在 IIS 中的配置，密码以 *** 代替。site 下的 applications 列出每个应用程序的 path 和 status。没有选区时，在站点名上右键打开部署项，Explore 始终在最后。名称里的下划线是快捷键，例如 _Nuget 对应 N。在 Status 上右键可以查看这些应用程序。
        行末是 \ 时，回车续到下一行，不会立刻执行。引号里的规则与常见 shell 相同：单引号中的 \ 不续行。
        换目录的规则与 cmd 相同：不带 /d 时只改变当前盘里的目录，D: 再切到那个盘记住的位置。这些命令不启动 cmd.exe。
        history 显示最近 1000 条，!9 重放第 9 条。上下键翻阅同一份记录，关闭窗口后再打开还在。Tab 补全命令、路径和站点名。
        docker stats 每 2 秒刷新同一张表，Ctrl+C 停止。
        iis deploy 的压缩包可以是本地路径，也可以是 http 或 https 地址。地址以 .zip.001、.7z.001 或 .rar.001 这种分卷结尾时，会从 001 一直下载到最后一卷。
        Ctrl+C 取消当前行。Ctrl+W 删除光标前的一个词。选中文字后右键复制，没有选区时右键粘贴。Shift+Insert 也粘贴。Ctrl+Shift+C 复制选中文字。空回车只换一行。
        """;

    private static bool TryDriveToken(string token, out char letter)
    {
        letter = '\0';
        if (token.Length != 2 || !char.IsLetter(token[0]) || token[1] != ':')
        {
            return false;
        }

        letter = char.ToUpperInvariant(token[0]);
        return true;
    }

    private static bool TryParseCd(IReadOnlyList<string> tokens, string? filter, out CommandRequest.Cd cd)
    {
        cd = new CommandRequest.Cd(false, null);
        if (filter is not null || tokens.Count == 0 || !tokens[0].EqualsIgnoreCase("cd"))
        {
            return false;
        }

        if (tokens.Count == 1)
        {
            return true;
        }

        if (tokens[1].EqualsIgnoreCase("/d"))
        {
            if (tokens.Count != 3)
            {
                return false;
            }

            cd = new CommandRequest.Cd(true, tokens[2]);
            return true;
        }

        if (tokens.Count != 2)
        {
            return false;
        }

        cd = new CommandRequest.Cd(false, tokens[1]);
        return true;
    }

    private static bool TryParseLs(IReadOnlyList<string> tokens, string? filter, out CommandRequest.Ls ls)
    {
        ls = new CommandRequest.Ls(false, false, null, filter);
        if (tokens.Count == 0 || !tokens[0].EqualsIgnoreCase("ls"))
        {
            return false;
        }

        var all = false;
        var longForm = false;
        string? path = null;
        for (var i = 1; i < tokens.Count; i++)
        {
            var token = tokens[i];
            if (token.EqualsIgnoreCase("--all"))
            {
                all = true;
                continue;
            }

            if (token.EqualsIgnoreCase("--long"))
            {
                longForm = true;
                continue;
            }

            if (token.StartsWith('-'))
            {
                if (token.Length < 2 || token.StartsWith("--", StringComparison.Ordinal))
                {
                    return false;
                }

                foreach (var flag in token[1..])
                {
                    if (flag is 'a' or 'A')
                    {
                        all = true;
                        continue;
                    }

                    if (flag is 'l' or 'L')
                    {
                        longForm = true;
                        continue;
                    }

                    return false;
                }

                continue;
            }

            if (path is not null)
            {
                return false;
            }

            path = token;
        }

        ls = new CommandRequest.Ls(all, longForm, path, filter);
        return true;
    }

    private static bool TryParseDeploy(IReadOnlyList<string> tokens, string? filter, out CommandRequest.Deploy deploy)
    {
        deploy = new CommandRequest.Deploy("", "", DeployKind.Path, null);
        if (filter is not null
            || tokens.Count < 5
            || !tokens[0].EqualsIgnoreCase("iis")
            || !tokens[1].EqualsIgnoreCase("deploy"))
        {
            return false;
        }

        var site = tokens[2];
        var archive = tokens[3];
        if (tokens.Count == 5 && tokens[4].EqualsIgnoreCase("--frontend"))
        {
            deploy = new CommandRequest.Deploy(site, archive, DeployKind.Frontend, null);
            return true;
        }

        if (tokens.Count == 5 && tokens[4].EqualsIgnoreCase("--backend"))
        {
            deploy = new CommandRequest.Deploy(site, archive, DeployKind.Backend, null);
            return true;
        }

        if (tokens.Count == 6
            && tokens[4].EqualsIgnoreCase("--target")
            && TryKind(tokens[5], out var kind)
            && kind != DeployKind.Path)
        {
            deploy = new CommandRequest.Deploy(site, archive, kind, null);
            return true;
        }

        if (tokens.Count == 5 && !tokens[4].StartsWith('-'))
        {
            deploy = new CommandRequest.Deploy(site, archive, DeployKind.Path, tokens[4]);
            return true;
        }

        return false;
    }

    private static bool TryKind(string token, out DeployKind kind)
    {
        if (token.EqualsIgnoreCase("frontend"))
        {
            kind = DeployKind.Frontend;
            return true;
        }

        if (token.EqualsIgnoreCase("backend"))
        {
            kind = DeployKind.Backend;
            return true;
        }

        kind = DeployKind.Path;
        return false;
    }

    private static bool TryParseSite(IReadOnlyList<string> tokens, string? filter, out CommandRequest site)
    {
        site = new CommandRequest.Empty();
        if (tokens.Count < 2
            || !tokens[0].EqualsAnyIgnoreCase("docker", "iis"))
        {
            return false;
        }

        if (tokens[1].EqualsIgnoreCase("inspect"))
        {
            if (tokens.Count != 3)
            {
                return false;
            }

            site = new CommandRequest.Inspect(tokens[2], filter);
            return true;
        }

        if (tokens[1].EqualsIgnoreCase("stats"))
        {
            if (tokens.Count != 2)
            {
                return false;
            }

            site = new CommandRequest.Stats(filter);
            return true;
        }

        if (filter is not null || tokens.Count != 3)
        {
            return false;
        }

        if (tokens[1].EqualsIgnoreCase("start"))
        {
            site = new CommandRequest.Start(tokens[2]);
            return true;
        }

        if (tokens[1].EqualsIgnoreCase("stop"))
        {
            site = new CommandRequest.Stop(tokens[2]);
            return true;
        }

        if (tokens[1].EqualsIgnoreCase("restart"))
        {
            site = new CommandRequest.Restart(tokens[2]);
            return true;
        }

        return false;
    }

    private static bool TryParsePs(IReadOnlyList<string> tokens, string? filter, out CommandRequest.Ps ps, out string? error)
    {
        ps = new CommandRequest.Ps(false, false, false, filter);
        error = null;
        if (tokens.Count < 2)
        {
            return false;
        }

        var head = tokens[0] + " " + tokens[1];
        if (!head.EqualsAnyIgnoreCase("docker ps", "iis ps"))
        {
            return false;
        }

        var all = false;
        var json = false;
        var watch = false;
        var selectors = new List<PsSelector>();
        for (var i = 2; i < tokens.Count; i++)
        {
            var token = tokens[i];
            if (token.EqualsAnyIgnoreCase("-a", "--all"))
            {
                all = true;
                continue;
            }

            if (token.EqualsIgnoreCase("--json"))
            {
                json = true;
                continue;
            }

            if (token.EqualsIgnoreCase("--watch"))
            {
                watch = true;
                continue;
            }

            string? raw = null;
            if (token.EqualsAnyIgnoreCase("-f", "--f", "--filter"))
            {
                if (i + 1 >= tokens.Count)
                {
                    error = "筛选条件无效：必须是 key=value。";
                    return false;
                }

                raw = tokens[++i];
            }
            else if (token.StartsWith("--filter=", StringComparison.OrdinalIgnoreCase))
            {
                raw = token["--filter=".Length..];
            }
            else if (token.StartsWith("--f=", StringComparison.OrdinalIgnoreCase))
            {
                raw = token["--f=".Length..];
            }
            else if (token.StartsWith("-f=", StringComparison.OrdinalIgnoreCase))
            {
                raw = token["-f=".Length..];
            }
            else
            {
                error = UnrecognizedLine;
                return false;
            }

            if (!TrySelector(raw, out var selector, out error))
            {
                return false;
            }

            selectors.Add(selector);
        }

        ps = new CommandRequest.Ps(all, json, watch, filter, selectors);
        return true;
    }

    private static bool TrySelector(string raw, out PsSelector selector, out string? error)
    {
        selector = new PsSelector("", "");
        error = null;
        var split = raw.IndexOf('=');
        if (split <= 0)
        {
            error = "筛选条件无效：必须是 key=value。";
            return false;
        }

        var key = raw[..split];
        var value = raw[(split + 1)..];
        if (!key.EqualsAnyIgnoreCase("name", "id", "status"))
        {
            error = $"不支持的筛选字段：{key}。可用 name、id、status。";
            return false;
        }

        if (key.EqualsIgnoreCase("name"))
        {
            try
            {
                _ = new Regex(value, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(50));
            }
            catch (ArgumentException)
            {
                error = "name 的正则无效。";
                return false;
            }
        }

        selector = new PsSelector(key, value);
        return true;
    }

    private static bool TryParseFilter(string right, out string? filter, out string? error)
    {
        filter = null;
        error = null;
        if (!TryTokenize(right, out var tokens) || tokens.Count == 0)
        {
            error = UnrecognizedLine;
            return false;
        }

        if (!tokens[0].EqualsAnyIgnoreCase("grep", "findstr"))
        {
            error = UnrecognizedLine;
            return false;
        }

        if (tokens.Count == 1)
        {
            error = UnrecognizedLine;
            return false;
        }

        filter = string.Join(' ', tokens.Skip(1));
        return true;
    }

    private static bool TrySplitPipe(string input, out string left, out string? right, out string? error)
    {
        left = "";
        right = null;
        error = null;
        var quote = '\0';
        var pipeAt = -1;
        for (var i = 0; i < input.Length; i++)
        {
            var ch = input[i];
            if (quote != '\0')
            {
                if (ch == quote)
                {
                    quote = '\0';
                }

                continue;
            }

            if (ch is '"' or '\'')
            {
                quote = ch;
                continue;
            }

            if (ch is '>' or '<' or '`')
            {
                error = UnrecognizedLine;
                return false;
            }

            if (ch == '&' && i + 1 < input.Length && input[i + 1] == '&')
            {
                error = UnrecognizedLine;
                return false;
            }

            if (ch == '|')
            {
                if (i + 1 < input.Length && input[i + 1] == '|')
                {
                    error = UnrecognizedLine;
                    return false;
                }

                if (pipeAt >= 0)
                {
                    error = UnrecognizedLine;
                    return false;
                }

                pipeAt = i;
            }
        }

        if (quote != '\0')
        {
            error = UnrecognizedLine;
            return false;
        }

        if (pipeAt < 0)
        {
            left = input.Trim();
            return true;
        }

        left = input[..pipeAt].Trim();
        right = input[(pipeAt + 1)..].Trim();
        if (left.Length == 0 || right.Length == 0)
        {
            error = UnrecognizedLine;
            return false;
        }

        return true;
    }

    private static bool TryTokenize(string text, out List<string> tokens)
    {
        tokens = [];
        var current = new StringBuilder();
        var quote = '\0';
        foreach (var ch in text)
        {
            if (quote != '\0')
            {
                if (ch == quote)
                {
                    quote = '\0';
                }
                else
                {
                    current.Append(ch);
                }

                continue;
            }

            if (ch is '"' or '\'')
            {
                quote = ch;
                continue;
            }

            if (char.IsWhiteSpace(ch))
            {
                Flush(tokens, current);
                continue;
            }

            current.Append(ch);
        }

        if (quote != '\0')
        {
            return false;
        }

        Flush(tokens, current);
        return true;
    }

    private static void Flush(List<string> tokens, StringBuilder current)
    {
        if (current.Length == 0)
        {
            return;
        }

        tokens.Add(current.ToString());
        current.Clear();
    }
}

public readonly record struct TextPiece(string Text, string? Status, string? SiteAnchor = null, string? StatusSite = null);

public static class StatusTable
{
    public static string Render(IisSnapshot snapshot, bool includeStopped, string? filter, IReadOnlyList<PsSelector>? selectors = null, int maxWidth = 0)
    {
        return string.Join('\n', Lines(snapshot, includeStopped, filter, selectors, maxWidth).Select(line => string.Concat(line.Select(piece => piece.Text))));
    }

    public static IReadOnlyList<IReadOnlyList<TextPiece>> Lines(IisSnapshot snapshot, bool includeStopped, string? filter, IReadOnlyList<PsSelector>? selectors = null, int maxWidth = 0)
    {
        var header = new[] { "Site Name", "Site ID", "Status", "Uptime", "App Pool", "PID", "Ports", "Started At", "Memory" };
        var rows = snapshot.Sites
            .Where(site => Shown(site, includeStopped, selectors))
            .OrderBy(site => site.Name, StringComparer.CurrentCultureIgnoreCase)
            .Select(ToRow)
            .ToList();
        if (!string.IsNullOrEmpty(filter))
        {
            rows = rows
                .Where(row => string.Join("  ", row.Cells).ContainsAnyIgnoreCase(filter))
                .ToList();
        }

        var natural = new int[header.Length];
        for (var column = 0; column < header.Length; column++)
        {
            natural[column] = header[column].Length;
        }

        foreach (var row in rows)
        {
            for (var column = 0; column < row.Cells.Length; column++)
            {
                natural[column] = Math.Max(natural[column], row.Cells[column].Length);
            }
        }

        var widths = FitWidths(natural, maxWidth, out var separator);
        var headerLine = ToPieces(header, widths, separator, statusColumn: false, header: true, siteName: null);
        var lines = new List<IReadOnlyList<TextPiece>> { headerLine };
        lines.AddRange(rows.Select(row => ToPieces(row.Cells, widths, separator, statusColumn: true, header: false, siteName: row.SiteName)));
        return lines;
    }

    private static int[] FitWidths(int[] natural, int maxWidth, out string separator)
    {
        separator = "  ";
        var gaps = Math.Max(0, natural.Length - 1);
        var sum = natural.Sum();
        if (maxWidth <= 0 || sum + gaps * 2 <= maxWidth)
        {
            return natural;
        }

        separator = " ";
        if (sum + gaps <= maxWidth)
        {
            return natural;
        }

        var budget = Math.Max(natural.Length * 4, maxWidth - gaps);
        var floors = new int[natural.Length];
        // Site ID(1)、Status(2)、Memory(8) 宽度比较固定，优先保留完整；其余较宽列按需压缩分配。
        int[] preferredCaps = [18, int.MaxValue, int.MaxValue, 10, 14, 8, 12, 19, int.MaxValue];
        for (var i = 0; i < natural.Length; i++)
        {
            floors[i] = Math.Min(natural[i], preferredCaps[i]);
        }

        var widths = (int[])floors.Clone();
        var floorSum = widths.Sum();
        if (floorSum < budget)
        {
            var surplus = budget - floorSum;
            var need = new int[natural.Length];
            var weightedTotal = 0d;
            for (var i = 0; i < natural.Length; i++)
            {
                need[i] = Math.Max(0, natural[i] - widths[i]);
                weightedTotal += need[i] * (i == 0 ? 1.5d : 1d);
            }

            if (weightedTotal > 0)
            {
                var given = 0;
                for (var i = 0; i < natural.Length; i++)
                {
                    if (need[i] == 0) continue;
                    var share = Math.Min(need[i], (int)Math.Floor(surplus * (need[i] * (i == 0 ? 1.5d : 1d)) / weightedTotal));
                    widths[i] += share;
                    given += share;
                }

                var left = surplus - given;
                while (left > 0)
                {
                    var best = -1;
                    var bestNeed = 0;
                    for (var i = 0; i < natural.Length; i++)
                    {
                        var gap = natural[i] - widths[i];
                        if (gap > bestNeed)
                        {
                            bestNeed = gap;
                            best = i;
                        }
                    }

                    if (best < 0) break;
                    widths[best]++;
                    left--;
                }
            }
        }
        else if (floorSum > budget)
        {
            var excess = floorSum - budget;
            // 窗口极窄时先压灵活列，再压固定列，最低保留 4 字符。
            int[] shrinkOrder = [6, 4, 7, 3, 0, 5, 8, 2, 1];
            while (excess > 0)
            {
                var shrunk = false;
                foreach (var index in shrinkOrder)
                {
                    if (excess == 0) break;
                    if (widths[index] > 4)
                    {
                        widths[index]--;
                        excess--;
                        shrunk = true;
                    }
                }

                if (!shrunk) break;
            }
        }

        return widths;
    }

    private static string Truncate(string text, int width)
    {
        if (text.Length <= width) return text;
        if (width <= 1) return text[..Math.Max(0, width)];
        return text[..(width - 1)] + "…";
    }

    private static IReadOnlyList<TextPiece> ToPieces(IReadOnlyList<string> cells, IReadOnlyList<int> widths, string separator, bool statusColumn, bool header, string? siteName)
    {
        var pieces = new List<TextPiece>(cells.Count);
        for (var i = 0; i < cells.Count; i++)
        {
            var gap = i == cells.Count - 1 ? "" : separator;
            var status = header ? "Header" : statusColumn && i == 2 ? cells[i] : null;
            var value = Truncate(cells[i], widths[i]);
            if (i == 0 && siteName is not null)
            {
                var pad = Math.Max(0, widths[i] - value.Length);
                pieces.Add(new TextPiece(value, status, siteName));
                pieces.Add(new TextPiece(new string(' ', pad) + gap, null));
                continue;
            }

            var fitted = i == cells.Count - 1 ? value.PadLeft(widths[i]) : value.PadRight(widths[i]);
            pieces.Add(new TextPiece(fitted + gap, status, StatusSite: statusColumn && i == 2 ? siteName : null));
        }

        if (pieces.Count > 0)
        {
            var last = pieces[^1];
            pieces[^1] = last with { Text = last.Text.TrimEnd() };
        }

        return pieces;
    }

    private readonly record struct TableRow(string SiteName, string[] Cells);

    private static TableRow ToRow(SiteModel site)
    {
        var workers = site.AttachedWorkers;
        return new TableRow(
            site.Name,
            [
                site.Name,
                site.Id.ToString(CultureInfo.InvariantCulture),
                site.Status.ToString(),
                JoinWorkerText(workers, worker => worker.Uptime),
                PoolText(site),
                JoinWorkerText(workers, worker => worker.ProcessId.ToString(CultureInfo.InvariantCulture)),
                PortText(site),
                JoinWorkerText(workers, worker => worker.StartedAt?.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) ?? DisplayStatusRules.Missing),
                MemoryText.Format(site.WorkingSetBytes),
            ]);
    }

    public static string Ports(SiteModel site) => PortText(site);

    private static string PortText(SiteModel site)
    {
        if (!site.BindingsRead || site.Bindings.Count == 0)
        {
            return DisplayStatusRules.Missing;
        }

        var ports = new List<string>();
        foreach (var binding in site.Bindings)
        {
            var parts = binding.Information.Split(':');
            if (parts.Length < 2 || parts[1].Length == 0)
            {
                continue;
            }

            var protocol = string.IsNullOrWhiteSpace(binding.Protocol) ? "tcp" : binding.Protocol;
            ports.Add(protocol + ":" + parts[1]);
        }

        return ports.Count == 0 ? DisplayStatusRules.Missing : string.Join(", ", ports);
    }

    private static string PoolText(SiteModel site)
    {
        var names = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var application in site.Applications)
        {
            if (application.Status != DisplayStatus.Running || !seen.Add(application.PoolName))
            {
                continue;
            }

            names.Add(application.PoolName);
        }

        return names.Count == 0 ? DisplayStatusRules.Missing : string.Join(", ", names);
    }

    private static bool Shown(SiteModel site, bool includeStopped, IReadOnlyList<PsSelector>? selectors)
    {
        if (!Matches(site, selectors))
        {
            return false;
        }

        if (includeStopped || selectors?.Any(item => item.Key.EqualsIgnoreCase("status")) == true)
        {
            return true;
        }

        return site.Status != DisplayStatus.Stopped;
    }

    private static bool Matches(SiteModel site, IReadOnlyList<PsSelector>? selectors)
    {
        if (selectors is null || selectors.Count == 0)
        {
            return true;
        }

        foreach (var group in selectors.GroupBy(item => item.Key, StringComparer.OrdinalIgnoreCase))
        {
            var any = false;
            foreach (var selector in group)
            {
                if (MatchesOne(site, selector))
                {
                    any = true;
                    break;
                }
            }

            if (!any)
            {
                return false;
            }
        }

        return true;
    }

    private static bool MatchesOne(SiteModel site, PsSelector selector)
    {
        if (selector.Key.EqualsIgnoreCase("status"))
        {
            return site.Status.ToString().EqualsIgnoreCase(selector.Value);
        }

        if (selector.Key.EqualsIgnoreCase("id"))
        {
            return site.Id.ToString(CultureInfo.InvariantCulture).Equals(selector.Value, StringComparison.Ordinal);
        }

        if (selector.Key.EqualsIgnoreCase("name"))
        {
            try
            {
                return Regex.IsMatch(site.Name, selector.Value, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(50));
            }
            catch (RegexMatchTimeoutException)
            {
                return false;
            }
        }

        return false;
    }

    private static string JoinWorkerText(IReadOnlyList<WorkerModel> workers, Func<WorkerModel, string> text)
    {
        if (workers.Count == 0)
        {
            return DisplayStatusRules.Missing;
        }

        return string.Join(", ", workers.Select(text));
    }

}
