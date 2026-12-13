using System.Text.RegularExpressions;

namespace Sshelfy.Core.Import;

/// <summary>
/// Reads Ansible inventories (INI or YAML) into hosts. Understands ansible_host, ansible_port, ansible_user
/// (or ansible_ssh_user), ansible_ssh_private_key_file, group and all vars, and numeric host ranges like web[01:03].
/// Dynamic inventories (scripts, plugins) are not run.
/// </summary>
public static partial class AnsibleInventory
{
    private const int MaxRangeHosts = 1000;

    public static SshConfigParseResult Parse(string text, string? homeDirectory = null)
    {
        var trimmed = text.TrimStart('﻿');
        var isYaml = trimmed.Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.Length > 0 && !l.StartsWith('#')) is { } first
                     && (first == "---" || (first.EndsWith(':') && !first.StartsWith('[')));
        var warnings = new List<string>();
        var hosts = new Dictionary<string, Dictionary<string, string>>(StringComparer.Ordinal);
        var order = new List<string>();
        var groupHosts = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        var groupVars = new Dictionary<string, Dictionary<string, string>>(StringComparer.Ordinal);
        var children = new Dictionary<string, List<string>>(StringComparer.Ordinal);

        void AddHost(string group, string pattern, Dictionary<string, string> vars)
        {
            foreach (var name in Expand(pattern, warnings))
            {
                if (!hosts.TryGetValue(name, out var existing))
                {
                    hosts[name] = existing = new Dictionary<string, string>(StringComparer.Ordinal);
                    order.Add(name);
                }
                foreach (var (k, v) in vars)
                    existing[k] = v;
                List(groupHosts, group).Add(name);
            }
        }

        if (isYaml)
            ParseYaml(trimmed, AddHost, groupVars, children, warnings);
        else
            ParseIni(trimmed, AddHost, groupVars, children);

        // Effective vars: all → parent groups → group → host (host wins).
        var parents = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (var (parent, kids) in children)
            foreach (var kid in kids)
                List(parents, kid).Add(parent);

