namespace ModLoc.Core.Models;

public sealed record LocalizationEntry(
    string Key,
    int? Version,
    string Value,
    string? Comment = null,
    int LineNumber = 0);

public sealed record LocalizationDocument(
    string Header,
    IReadOnlyList<LocalizationEntry> Entries,
    bool HasUtf8Bom,
    string SourceRelativePath = "");

public enum LintSeverity
{
    Warning,
    Error
}

public sealed record LintIssue(
    LintSeverity Severity,
    string Code,
    string Message,
    string? Key = null,
    int? LineNumber = null);

public enum BatchItemStatus
{
    Pending,
    Translated,
    FailedLint
}

public sealed class BatchItem
{
    public string Id { get; set; } = string.Empty;
    public string RelativeTargetFile { get; set; } = string.Empty;
    public string Key { get; set; } = string.Empty;
    public int? Version { get; set; }
    public string SourceText { get; set; } = string.Empty;
    public string? TranslatedText { get; set; }
    public BatchItemStatus Status { get; set; } = BatchItemStatus.Pending;
    public List<string> LintErrors { get; set; } = [];
}

public sealed class BatchFile
{
    public int BatchIndex { get; set; }
    public DateTimeOffset CreatedAtUtc { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset UpdatedAtUtc { get; set; } = DateTimeOffset.UtcNow;
    public List<BatchItem> Items { get; set; } = [];
}

public sealed record PassThroughEntry(string Key, int? Version, string Value);

public sealed class ScanManifest
{
    public string ModRootPath { get; set; } = string.Empty;
    public DateTimeOffset ScannedAtUtc { get; set; } = DateTimeOffset.UtcNow;
    public int TotalEnglishFiles { get; set; }
    public int TotalChineseFiles { get; set; }
    public int TotalQueuedItems { get; set; }
    public int AlreadyTranslatedItems { get; set; }
    public int TotalBatches { get; set; }
    public int PendingBatches { get; set; }
    public Dictionary<string, List<PassThroughEntry>> PassThroughByTargetFile { get; set; } =
        new(StringComparer.OrdinalIgnoreCase);
}

public sealed record TranslationPromptItem(
    string Id,
    string Key,
    string SourceText,
    IReadOnlyList<string>? RetryFeedback = null);
