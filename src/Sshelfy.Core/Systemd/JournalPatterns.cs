using System.Text;
using System.Text.RegularExpressions;

namespace Sshelfy.Core.Systemd;

/// <summary>
/// The first line of a message with everything taken out that differs from one time to the next: numbers, addresses,
/// ids and times. Messages with the same <see cref="Key"/> say the same.
/// </summary>
public sealed partial record MessageTemplate(string Key, IReadOnlyList<string> Values)
{
    // Stands for a value inside a key. Messages have no control characters, so it cannot be part of one.
    private const char Gap = '\u0001';

    // Longer lines are mostly data (JSON, SQL); the start says what it is about.
    private const int MaxLength = 400;

    public static MessageTemplate Of(string message)
    {
        var line = message.Split('\n', 2)[0].Trim();
        if (line.Length > MaxLength)
            line = line[..MaxLength];
        var values = new List<string>();
        var key = Variables().Replace(line, match =>
        {
            values.Add(match.Value);
            return Gap.ToString();
        });
        return new MessageTemplate(key, values);
    }

    /// <summary>The text with <c>*</c> for each value that is null.</summary>
    internal static string Fill(string key, IReadOnlyList<string?> values)
    {
        var text = new StringBuilder(key.Length);
        var next = 0;
        foreach (var c in key)
        {
            if (c == Gap)
                text.Append(values[next++] ?? "*");
            else
                text.Append(c);
        }

        return text.ToString();
    }

    // From the longest form to the shortest: UUID, date with time, MAC or IPv6 address, IPv4 address, 0x…, a long
    // hexadecimal id (with a digit, so that words such as "defaced" stay), any other number.
    [GeneratedRegex(
        @"\b[0-9a-fA-F]{8}(?:-[0-9a-fA-F]{4}){3}-[0-9a-fA-F]{12}\b"
        + @"|\b\d{4}-\d{2}-\d{2}[T ]\d{2}:\d{2}(?::\d{2}(?:[.,]\d+)?)?(?:Z|[+-]\d{2}:?\d{2})?"
        + @"|(?<![0-9a-zA-Z:])(?:[0-9a-fA-F]{0,4}:){3,7}[0-9a-fA-F]{1,4}(?![0-9a-zA-Z:])"
        + @"|\b\d{1,3}(?:\.\d{1,3}){3}\b"
        + @"|\b0x[0-9a-fA-F]+\b"
        + @"|\b(?=[a-fA-F]*\d)[0-9a-fA-F]{8,}\b"
        + @"|\d+(?:[.,:]\d+)*")]
    private static partial Regex Variables();
}

/// <summary>Entries that say the same, apart from numbers and the like.</summary>
public sealed class JournalGroup
{
    private readonly string _key;
    private readonly string?[] _shared;

    internal JournalGroup(JournalEntry first, MessageTemplate template)
    {
        First = first;
        Last = first;
        Count = 1;
        _key = template.Key;
        _shared = [.. template.Values];
    }

    public JournalEntry First { get; }

    public JournalEntry Last { get; private set; }

    public int Count { get; private set; }

    /// <summary>What all of them have in common, with <c>*</c> in the places that differ; also a filter that finds them.</summary>
    public string Pattern => MessageTemplate.Fill(_key, _shared);

    internal void Add(JournalEntry entry, MessageTemplate template)
    {
        Last = entry;
        Count++;
        for (var i = 0; i < _shared.Length; i++)
        {
            if (_shared[i] != template.Values[i])
                _shared[i] = null;
        }
    }
}

/// <summary>Sorts journal entries into groups that say the same.</summary>
public sealed class JournalGroups
{
    private readonly Dictionary<(string Source, JournalLevel Level, string Key), JournalGroup> _groups = [];

    public IReadOnlyCollection<JournalGroup> All => _groups.Values;

    /// <summary>Counts the entry; oldest first.</summary>
    public JournalGroup Add(JournalEntry entry)
    {
        var template = MessageTemplate.Of(entry.Message);
        var key = (entry.Source, entry.Level, template.Key);
        if (_groups.TryGetValue(key, out var group))
            group.Add(entry, template);
        else
            _groups[key] = group = new JournalGroup(entry, template);
        return group;
    }

    /// <summary>The group of one entry among <paramref name="entries"/>.</summary>
    public static JournalGroup Like(JournalEntry entry, IEnumerable<JournalEntry> entries)
    {
        var groups = new JournalGroups();
        foreach (var other in entries.Where(e => e.Level == entry.Level && e.Source == entry.Source))
            groups.Add(other);
        return groups._groups.TryGetValue((entry.Source, entry.Level, MessageTemplate.Of(entry.Message).Key), out var group)
            ? group
            : groups.Add(entry);
    }
}

public static class JournalFilter
{
    /// <summary>Whether the text contains the filter, in any case; <c>*</c> in the filter stands for anything.</summary>
    public static bool Matches(string filter, string text)
    {
        var from = 0;
        foreach (var part in filter.Split('*', StringSplitOptions.RemoveEmptyEntries))
        {
            var at = text.IndexOf(part, from, StringComparison.CurrentCultureIgnoreCase);
            if (at < 0)
                return false;
            from = Math.Min(text.Length, at + part.Length);
        }

        return true;
    }
}
