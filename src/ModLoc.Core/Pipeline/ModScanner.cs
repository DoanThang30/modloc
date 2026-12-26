using ModLoc.Core.Formats;
using ModLoc.Core.Linting;
using ModLoc.Core.Models;

namespace ModLoc.Core.Pipeline;

public sealed class ModScanner
{
    private readonly ParadoxYmlFormat _format = new();

    public ScanManifest Scan(string modRootPath, string workDir, int batchSize = 40)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(modRootPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(workDir);
        if (batchSize <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(batchSize), "Batch size must be positive.");
        }

        string fullModRoot = Path.GetFullPath(modRootPath);
        if (!Directory.Exists(fullModRoot))
        {
            throw new DirectoryNotFoundException($"Mod directory not found: {fullModRoot}");
        }

        string searchRoot = Directory.Exists(Path.Combine(fullModRoot, "localisation"))
            ? Path.Combine(fullModRoot, "localisation")
            : fullModRoot;

        string[] ymlFiles = Directory.GetFiles(searchRoot, "*.yml", SearchOption.AllDirectories)
            .OrderBy(p => p, StringComparer.OrdinalIgnoreCase)
            .ToArray();

        Dictionary<string, LocalizationDocument> englishDocs = new(StringComparer.OrdinalIgnoreCase);
        Dictionary<string, LocalizationDocument> chineseDocs = new(StringComparer.OrdinalIgnoreCase);

        foreach (string file in ymlFiles)
        {
            string relPath = Path.GetRelativePath(fullModRoot, file).Replace('\\', '/');
            bool isEnglish = relPath.EndsWith("_l_english.yml", StringComparison.OrdinalIgnoreCase);
            bool isChinese = !isEnglish && relPath.EndsWith("_l_simp_chinese.yml", StringComparison.OrdinalIgnoreCase);
            if (!isEnglish && !isChinese)
            {
                continue;
            }

            byte[] rawBytes = File.ReadAllBytes(file);
            if (isEnglish)
            {
                englishDocs[relPath] = _format.Parse(rawBytes, relPath);
            }
            else
            {
                chineseDocs[relPath] = _format.Parse(rawBytes, relPath);
            }
        }

        BatchStore store = new(workDir);
        Dictionary<string, BatchItem> previousByKey = new(StringComparer.OrdinalIgnoreCase);
        foreach (BatchFile prevBatch in store.LoadAllBatches())
        {
            foreach (BatchItem item in prevBatch.Items)
            {
                previousByKey[MakeLookupKey(item.RelativeTargetFile, item.Key)] = item;
            }
        }

        List<BatchItem> queued = [];
        HashSet<string> queuedIds = new(StringComparer.OrdinalIgnoreCase);
        Dictionary<string, List<PassThroughEntry>> passThrough = new(StringComparer.OrdinalIgnoreCase);

        // 1. Scan existing l_english files for CJK contamination
        foreach ((string relPath, LocalizationDocument doc) in englishDocs.OrderBy(k => k.Key, StringComparer.OrdinalIgnoreCase))
        {
            foreach (LocalizationEntry entry in doc.Entries)
            {
                if (!CjkDetector.ContainsCjk(entry.Value))
                {
                    continue;
                }

                string id = MakeLookupKey(relPath, entry.Key);
                if (!queuedIds.Add(id))
                {
                    continue;
                }

                queued.Add(CreateOrReuseItem(id, relPath, entry.Key, entry.Version, entry.Value, previousByKey));
            }
        }

