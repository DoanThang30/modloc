using System.Text.RegularExpressions;
using ModLoc.Core.Models;

namespace ModLoc.Core.Linting;

public static partial class TokenLinter
{
    public static IReadOnlyList<LintIssue> ValidatePair(
        string key,
        string sourceText,
        string translatedText,
        bool requireNoCjk = true)
    {
        List<LintIssue> issues = [];

        if (translatedText.Contains('\r') || translatedText.Contains('\n'))
        {
            issues.Add(new LintIssue(
                LintSeverity.Error,
                "RAW_NEWLINE_IN_VALUE",
                "Value contains raw newline character(s); use escaped \\n instead.",
                key));
        }

        CompareTokenMultisets(
            issues,
            key,
            ExtractTokens(VariableRegex(), sourceText),
            ExtractTokens(VariableRegex(), translatedText),
            "MISSING_VARIABLE",
            "EXTRA_VARIABLE",
            "variable");

        CompareTokenMultisets(
            issues,
            key,
            ExtractTokens(BracketExprRegex(), sourceText),
            ExtractTokens(BracketExprRegex(), translatedText),
            "MISSING_BRACKET_EXPR",
            "EXTRA_BRACKET_EXPR",
            "bracket expression");

        CompareTokenMultisets(
            issues,
            key,
            ExtractTokens(IconOrTagRegex(), sourceText),
            ExtractTokens(IconOrTagRegex(), translatedText),
            "MISSING_ICON",
            "EXTRA_ICON",
            "icon/tag");

        int srcOpen = ColorOpenRegex().Count(sourceText);
        int srcClose = ColorCloseRegex().Count(sourceText);
        int dstOpen = ColorOpenRegex().Count(translatedText);
        int dstClose = ColorCloseRegex().Count(translatedText);

        if (srcOpen == srcClose && dstOpen != dstClose)
        {
            issues.Add(new LintIssue(
                LintSeverity.Error,
                "UNBALANCED_COLOR_CODE",
                $"Unbalanced color formatting: found {dstOpen} color opener(s) and {dstClose} reset marker(s) (§!).",
                key));
        }
        else if (srcOpen > 0 && dstOpen == 0)
        {
            issues.Add(new LintIssue(
                LintSeverity.Warning,
                "DROPPED_COLOR_FORMATTING",
                $"Source had {srcOpen} color code(s) but translation has none.",
                key));
        }

        if (requireNoCjk && CjkDetector.ContainsCjk(translatedText))
        {
            issues.Add(new LintIssue(
                LintSeverity.Error,
                "STILL_CONTAINS_CJK",
                "Translated text still contains untranslated CJK characters.",
                key));
        }

        return issues;
    }

