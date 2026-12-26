using System.Text.RegularExpressions;

namespace ModLoc.Core.Packaging;

internal static partial class ModTextUtils
{
    internal static string SanitizeIdentifier(string? name, string fallback, int maxLength = 0)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return fallback;
        }

        string cleaned = UnsafeCharsRegex().Replace(name, string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(cleaned))
        {
            return fallback;
        }

        string underscored = cleaned.Replace(' ', '_');
        return maxLength > 0 && underscored.Length > maxLength
            ? underscored[..maxLength]
            : underscored;
    }

    internal static string? MatchDescriptorField(Regex regex, string text)
    {
        Match m = regex.Match(text);
        return m.Success ? m.Groups[1].Value.Trim() : null;
    }

    [GeneratedRegex(@"[^A-Za-z0-9_\- ]+")]
    internal static partial Regex UnsafeCharsRegex();

    [GeneratedRegex(@"^\s*name\s*=\s*""([^""]+)""", RegexOptions.Multiline)]
    internal static partial Regex NameRegex();

    [GeneratedRegex(@"^\s*supported_version\s*=\s*""([^""]+)""", RegexOptions.Multiline)]
    internal static partial Regex SupportedVersionRegex();

    [GeneratedRegex(@"^\s*path\s*=\s*""([^""]+)""", RegexOptions.Multiline)]
    internal static partial Regex PathRegex();

    [GeneratedRegex(@"^\s*archive\s*=\s*""([^""]+)""", RegexOptions.Multiline)]
    internal static partial Regex ArchiveRegex();
}
