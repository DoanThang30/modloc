using System.Text.Json;

namespace ModLoc.Core.Glossary;

public sealed class GlossaryMatcher
{
    private readonly List<KeyValuePair<string, string>> _entries;

    public GlossaryMatcher(IEnumerable<KeyValuePair<string, string>> entries)
    {
        _entries = entries
            .Where(kvp => !string.IsNullOrWhiteSpace(kvp.Key) && !string.IsNullOrWhiteSpace(kvp.Value))
            .DistinctBy(kvp => kvp.Key, StringComparer.Ordinal)
            .OrderByDescending(kvp => kvp.Key.Length)
            .ToList();
    }

    public int Count => _entries.Count;

    public static GlossaryMatcher LoadFromFile(string path)
    {
        if (!File.Exists(path))
        {
            throw new FileNotFoundException($"Glossary file not found: {path}", path);
        }

        string ext = Path.GetExtension(path);
        if (ext.Equals(".json", StringComparison.OrdinalIgnoreCase))
        {
            string json = File.ReadAllText(path);
            Dictionary<string, string> dict = JsonSerializer.Deserialize<Dictionary<string, string>>(json) ?? [];
            return new GlossaryMatcher(dict);
        }

        char separator = ext.Equals(".tsv", StringComparison.OrdinalIgnoreCase) ? '\t' : ',';
        List<KeyValuePair<string, string>> pairs = [];

        foreach (string rawLine in File.ReadLines(path))
        {
            string line = rawLine.Trim();
            if (line.Length == 0 || line.StartsWith('#'))
            {
                continue;
            }

            List<string> cols = ParseDelimitedLine(line, separator);
            if (cols.Count < 2)
            {
                continue;
            }

            string source = cols[0].Trim();
            string target = cols[1].Trim();

            if (pairs.Count == 0
                && source.Equals("source", StringComparison.OrdinalIgnoreCase)
                && target.Equals("target", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            pairs.Add(new KeyValuePair<string, string>(source, target));
        }

        return new GlossaryMatcher(pairs);
    }

    public IReadOnlyDictionary<string, string> MatchForTexts(IEnumerable<string> sourceTexts)
    {
        string combined = string.Join('\n', sourceTexts);
        Dictionary<string, string> matched = new(StringComparer.Ordinal);

        foreach ((string source, string target) in _entries)
        {
            if (combined.Contains(source, StringComparison.Ordinal))
            {
                matched[source] = target;
            }
        }

        return matched;
    }

    private static List<string> ParseDelimitedLine(string line, char separator)
    {
        List<string> result = [];
        bool inQuotes = false;
        System.Text.StringBuilder current = new();

        for (int i = 0; i < line.Length; i++)
        {
            char c = line[i];
            if (c == '"')
            {
                if (inQuotes && i + 1 < line.Length && line[i + 1] == '"')
                {
                    current.Append('"');
                    i++;
                }
                else
                {
                    inQuotes = !inQuotes;
                }
            }
            else if (c == separator && !inQuotes)
            {
                result.Add(current.ToString());
                current.Clear();
            }
            else
            {
                current.Append(c);
            }
        }

        result.Add(current.ToString());
        return result;
    }
}