        var result = new List<SshConfigHost>();
        foreach (var name in order)
        {
            var effective = new Dictionary<string, string>(StringComparer.Ordinal);
            if (groupVars.TryGetValue("all", out var all))
                Merge(effective, all);
            foreach (var group in GroupsOf(name, groupHosts, parents))
                if (groupVars.TryGetValue(group, out var gv))
                    Merge(effective, gv);
            Merge(effective, hosts[name]);

            if (effective.TryGetValue("ansible_connection", out var connection) && connection is "local" or "winrm" or "psrp" or "docker")
                continue;

            var address = effective.GetValueOrDefault("ansible_host") ?? effective.GetValueOrDefault("ansible_ssh_host") ?? name;
            var port = 22;
            if ((effective.GetValueOrDefault("ansible_port") ?? effective.GetValueOrDefault("ansible_ssh_port")) is { } p)
            {
                if (!int.TryParse(p, out port) || port is < 1 or > 65535)
                {
                    warnings.Add($"{name}: port \"{p}\" is not a number, 22 is used.");
                    port = 22;
                }
            }
            var user = effective.GetValueOrDefault("ansible_user") ?? effective.GetValueOrDefault("ansible_ssh_user");
            var key = effective.GetValueOrDefault("ansible_ssh_private_key_file") ?? effective.GetValueOrDefault("ansible_private_key_file");
            if (key is not null && homeDirectory is not null && key.StartsWith('~'))
                key = Path.Combine(homeDirectory, key.TrimStart('~').TrimStart('/', '\\'));
            if (address.Contains("{{", StringComparison.Ordinal) || user?.Contains("{{", StringComparison.Ordinal) == true)
            {
                warnings.Add($"{name}: uses Jinja templates, which are not evaluated; skipped.");
                continue;
            }
            result.Add(new SshConfigHost(name, address, port, user, key is null ? [] : [key], null));
        }
        return new SshConfigParseResult(result, warnings);
    }

    // ------------------------------------------------------------------ INI

    private static void ParseIni(string text, Action<string, string, Dictionary<string, string>> addHost,
        Dictionary<string, Dictionary<string, string>> groupVars, Dictionary<string, List<string>> children)
    {
        var section = "ungrouped";
        var kind = "hosts";
        foreach (var raw in text.Split('\n'))
        {
            var line = StripComment(raw).Trim();
            if (line.Length == 0)
                continue;
            if (line.StartsWith('[') && line.EndsWith(']'))
            {
                var header = line[1..^1].Trim();
                var colon = header.IndexOf(':');
                section = colon < 0 ? header : header[..colon];
                kind = colon < 0 ? "hosts" : header[(colon + 1)..];
                continue;
            }

            var tokens = Tokens(line);
            switch (kind)
            {
                case "vars":
                    var eq = line.IndexOf('=');
                    if (eq > 0)
                        Map(groupVars, section)[line[..eq].Trim()] = Unquote(line[(eq + 1)..].Trim());
                    break;
                case "children":
                    List(children, section).Add(tokens[0]);
                    break;
                default:
                    var vars = new Dictionary<string, string>(StringComparer.Ordinal);
                    foreach (var token in tokens.Skip(1))
                    {
                        var i = token.IndexOf('=');
                        if (i > 0)
                            vars[token[..i]] = Unquote(token[(i + 1)..]);
                    }
                    var pattern = tokens[0];
                    if (HostWithPort().Match(pattern) is { Success: true } m)
                    {
                        pattern = m.Groups[1].Value;
                        vars.TryAdd("ansible_port", m.Groups[2].Value);
                    }
                    addHost(section, pattern, vars);
                    break;
            }
        }
    }

    // ------------------------------------------------------------------ YAML (the subset inventories use: nested maps)

    private sealed record Node(string Key, string? Value, List<Node> Children);

    private static void ParseYaml(string text, Action<string, string, Dictionary<string, string>> addHost,
        Dictionary<string, Dictionary<string, string>> groupVars, Dictionary<string, List<string>> children, List<string> warnings)
    {
        var root = new Node("", null, []);
        var stack = new List<(int Indent, Node Node)> { (-1, root) };
        foreach (var raw in text.Split('\n'))
        {
            var noComment = StripComment(raw).TrimEnd('\r', ' ', '\t');
            var content = noComment.TrimStart();
            if (content.Length == 0 || content == "---" || content == "...")
                continue;
            if (content.StartsWith("- ", StringComparison.Ordinal))
            {
                warnings.Add("Lists in the YAML inventory are ignored.");
                continue;
            }
            var indent = noComment.Length - content.Length;
            var colon = content.IndexOf(':');
            if (colon <= 0)
                continue;
            var key = Unquote(content[..colon].Trim());
            var value = content[(colon + 1)..].Trim();
            while (stack[^1].Indent >= indent)
                stack.RemoveAt(stack.Count - 1);
            var node = new Node(key, value.Length == 0 || value is "{}" or "~" or "null" ? null : Unquote(value), []);
            if (value.StartsWith('{') && !value.StartsWith("{{", StringComparison.Ordinal) && value != "{}")
            {
                var position = 0;
                if (InlineMap(value, ref position) is { } entries && value[position..].Trim().Length == 0)
                    node = new Node(key, null, entries);
                else
                    warnings.Add($"{key}: could not read \"{value}\"; check this entry.");
            }
            stack[^1].Node.Children.Add(node);
            stack.Add((indent, node));
        }

        void Group(Node group)
        {
            foreach (var section in group.Children)
            {
                switch (section.Key)
                {
                    case "hosts":
                        foreach (var host in section.Children)
                            addHost(group.Key, host.Key, host.Children.Where(v => v.Value is not null).ToDictionary(v => v.Key, v => v.Value!, StringComparer.Ordinal));
                        break;
                    case "vars":
                        foreach (var v in section.Children.Where(v => v.Value is not null))
                            Map(groupVars, group.Key)[v.Key] = v.Value!;
                        break;
                    case "children":
                        foreach (var child in section.Children)
                        {
                            List(children, group.Key).Add(child.Key);
                            Group(child);
                        }
                        break;
                }
            }
        }

        foreach (var top in root.Children)
            Group(top);
    }

    /// <summary>"{ansible_host: 10.0.0.5, vars: {a: b}}" from its opening brace; null when it is not a map like that.</summary>
    private static List<Node>? InlineMap(string text, ref int position)
    {
        var entries = new List<Node>();
        position++; // {
        while (true)
        {
            SkipSpaces(text, ref position);
            if (position < text.Length && text[position] == '}')
            {
                position++;
                return entries;
            }

            if (Scalar(text, ref position, ":,}") is not { Length: > 0 } key)
                return null;
            string? value = null;
            List<Node> children = [];
            if (position < text.Length && text[position] == ':')
            {
                position++;
                SkipSpaces(text, ref position);
                if (position < text.Length && text[position] == '{')
                {
                    if (InlineMap(text, ref position) is not { } nested)
                        return null;
                    children = nested;
                }
                else
                {
                    value = Scalar(text, ref position, ",}") is { Length: > 0 } v && v is not ("~" or "null") ? v : null;
                }
            }
            entries.Add(new Node(key, value, children));

            SkipSpaces(text, ref position);
            if (position >= text.Length)
                return null;
            if (text[position] == ',')
                position++;
            else if (text[position] != '}')
                return null;
        }
    }

    private static string? Scalar(string text, ref int position, string ends)
    {
        if (position < text.Length && text[position] is '"' or '\'')
        {
            var close = text.IndexOf(text[position], position + 1);
            if (close < 0)
                return null;
            var quoted = text[(position + 1)..close];
            position = close + 1;
            return quoted;
        }
        var start = position;
        while (position < text.Length && !ends.Contains(text[position]))
            position++;
        return text[start..position].Trim();
    }

    private static void SkipSpaces(string text, ref int position)
    {
        while (position < text.Length && char.IsWhiteSpace(text[position]))
            position++;
    }

    // ------------------------------------------------------------------ helpers

    /// <summary>"web1.example.com:5309" or "web[01:03]:2222"; not an IPv6 address.</summary>
    [GeneratedRegex(@"^((?:[^:\[\]]|\[[^\]]*\])+):(\d+)$")]
    private static partial Regex HostWithPort();

    private static IEnumerable<string> GroupsOf(string host, Dictionary<string, List<string>> groupHosts, Dictionary<string, List<string>> parents)
    {
        var direct = groupHosts.Where(g => g.Value.Contains(host)).Select(g => g.Key).ToList();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var ordered = new List<string>();

        void Visit(string group)
        {
            if (!seen.Add(group))
                return;
            foreach (var parent in parents.GetValueOrDefault(group) ?? [])
                Visit(parent);
            ordered.Add(group);
        }

        foreach (var g in direct)
            Visit(g);
        return ordered.Where(g => g != "all");
    }

    /// <summary>web[01:03].example → web01.example, web02.example, web03.example (zero padding kept); letters a:c too.</summary>
    private static IEnumerable<string> Expand(string pattern, List<string> warnings)
    {
        var match = RangePattern().Match(pattern);
        if (!match.Success)
            return [pattern];

        var (from, to) = (match.Groups[1].Value, match.Groups[2].Value);
        var prefix = pattern[..match.Index];
        var suffix = pattern[(match.Index + match.Length)..];
        var names = new List<string>();
        if (int.TryParse(from, out var a) && int.TryParse(to, out var b) && a <= b)
        {
            if (b - a >= MaxRangeHosts)
            {
                warnings.Add($"{pattern}: range too large; skipped.");
                return [];
            }
            for (var i = a; i <= b; i++)
                names.AddRange(Expand(prefix + i.ToString().PadLeft(from.Length, '0') + suffix, warnings));
        }
        else if (from.Length == 1 && to.Length == 1 && char.IsLetter(from[0]) && from[0] <= to[0])
        {
            for (var c = from[0]; c <= to[0]; c++)
                names.AddRange(Expand(prefix + c + suffix, warnings));
        }
        else
        {
            return [pattern];
        }
        return names;
    }

    [GeneratedRegex(@"\[([0-9a-zA-Z]+):([0-9a-zA-Z]+)\]")]
    private static partial Regex RangePattern();

    private static List<string> Tokens(string line) =>
        TokenPattern().Matches(line).Select(m => m.Value).ToList();

    [GeneratedRegex(@"[^\s=]+=(""[^""]*""|'[^']*'|\S*)|\S+")]
    private static partial Regex TokenPattern();

    private static string StripComment(string line)
    {
        var quote = '\0';
        for (var i = 0; i < line.Length; i++)
        {
            var c = line[i];
            if (quote != '\0')
            {
                if (c == quote)
                    quote = '\0';
            }
            else if (c is '"' or '\'')
            {
                quote = c;
            }
            else if ((c == '#' || c == ';') && (i == 0 || char.IsWhiteSpace(line[i - 1])))
            {
                return line[..i];
            }
        }
        return line;
    }

    private static string Unquote(string value) =>
        value.Length >= 2 && (value[0] == '"' && value[^1] == '"' || value[0] == '\'' && value[^1] == '\'') ? value[1..^1] : value;

    private static List<string> List(Dictionary<string, List<string>> map, string key) =>
        map.TryGetValue(key, out var list) ? list : map[key] = [];

    private static Dictionary<string, string> Map(Dictionary<string, Dictionary<string, string>> map, string key) =>
        map.TryGetValue(key, out var d) ? d : map[key] = new Dictionary<string, string>(StringComparer.Ordinal);

    private static void Merge(Dictionary<string, string> into, Dictionary<string, string> from)
    {
        foreach (var (k, v) in from)
            into[k] = v;
    }
}
