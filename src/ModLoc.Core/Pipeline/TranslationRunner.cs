using ModLoc.Core.Abstractions;
using ModLoc.Core.Glossary;
using ModLoc.Core.Linting;
using ModLoc.Core.Models;

namespace ModLoc.Core.Pipeline;

public sealed record TranslationRunSummary(
    int TotalBatches,
    int TranslatedCount,
    int SkippedAlreadyTranslatedCount,
    int FailedLintCount);

public sealed class TranslationRunner
{
    private static readonly IReadOnlyDictionary<string, string> EmptyGlossary = new Dictionary<string, string>();

    public async Task<TranslationRunSummary> RunAsync(
        string workDir,
        ITranslationProvider provider,
        GlossaryMatcher? glossary = null,
        int maxRetries = 2,
        Action<string>? log = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(provider);
        BatchStore store = new(workDir);
        IReadOnlyList<BatchFile> batches = store.LoadAllBatches();

        int translatedCount = 0;
        int skippedCount = 0;
        int failedCount = 0;

        foreach (BatchFile batch in batches)
        {
            List<BatchItem> remaining = batch.Items
                .Where(item => item.Status != BatchItemStatus.Translated)
                .ToList();

            skippedCount += batch.Items.Count - remaining.Count;

            if (remaining.Count == 0)
            {
                log?.Invoke($"Batch {batch.BatchIndex:D4}: skipped (all {batch.Items.Count} items already translated).");
                continue;
            }

            int attempts = Math.Max(1, maxRetries + 1);
            for (int attempt = 1; attempt <= attempts && remaining.Count > 0; attempt++)
            {
                cancellationToken.ThrowIfCancellationRequested();

                IReadOnlyDictionary<string, string> matchedGlossary = glossary is not null
                    ? glossary.MatchForTexts(remaining.Select(r => r.SourceText))
                    : EmptyGlossary;

                List<TranslationPromptItem> promptItems = remaining
                    .Select(item => new TranslationPromptItem(
                        item.Id,
                        item.Key,
                        item.SourceText,
                        attempt > 1 && item.LintErrors.Count > 0 ? item.LintErrors : null))
                    .ToList();

                log?.Invoke(
                    $"Batch {batch.BatchIndex:D4} attempt {attempt}/{attempts}: translating {promptItems.Count} item(s) via {provider.ProviderName}...");

                IReadOnlyDictionary<string, string> responses = await provider.TranslateBatchAsync(
                    promptItems,
                    matchedGlossary,
                    cancellationToken);

                List<BatchItem> nextRemaining = [];
                foreach (BatchItem item in remaining)
                {
                    if (!responses.TryGetValue(item.Id, out string? translated) || string.IsNullOrWhiteSpace(translated))
                    {
                        item.Status = BatchItemStatus.FailedLint;
                        item.LintErrors = ["Provider did not return a translation for this item."];
                        nextRemaining.Add(item);
                        continue;
                    }

                    IReadOnlyList<LintIssue> issues = TokenLinter.ValidatePair(
                        item.Key,
                        item.SourceText,
                        translated,
                        requireNoCjk: true);

                    List<string> errors = issues
                        .Where(i => i.Severity == LintSeverity.Error)
                        .Select(i => $"{i.Code}: {i.Message}")
                        .ToList();

                    if (errors.Count == 0)
                    {
                        item.TranslatedText = translated;
                        item.Status = BatchItemStatus.Translated;
                        item.LintErrors = [];
                        translatedCount++;
                    }
                    else
                    {
                        item.TranslatedText = translated;
                        item.Status = BatchItemStatus.FailedLint;
                        item.LintErrors = errors;
                        nextRemaining.Add(item);
                    }
                }

                store.SaveBatch(batch);
                remaining = nextRemaining;
            }

            if (remaining.Count > 0)
            {
                failedCount += remaining.Count;
                log?.Invoke($"Batch {batch.BatchIndex:D4}: {remaining.Count} item(s) still failing lint after retries.");
            }
            else
            {
                log?.Invoke($"Batch {batch.BatchIndex:D4}: completed cleanly.");
            }
        }

        return new TranslationRunSummary(batches.Count, translatedCount, skippedCount, failedCount);
    }
}
