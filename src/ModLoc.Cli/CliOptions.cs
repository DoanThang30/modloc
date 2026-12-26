namespace ModLoc.Cli;

internal sealed class ParsedOptions(Dictionary<string, string> values, HashSet<string> flags)
{
    public string? Get(string key) => values.TryGetValue(key, out string? v) ? v : null;
    public bool HasFlag(string key) => flags.Contains(key);

    public static ParsedOptions Parse(string[] args)
    {
        Dictionary<string, string> values = new(StringComparer.OrdinalIgnoreCase);
        HashSet<string> flags = new(StringComparer.OrdinalIgnoreCase);

        for (int i = 0; i < args.Length; i++)
        {
            string token = args[i];
            if (!token.StartsWith("--", StringComparison.Ordinal))
            {
                continue;
            }

            string key = token[2..];
            if (i + 1 < args.Length && !args[i + 1].StartsWith("--", StringComparison.Ordinal))
            {
                values[key] = args[i + 1];
                i++;
            }
            else
            {
                flags.Add(key);
            }
        }

        return new ParsedOptions(values, flags);
    }
}
