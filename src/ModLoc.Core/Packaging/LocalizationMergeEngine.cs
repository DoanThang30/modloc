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

        Dictionary<string, Dictionary<string, BatchItem>> translatedByFile = new(StringComparer.OrdinalIgnoreCase);
        HashSet<string> targetFiles = new(StringComparer.OrdinalIgnoreCase);

        foreach (BatchFile batch in batches)
        {
            foreach (BatchItem item in batch.Items)
            {
                if (item.Status != BatchItemStatus.Translated || string.IsNullOrEmpty(item.TranslatedText))
                {
                    continue;
                }

                string relFile = item.RelativeTargetFile.Replace('\\', '/');
                if (!translatedByFile.TryGetValue(relFile, out Dictionary<string, BatchItem>? map))
                {
                    map = new Dictionary<string, BatchItem>(StringComparer.Ordinal);
                    translatedByFile[relFile] = map;
                    targetFiles.Add(relFile);
                }

                map[item.Key] = item;
            }
        }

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
            translatedByFile.TryGetValue(relPath, out Dictionary<string, BatchItem>? translatedMap);
            List<PassThroughEntry>? passEntries = null;
            manifest?.PassThroughByTargetFile.TryGetValue(relPath, out passEntries);

            string sourceEnglishPath = Path.Combine(fullModRoot, relPath.Replace('/', Path.DirectorySeparatorChar));
            List<LocalizationEntry> outEntries = [];
            HashSet<string> seenKeys = new(StringComparer.Ordinal);
            int fileEntriesApplied = 0;

            if (File.Exists(sourceEnglishPath))
            {
                LocalizationDocument origDoc = _format.Parse(File.ReadAllBytes(sourceEnglishPath), relPath);
                foreach (LocalizationEntry orig in origDoc.Entries)
                {
                    if (translatedMap is not null && translatedMap.TryGetValue(orig.Key, out BatchItem? replacement))
                    {
                        outEntries.Add(orig with { Value = replacement.TranslatedText! });
                        fileEntriesApplied++;
                    }
                    else
                    {
                        outEntries.Add(orig);
                    }

                    seenKeys.Add(orig.Key);
                }

                fileEntriesApplied += AppendTranslatedMissing(outEntries, seenKeys, translatedMap);
                AppendPassThroughMissing(outEntries, seenKeys, passEntries);
            }
            else
            {
                AppendPassThroughMissing(outEntries, seenKeys, passEntries);
                fileEntriesApplied += AppendTranslatedMissing(outEntries, seenKeys, translatedMap);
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

    private static int AppendTranslatedMissing(
        List<LocalizationEntry> outEntries,
        HashSet<string> seenKeys,
        Dictionary<string, BatchItem>? translatedMap)
    {
        if (translatedMap is null)
        {
            return 0;
        }

        int added = 0;
        foreach ((string key, BatchItem extra) in translatedMap)
        {
            if (seenKeys.Add(key))
            {
                outEntries.Add(new LocalizationEntry(key, extra.Version ?? 0, extra.TranslatedText!));
                added++;
            }
        }

        return added;
    }

    private static void AppendPassThroughMissing(
        List<LocalizationEntry> outEntries,
        HashSet<string> seenKeys,
        List<PassThroughEntry>? passEntries)
    {
        if (passEntries is null)
        {
            return;
        }

        foreach (PassThroughEntry p in passEntries)
        {
            if (seenKeys.Add(p.Key))
            {
                outEntries.Add(new LocalizationEntry(p.Key, p.Version ?? 0, p.Value));
            }
        }
    }
}