    public static IReadOnlyList<LintIssue> LintDocument(
        LocalizationDocument doc,
        LocalizationDocument? referenceSourceDoc = null,
        bool requireUtf8Bom = true,
        bool checkUntranslatedCjk = false)
    {
        List<LintIssue> issues = [];

        if (requireUtf8Bom && !doc.HasUtf8Bom)
        {
            issues.Add(new LintIssue(
                LintSeverity.Error,
                "MISSING_BOM",
                "File is missing required UTF-8 BOM (EF BB BF). HOI4 ignores localization files without BOM."));
        }

        if (string.IsNullOrWhiteSpace(doc.Header))
        {
            issues.Add(new LintIssue(
                LintSeverity.Error,
                "MISSING_HEADER",
                "File is missing a valid Paradox language header (for example, l_english:)."));
        }

        HashSet<string> seenKeys = new(StringComparer.Ordinal);
        Dictionary<string, LocalizationEntry>? sourceMap = null;

        if (referenceSourceDoc is not null)
        {
            sourceMap = new Dictionary<string, LocalizationEntry>(StringComparer.Ordinal);
            foreach (LocalizationEntry src in referenceSourceDoc.Entries)
            {
                sourceMap[src.Key] = src;
            }
        }

        foreach (LocalizationEntry entry in doc.Entries)
        {
            if (!seenKeys.Add(entry.Key))
            {
                issues.Add(new LintIssue(
                    LintSeverity.Warning,
                    "DUPLICATE_KEY",
                    $"Duplicate localization key '{entry.Key}'.",
                    entry.Key,
                    entry.LineNumber));
            }

            if (entry.Value.Contains('\r') || entry.Value.Contains('\n'))
            {
                issues.Add(new LintIssue(
                    LintSeverity.Error,
                    "RAW_NEWLINE_IN_VALUE",
                    "Value contains raw newline character(s); use escaped \\n instead.",
                    entry.Key,
                    entry.LineNumber));
            }

            int openCount = ColorOpenRegex().Count(entry.Value);
            int closeCount = ColorCloseRegex().Count(entry.Value);
            if (closeCount > 0 && openCount != closeCount)
            {
                issues.Add(new LintIssue(
                    LintSeverity.Error,
                    "UNBALANCED_COLOR_CODE",
                    $"Unbalanced color formatting: {openCount} opener(s) vs {closeCount} reset marker(s) (§!).",
                    entry.Key,
                    entry.LineNumber));
            }

            if (checkUntranslatedCjk && CjkDetector.ContainsCjk(entry.Value))
            {
                issues.Add(new LintIssue(
                    LintSeverity.Error,
                    "STILL_CONTAINS_CJK",
                    $"Entry '{entry.Key}' contains CJK characters.",
                    entry.Key,
                    entry.LineNumber));
            }

            if (sourceMap is not null && sourceMap.TryGetValue(entry.Key, out LocalizationEntry? srcEntry))
            {
                foreach (LintIssue pairIssue in ValidatePair(
                    entry.Key,
                    srcEntry.Value,
                    entry.Value,
                    requireNoCjk: checkUntranslatedCjk))
                {
                    // Avoid duplicating identical codes already emitted above
                    if (pairIssue.Code is "STILL_CONTAINS_CJK" or "RAW_NEWLINE_IN_VALUE" or "UNBALANCED_COLOR_CODE")
                    {
                        bool alreadyExists = issues.Any(i => i.Key == entry.Key && i.Code == pairIssue.Code);
                        if (alreadyExists)
                        {
                            continue;
                        }
                    }

                    issues.Add(pairIssue with { LineNumber = entry.LineNumber });
                }
            }
        }

        return issues;
    }

    private static Dictionary<string, int> ExtractTokens(Regex regex, string text)
    {
        Dictionary<string, int> counts = new(StringComparer.Ordinal);
        foreach (Match match in regex.Matches(text))
        {
            string token = match.Value;
            counts[token] = counts.GetValueOrDefault(token) + 1;
        }

        return counts;
    }

    private static void CompareTokenMultisets(
        List<LintIssue> issues,
        string key,
        Dictionary<string, int> source,
        Dictionary<string, int> target,
        string missingCode,
        string extraCode,
        string label)
    {
        foreach ((string token, int srcCount) in source)
        {
            int dstCount = target.GetValueOrDefault(token);
            if (dstCount < srcCount)
            {
                issues.Add(new LintIssue(
                    LintSeverity.Error,
                    missingCode,
                    $"Missing {label} '{token}' (expected {srcCount}, found {dstCount}).",
                    key));
            }
        }

        foreach ((string token, int dstCount) in target)
        {
            int srcCount = source.GetValueOrDefault(token);
            if (dstCount > srcCount)
            {
                issues.Add(new LintIssue(
                    LintSeverity.Error,
                    extraCode,
                    $"Unexpected {label} '{token}' (expected {srcCount}, found {dstCount}).",
                    key));
            }
        }
    }

    [GeneratedRegex(@"\$[^$\r\n]+\$")]
    private static partial Regex VariableRegex();

    [GeneratedRegex(@"\[[^\[\]\r\n]+\]")]
    private static partial Regex BracketExprRegex();

    [GeneratedRegex(@"£[A-Za-z0-9_]+|(?<![A-Za-z0-9])@[A-Z0-9]{3}\b")]
    private static partial Regex IconOrTagRegex();

    [GeneratedRegex(@"§[A-Za-z0-9]")]
    private static partial Regex ColorOpenRegex();

    [GeneratedRegex(@"§!")]
    private static partial Regex ColorCloseRegex();
}