        // 2. Scan l_simp_chinese files for missing keys or Chinese-only files
        foreach ((string zhRelPath, LocalizationDocument zhDoc) in chineseDocs.OrderBy(k => k.Key, StringComparer.OrdinalIgnoreCase))
        {
            string targetEnRelPath = MapChinesePathToEnglish(zhRelPath);
            bool hasEnglishFile = englishDocs.TryGetValue(targetEnRelPath, out LocalizationDocument? enDoc);
            Dictionary<string, LocalizationEntry>? enEntriesByKey = hasEnglishFile
                ? enDoc!.Entries.GroupBy(e => e.Key, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.Last(), StringComparer.Ordinal)
                : null;

            foreach (LocalizationEntry zhEntry in zhDoc.Entries)
            {
                if (enEntriesByKey is not null
                    && enEntriesByKey.TryGetValue(zhEntry.Key, out LocalizationEntry? existingEn)
                    && !CjkDetector.ContainsCjk(existingEn.Value))
                {
                    continue;
                }

                string id = MakeLookupKey(targetEnRelPath, zhEntry.Key);
                if (queuedIds.Contains(id))
                {
                    continue;
                }

                if (CjkDetector.ContainsCjk(zhEntry.Value))
                {
                    queuedIds.Add(id);
                    queued.Add(CreateOrReuseItem(id, targetEnRelPath, zhEntry.Key, zhEntry.Version, zhEntry.Value, previousByKey));
                }
                else if (!hasEnglishFile || (enEntriesByKey is not null && !enEntriesByKey.ContainsKey(zhEntry.Key)))
                {
                    if (!passThrough.TryGetValue(targetEnRelPath, out List<PassThroughEntry>? list))
                    {
                        list = [];
                        passThrough[targetEnRelPath] = list;
                    }

                    list.Add(new PassThroughEntry(zhEntry.Key, zhEntry.Version, zhEntry.Value));
                }
            }
        }

        List<BatchFile> batches = [];
        for (int i = 0; i < queued.Count; i += batchSize)
        {
            int count = Math.Min(batchSize, queued.Count - i);
            batches.Add(new BatchFile
            {
                BatchIndex = (i / batchSize) + 1,
                Items = queued.GetRange(i, count)
            });
        }

        ScanManifest manifest = new()
        {
            ModRootPath = fullModRoot,
            ScannedAtUtc = DateTimeOffset.UtcNow,
            TotalEnglishFiles = englishDocs.Count,
            TotalChineseFiles = chineseDocs.Count,
            TotalQueuedItems = queued.Count,
            AlreadyTranslatedItems = queued.Count(i => i.Status == BatchItemStatus.Translated),
            TotalBatches = batches.Count,
            PendingBatches = batches.Count(b => b.Items.Any(i => i.Status != BatchItemStatus.Translated)),
            PassThroughByTargetFile = passThrough
        };

        store.ReplaceAllBatches(batches);
        store.SaveManifest(manifest);
        return manifest;
    }

    public static string MapChinesePathToEnglish(string chineseRelativePath)
    {
        string normalized = chineseRelativePath.Replace('\\', '/');
        string[] segments = normalized.Split('/');

        for (int i = 0; i < segments.Length - 1; i++)
        {
            if (segments[i].Equals("simp_chinese", StringComparison.OrdinalIgnoreCase))
            {
                segments[i] = "english";
            }
        }

        string fileName = segments[^1];
        const string zhSuffix = "_l_simp_chinese.yml";
        if (fileName.EndsWith(zhSuffix, StringComparison.OrdinalIgnoreCase))
        {
            segments[^1] = string.Concat(fileName.AsSpan(0, fileName.Length - zhSuffix.Length), "_l_english.yml");
        }

        return string.Join('/', segments);
    }

    private static string MakeLookupKey(string targetRelPath, string entryKey)
        => $"{targetRelPath.Replace('\\', '/')}::{entryKey}";

    private static BatchItem CreateOrReuseItem(
        string id,
        string relativeTargetFile,
        string key,
        int? version,
        string sourceText,
        Dictionary<string, BatchItem> previousByKey)
    {
        if (previousByKey.TryGetValue(id, out BatchItem? prev)
            && prev.Status == BatchItemStatus.Translated
            && !string.IsNullOrEmpty(prev.TranslatedText)
            && string.Equals(prev.SourceText, sourceText, StringComparison.Ordinal))
        {
            return new BatchItem
            {
                Id = id,
                RelativeTargetFile = relativeTargetFile,
                Key = key,
                Version = version,
                SourceText = sourceText,
                TranslatedText = prev.TranslatedText,
                Status = BatchItemStatus.Translated,
                LintErrors = []
            };
        }

        return new BatchItem
        {
            Id = id,
            RelativeTargetFile = relativeTargetFile,
            Key = key,
            Version = version,
            SourceText = sourceText,
            Status = BatchItemStatus.Pending
        };
    }
}
