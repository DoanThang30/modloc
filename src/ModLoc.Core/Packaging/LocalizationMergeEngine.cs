using ModLoc.Core.Formats;
using ModLoc.Core.Models;
using ModLoc.Core.Pipeline;

namespace ModLoc.Core.Packaging;

public sealed record MergedLocalizationFile(
    string RelativePath,
    LocalizationDocument Document,
    int EntriesApplied);

public sealed class LocalizationMergeEngine
{
    private readonly ParadoxYmlFormat _format = new();

    public IReadOnlyList<MergedLocalizationFile> BuildMergedDocuments(string modRootPath, string workDir)
    {
        string fullModRoot = Path.GetFullPath(modRootPath);

        BatchStore store = new(workDir);
        ScanManifest? manifest = store.LoadManifest();
        IReadOnlyList<BatchFile> batches = store.LoadAllBatches();

        Dictionary<string, List<BatchItem>> translatedByFile = batches
            .SelectMany(b => b.Items)
            .Where(i => i.Status == BatchItemStatus.Translated && !string.IsNullOrEmpty(i.TranslatedText))
            .GroupBy(i => i.RelativeTargetFile.Replace('\\', '/'), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.OrdinalIgnoreCase);

        HashSet<string> targetFiles = new(translatedByFile.Keys, StringComparer.OrdinalIgnoreCase);
        if (manifest is not null)
        {
            foreach (string passFile in manifest.PassThroughByTargetFile.Keys)
            {
                targetFiles.Add(passFile.Replace('\\', '/'));
            }
        }

        List<MergedLocalizationFile> merged = [];

        foreach (string relPath in targetFiles.OrderBy(p => p, StringComparer.OrdinalIgnoreCase))
        {
            Dictionary<string, BatchItem> translatedMap = translatedByFile.TryGetValue(relPath, out List<BatchItem>? list)
                ? list.GroupBy(i => i.Key, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.Last(), StringComparer.Ordinal)
                : new Dictionary<string, BatchItem>(StringComparer.Ordinal);

            string sourceEnglishPath = Path.Combine(fullModRoot, relPath.Replace('/', Path.DirectorySeparatorChar));
            List<LocalizationEntry> outEntries = [];
            HashSet<string> existingOrAddedKeys = new(StringComparer.Ordinal);
            int fileEntriesApplied = 0;

            if (File.Exists(sourceEnglishPath))
            {
                LocalizationDocument origDoc = _format.Parse(File.ReadAllBytes(sourceEnglishPath), relPath);

                foreach (LocalizationEntry orig in origDoc.Entries)
                {
                    if (translatedMap.TryGetValue(orig.Key, out BatchItem? replacement))
                    {
                        outEntries.Add(orig with { Value = replacement.TranslatedText! });
                        existingOrAddedKeys.Add(orig.Key);
                        fileEntriesApplied++;
                    }
                    else
                    {
                        outEntries.Add(orig);
                        existingOrAddedKeys.Add(orig.Key);
                    }
                }

                // Append translated keys that came from l_simp_chinese but were missing in l_english
                foreach ((string key, BatchItem extra) in translatedMap)
                {
                    if (existingOrAddedKeys.Add(key))
                    {
                        outEntries.Add(new LocalizationEntry(key, extra.Version ?? 0, extra.TranslatedText!));
                        fileEntriesApplied++;
                    }
                }

                // Also append non-CJK pass-through keys from l_simp_chinese missing in l_english
                if (manifest is not null
                    && manifest.PassThroughByTargetFile.TryGetValue(relPath, out List<PassThroughEntry>? passEntries))
                {
                    foreach (PassThroughEntry p in passEntries)
                    {
                        if (existingOrAddedKeys.Add(p.Key))
                        {
                            outEntries.Add(new LocalizationEntry(p.Key, p.Version ?? 0, p.Value));
                        }
                    }
                }
            }
            else
            {
                if (manifest is not null
                    && manifest.PassThroughByTargetFile.TryGetValue(relPath, out List<PassThroughEntry>? passEntries))
                {
                    foreach (PassThroughEntry p in passEntries)
                    {
                        if (existingOrAddedKeys.Add(p.Key))
                        {
                            outEntries.Add(new LocalizationEntry(p.Key, p.Version ?? 0, p.Value));
                        }
                    }
                }

                foreach (BatchItem item in translatedMap.Values)
                {
                    if (existingOrAddedKeys.Add(item.Key))
                    {
                        outEntries.Add(new LocalizationEntry(item.Key, item.Version ?? 0, item.TranslatedText!));
                        fileEntriesApplied++;
                    }
                }
            }

            if (outEntries.Count == 0)
            {
                continue;
            }

            LocalizationDocument outDoc = new("l_english", outEntries, HasUtf8Bom: true, relPath);
            merged.Add(new MergedLocalizationFile(relPath, outDoc, fileEntriesApplied));
        }

        return merged;
    }
}
