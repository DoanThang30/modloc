using System.Text;
using System.Text.RegularExpressions;
using ModLoc.Core.Abstractions;
using ModLoc.Core.Models;

namespace ModLoc.Core.Formats;

public sealed partial class ParadoxYmlFormat : ILocalizationFormat
{
    public string FormatId => "paradox-yml";

    public bool CanHandle(string filePath)
    {
        string ext = Path.GetExtension(filePath);
        return ext.Equals(".yml", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".yaml", StringComparison.OrdinalIgnoreCase);
    }

    public LocalizationDocument Parse(byte[] rawBytes, string relativePath = "")
    {
        bool hasBom = rawBytes.Length >= 3
            && rawBytes[0] == 0xEF
            && rawBytes[1] == 0xBB
            && rawBytes[2] == 0xBF;

        string text = Encoding.UTF8.GetString(rawBytes, hasBom ? 3 : 0, rawBytes.Length - (hasBom ? 3 : 0));

        string header = string.Empty;
        List<LocalizationEntry> entries = [];
        int lineNumber = 0;

        foreach (ReadOnlySpan<char> rawLine in text.AsSpan().EnumerateLines())
        {
            lineNumber++;
            ReadOnlySpan<char> trimmedSpan = rawLine.TrimStart();

            if (trimmedSpan.IsWhiteSpace() || trimmedSpan[0] == '#')
            {
                continue;
            }

            if (header.Length == 0)
            {
                string trimmed = trimmedSpan.ToString();
                Match headerMatch = HeaderRegex().Match(trimmed);
                if (headerMatch.Success)
                {
                    header = headerMatch.Groups[1].Value;
                    continue;
                }
            }

            string line = rawLine.ToString();
            Match prefixMatch = EntryPrefixRegex().Match(line);
            if (!prefixMatch.Success)
            {
                continue;
            }

            string key = prefixMatch.Groups[1].Value;
            int? version = prefixMatch.Groups[2].Length > 0
                ? int.Parse(prefixMatch.Groups[2].Value)
                : null;
            int valueStart = prefixMatch.Length;

            int closingQuoteIndex = FindClosingQuoteIndex(line, valueStart);
            if (closingQuoteIndex < valueStart)
            {
                continue;
            }

            string value = line[valueStart..closingQuoteIndex];
            string remainder = line[(closingQuoteIndex + 1)..].Trim();
            string? comment = remainder.StartsWith('#') ? remainder : null;

            entries.Add(new LocalizationEntry(key, version, value, comment, lineNumber));
        }

        return new LocalizationDocument(header, entries, hasBom, relativePath);
    }

    public byte[] Serialize(LocalizationDocument document)
    {
        StringBuilder sb = new();
        string header = string.IsNullOrWhiteSpace(document.Header) ? "l_english" : document.Header.Trim();
        sb.Append(header).Append(":\r\n");

        foreach (LocalizationEntry entry in document.Entries)
        {
            string sanitizedValue = SanitizeValue(entry.Value);
            string versionText = entry.Version.HasValue ? entry.Version.Value.ToString() : string.Empty;
            sb.Append(' ')
                .Append(entry.Key)
                .Append(':')
                .Append(versionText)
                .Append(" \"")
                .Append(sanitizedValue)
                .Append('"');

            if (!string.IsNullOrWhiteSpace(entry.Comment))
            {
                sb.Append(' ').Append(entry.Comment.Trim());
            }

            sb.Append("\r\n");
        }

        string bodyText = sb.ToString();
        byte[] result = new byte[3 + Encoding.UTF8.GetByteCount(bodyText)];
        result[0] = 0xEF;
        result[1] = 0xBB;
        result[2] = 0xBF;
        Encoding.UTF8.GetBytes(bodyText, result.AsSpan(3));
        return result;
    }

    private static int FindClosingQuoteIndex(string line, int valueStart)
    {
        int closingIndex = -1;
        for (int i = valueStart; i < line.Length; i++)
        {
            if (line[i] != '"')
            {
                continue;
            }

            if (IsEscaped(line, i))
            {
                continue;
            }

            ReadOnlySpan<char> rem = line.AsSpan(i + 1).TrimStart();
            if (rem.IsEmpty || rem[0] == '#')
            {
                closingIndex = i;
            }
        }

        return closingIndex;
    }

    private static bool IsEscaped(string line, int index)
    {
        int backslashes = 0;
        for (int i = index - 1; i >= 0 && line[i] == '\\'; i--)
        {
            backslashes++;
        }

        return (backslashes % 2) == 1;
    }

    private static string SanitizeValue(string value)
    {
        string normalizedNewlines = value.Replace("\r\n", "\\n").Replace("\n", "\\n").Replace("\r", "\\n");
        StringBuilder sb = new(normalizedNewlines.Length + 8);

        for (int i = 0; i < normalizedNewlines.Length; i++)
        {
            char c = normalizedNewlines[i];
            if (c == '"' && !IsEscaped(normalizedNewlines, i))
            {
                sb.Append("\\\"");
            }
            else
            {
                sb.Append(c);
            }
        }

        return sb.ToString();
    }

    [GeneratedRegex(@"^(l_[A-Za-z0-9_]+)\s*:\s*(?:#.*)?$")]
    private static partial Regex HeaderRegex();

    [GeneratedRegex(@"^\s*([A-Za-z0-9_.\-]+)\s*:(\d*)\s*""")]
    private static partial Regex EntryPrefixRegex();
}
