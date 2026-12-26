using ModLoc.Core.Config;
using ModLoc.Core.Formats;
using ModLoc.Core.Models;
using ModLoc.Core.Packaging;
using ModLoc.Core.Pipeline;

namespace ModLoc.Tests;

public sealed class ConfigAndInPlaceTests : IDisposable
{
    private readonly string _tempRoot;

    public ConfigAndInPlaceTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), $"modloc_cfg_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempRoot);
    }

    [Fact]
    public void ConfigStore_RoundTripsConfig_MasksKeys_AndGeneratesDeterministicWorkDir()
    {
        string cfgPath = Path.Combine(_tempRoot, "cfg", "config.json");
        ConfigStore store = new(cfgPath);
        Assert.False(store.Exists());
        Assert.Null(store.Load());

        ModLocConfig original = new()
        {
            ProviderPreset = "deepseek",
            BaseUrl = "https://api.deepseek.com/v1",
            Model = "deepseek-chat",
            ApiKey = "sk-1234567890abcdef",
            DefaultOutputMode = OutputMode.InPlace,
            BatchSize = 25,
            MaxRetries = 3
        };

        store.Save(original);
        Assert.True(store.Exists());

        ModLocConfig? loaded = store.Load();
        Assert.NotNull(loaded);
        Assert.Equal("deepseek", loaded!.ProviderPreset);
        Assert.Equal("https://api.deepseek.com/v1", loaded.BaseUrl);
        Assert.Equal("deepseek-chat", loaded.Model);
        Assert.Equal("sk-1234567890abcdef", loaded.ApiKey);
        Assert.Equal(OutputMode.InPlace, loaded.DefaultOutputMode);
        Assert.Equal(25, loaded.BatchSize);
        Assert.Equal(3, loaded.MaxRetries);

        Assert.Equal("(none)", ConfigStore.MaskApiKey(null));
        Assert.Equal("****", ConfigStore.MaskApiKey("short"));
        Assert.Equal("sk-1...cdef", ConfigStore.MaskApiKey("sk-1234567890abcdef"));

        string w1 = ConfigStore.GetModWorkDirectory(@"C:\Mods\MyMod", "My Mod!", _tempRoot);
        string w2 = ConfigStore.GetModWorkDirectory(@"c:\mods\mymod", "My Mod!", _tempRoot);
        Assert.Equal(w1, w2);
    }

    [Fact]
    public void LocalizationMergeEngine_AppendsPassThroughKeysEvenWhenEnglishFileExists()
    {
        string modDir = Path.Combine(_tempRoot, "mod");
        string workDir = Path.Combine(_tempRoot, "work");
        ParadoxYmlFormat format = new();

        string enPath = Path.Combine(modDir, "localisation", "english", "shared_l_english.yml");
        string zhPath = Path.Combine(modDir, "localisation", "simp_chinese", "shared_l_simp_chinese.yml");
        Directory.CreateDirectory(Path.GetDirectoryName(enPath)!);
        Directory.CreateDirectory(Path.GetDirectoryName(zhPath)!);

        File.WriteAllBytes(enPath, format.Serialize(new LocalizationDocument(
            "l_english",
            [new LocalizationEntry("existing_key", 0, "Already English")],
            HasUtf8Bom: true)));

        File.WriteAllBytes(zhPath, format.Serialize(new LocalizationDocument(
            "l_simp_chinese",
            [
                new LocalizationEntry("existing_key", 0, "已有英文"),
                new LocalizationEntry("token_only_missing", 0, "[Root.GetName]")
            ],
            HasUtf8Bom: true)));

        new ModScanner().Scan(modDir, workDir);

        LocalizationMergeEngine mergeEngine = new();
        IReadOnlyList<MergedLocalizationFile> merged = mergeEngine.BuildMergedDocuments(modDir, workDir);

        MergedLocalizationFile file = Assert.Single(merged);
        Assert.Equal("localisation/english/shared_l_english.yml", file.RelativePath);
        Assert.Contains(file.Document.Entries, e => e.Key == "existing_key" && e.Value == "Already English");
        Assert.Contains(file.Document.Entries, e => e.Key == "token_only_missing" && e.Value == "[Root.GetName]");
    }

    [Fact]
    public void InPlaceModApplier_CreatesBackupWritesBomCrlf_AndSupportsApplyToCopy()
    {
        string modDir = Path.Combine(_tempRoot, "orig_mod");
        string workDir = Path.Combine(_tempRoot, "work");
        ParadoxYmlFormat format = new();

        string enPath = Path.Combine(modDir, "localisation", "english", "core_l_english.yml");
        Directory.CreateDirectory(Path.GetDirectoryName(enPath)!);
        File.WriteAllBytes(enPath, format.Serialize(new LocalizationDocument(
            "l_english",
            [new LocalizationEntry("title", 0, "测试标题")],
            HasUtf8Bom: true)));

        new ModScanner().Scan(modDir, workDir);
        BatchStore store = new(workDir);
        IReadOnlyList<BatchFile> batches = store.LoadAllBatches();
        batches[0].Items[0].TranslatedText = "Test Title";
        batches[0].Items[0].Status = BatchItemStatus.Translated;
        store.SaveBatch(batches[0]);

        InPlaceModApplier applier = new();

        // Apply to copy first (leaves orig_mod untouched)
        string copyDir = Path.Combine(_tempRoot, "copied_mod");
        InPlaceApplyResult copyResult = applier.ApplyToCopy(modDir, workDir, copyDir);
        Assert.True(copyResult.WroteCopyInsteadOfInPlace);
        Assert.Null(copyResult.BackupDirectory);
        Assert.Equal(1, copyResult.FilesWritten);
        Assert.Equal(1, copyResult.EntriesApplied);

        LocalizationDocument copiedDoc = format.Parse(
            File.ReadAllBytes(Path.Combine(copyDir, "localisation", "english", "core_l_english.yml")));
        Assert.True(copiedDoc.HasUtf8Bom);
        Assert.Equal("Test Title", copiedDoc.Entries.Single().Value);

        // Now apply in-place to orig_mod with backup
        InPlaceApplyResult inPlaceResult = applier.Apply(modDir, workDir, createBackup: true);
        Assert.False(inPlaceResult.WroteCopyInsteadOfInPlace);
        Assert.NotNull(inPlaceResult.BackupDirectory);
        Assert.Equal(1, inPlaceResult.FilesBackedUp);
        Assert.True(File.Exists(Path.Combine(inPlaceResult.BackupDirectory!, "backup_manifest.json")));

        LocalizationDocument backupDoc = format.Parse(
            File.ReadAllBytes(Path.Combine(inPlaceResult.BackupDirectory!, "localisation", "english", "core_l_english.yml")));
        Assert.Equal("测试标题", backupDoc.Entries.Single().Value);

        LocalizationDocument updatedDoc = format.Parse(File.ReadAllBytes(enPath));
        Assert.True(updatedDoc.HasUtf8Bom);
        Assert.Equal("Test Title", updatedDoc.Entries.Single().Value);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempRoot))
        {
            Directory.Delete(_tempRoot, recursive: true);
        }
    }
}
