using ModLoc.Core.Formats;
using ModLoc.Core.Glossary;
using ModLoc.Core.Models;
using ModLoc.Core.Pipeline;

namespace ModLoc.Tests;

public sealed class ModScannerAndBatchTests : IDisposable
{
    private readonly string _tempRoot;

    public ModScannerAndBatchTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), $"modloc_scan_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempRoot);
    }

    [Fact]
    public void Scan_HandlesContaminatedEnglishAndChineseOnlyFiles_AndPreservesCheckpoints()
    {
        string modDir = Path.Combine(_tempRoot, "mod");
        string workDir = Path.Combine(_tempRoot, "work");
        ParadoxYmlFormat format = new();

        string enPath = Path.Combine(modDir, "localisation", "english", "core_l_english.yml");
        string zhPath = Path.Combine(modDir, "localisation", "simp_chinese", "events_l_simp_chinese.yml");
        Directory.CreateDirectory(Path.GetDirectoryName(enPath)!);
        Directory.CreateDirectory(Path.GetDirectoryName(zhPath)!);

        File.WriteAllBytes(enPath, format.Serialize(new LocalizationDocument(
            "l_english",
            [
                new LocalizationEntry("already_ok", 0, "Already English"),
                new LocalizationEntry("needs_fix", 0, "枫丹法院")
            ],
            HasUtf8Bom: true)));

        File.WriteAllBytes(zhPath, format.Serialize(new LocalizationDocument(
            "l_simp_chinese",
            [
                new LocalizationEntry("pure_token", 0, "$NAME$"),
                new LocalizationEntry("evt_title", 0, "新的危机")
            ],
            HasUtf8Bom: true)));

        ModScanner scanner = new();
        ScanManifest manifest = scanner.Scan(modDir, workDir, batchSize: 1);

        Assert.Equal(1, manifest.TotalEnglishFiles);
        Assert.Equal(1, manifest.TotalChineseFiles);
        Assert.Equal(2, manifest.TotalQueuedItems);
        Assert.Equal(2, manifest.TotalBatches);
        Assert.True(manifest.PassThroughByTargetFile.ContainsKey("localisation/english/events_l_english.yml"));
        Assert.Single(manifest.PassThroughByTargetFile["localisation/english/events_l_english.yml"]);

        // Simulate completing one item and re-scanning -> checkpoint must remain Translated
        BatchStore store = new(workDir);
        IReadOnlyList<BatchFile> batches = store.LoadAllBatches();
        batches[0].Items[0].TranslatedText = "Court of Fontaine";
        batches[0].Items[0].Status = BatchItemStatus.Translated;
        store.SaveBatch(batches[0]);

        scanner.Scan(modDir, workDir, batchSize: 2);
        BatchItem preserved = store.LoadAllBatches()
            .SelectMany(b => b.Items)
            .Single(i => i.Key == "needs_fix");

        Assert.Equal(BatchItemStatus.Translated, preserved.Status);
        Assert.Equal("Court of Fontaine", preserved.TranslatedText);
    }

    [Fact]
    public void Scan_SkipsUnrelatedLanguagesAndPopulatesManifestCounters()
    {
        string modDir = Path.Combine(_tempRoot, "lang_mod");
        string workDir = Path.Combine(_tempRoot, "lang_work");
        ParadoxYmlFormat format = new();

        string enPath = Path.Combine(modDir, "localisation", "english", "core_l_english.yml");
        string ruPath = Path.Combine(modDir, "localisation", "russian", "core_l_russian.yml");
        Directory.CreateDirectory(Path.GetDirectoryName(enPath)!);
        Directory.CreateDirectory(Path.GetDirectoryName(ruPath)!);

        File.WriteAllBytes(enPath, format.Serialize(new LocalizationDocument(
            "l_english",
            [
                new LocalizationEntry("a", 0, "中文一"),
                new LocalizationEntry("b", 0, "中文二")
            ],
            HasUtf8Bom: true)));
        File.WriteAllBytes(ruPath, [0xFF, 0xFE, 0x00, 0x01]);

        ModScanner scanner = new();
        ScanManifest first = scanner.Scan(modDir, workDir, batchSize: 1);
        Assert.Equal(1, first.TotalEnglishFiles);
        Assert.Equal(0, first.TotalChineseFiles);
        Assert.Equal(2, first.TotalQueuedItems);
        Assert.Equal(0, first.AlreadyTranslatedItems);
        Assert.Equal(2, first.PendingBatches);

        BatchStore store = new(workDir);
        IReadOnlyList<BatchFile> batches = store.LoadAllBatches();
        batches[0].Items[0].TranslatedText = "One";
        batches[0].Items[0].Status = BatchItemStatus.Translated;
        store.SaveBatch(batches[0]);

        ScanManifest second = scanner.Scan(modDir, workDir, batchSize: 1);
        Assert.Equal(1, second.AlreadyTranslatedItems);
        Assert.Equal(1, second.PendingBatches);
    }

    [Fact]
    public void GlossaryMatcher_LoadsCsvAndFiltersToActiveBatchTerms()
    {
        string csvPath = Path.Combine(_tempRoot, "glossary.csv");
        File.WriteAllText(csvPath, """
            source,target
            # Comment
            枫丹,Fontaine
            稻妻,Inazuma
            水神,Hydro Archon
            """);

        GlossaryMatcher matcher = GlossaryMatcher.LoadFromFile(csvPath);
        IReadOnlyDictionary<string, string> matched = matcher.MatchForTexts(["欢迎来到枫丹，拜见水神。"]);

        Assert.Equal(2, matched.Count);
        Assert.Equal("Fontaine", matched["枫丹"]);
        Assert.Equal("Hydro Archon", matched["水神"]);
        Assert.False(matched.ContainsKey("稻妻"));
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempRoot))
        {
            Directory.Delete(_tempRoot, recursive: true);
        }
    }
}
