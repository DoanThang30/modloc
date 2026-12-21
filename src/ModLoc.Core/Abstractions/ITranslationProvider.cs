using ModLoc.Core.Models;

namespace ModLoc.Core.Abstractions;

public interface ITranslationProvider
{
    string ProviderName { get; }

    Task<IReadOnlyDictionary<string, string>> TranslateBatchAsync(
        IReadOnlyList<TranslationPromptItem> items,
        IReadOnlyDictionary<string, string> matchedGlossary,
        CancellationToken cancellationToken = default);
}
