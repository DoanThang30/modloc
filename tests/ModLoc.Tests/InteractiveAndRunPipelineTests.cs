using System.IO.Compression;
using ModLoc.Cli;
using ModLoc.Core.Abstractions;
using ModLoc.Core.Config;
using ModLoc.Core.Formats;
using ModLoc.Core.Models;

namespace ModLoc.Tests;

public sealed class InteractiveAndRunPipelineTests : IDisposable
{
    private readonly string _tempRoot;

    public InteractiveAndRunPipelineTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), $"modloc_run_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempRoot);
    }

    [Fact]
    public async Task RunCommand_FromDirectory_BuildsSubmodAndPassesLint()
    {
        string modDir = CreateSampleMod("DirMod");
        string outDir = Path.Combine(_tempRoot, "out_submods");
        string cfgPath = Path.Combine(_tempRoot, "cfg", "config.json");

        StringWriter stdout = new();
        StringWriter stderr = new();

        int exit = await CliRunner.RunAsync(
            ["run", modDir, "--mode", "submod", "--out", outDir, "--yes", "--config", cfgPath],
            stdout,
            stderr,
            providerOverride: new FakeTranslator());

        Assert.Equal(0, exit);
        string submodDir = Path.Combine(outDir, "DirMod_English_Translation");
        Assert.True(Directory.Exists(submodDir));
        Assert.True(File.Exists(Path.Combine(outDir, "DirMod_English_Translation.mod")));

        ParadoxYmlFormat format = new();
        LocalizationDocument doc = format.Parse(
            File.ReadAllBytes(Path.Combine(submodDir, "localisation", "english", "sample_l_english.yml")));
        Assert.True(doc.HasUtf8Bom);
        Assert.Equal("Welcome to Fontaine", doc.Entries.Single(e => e.Key == "hello").Value);
    }

    [Fact]
    public async Task RunCommand_FromZipArchive_BuildsSubmod()
    {
        string modDir = CreateSampleMod("ZipMod");
        string zipPath = Path.Combine(_tempRoot, "ZipMod.zip");
        ZipFile.CreateFromDirectory(modDir, zipPath, CompressionLevel.Fastest, includeBaseDirectory: true);

        string outDir = Path.Combine(_tempRoot, "out_zip_submods");
        string cfgPath = Path.Combine(_tempRoot, "cfg_zip", "config.json");

        StringWriter stdout = new();
        StringWriter stderr = new();

        int exit = await CliRunner.RunAsync(
            ["run", zipPath, "--mode", "submod", "--out", outDir, "--yes", "--config", cfgPath],
            stdout,
            stderr,
            providerOverride: new FakeTranslator());

        Assert.Equal(0, exit);
        Assert.True(Directory.Exists(Path.Combine(outDir, "ZipMod_English_Translation")));
        Assert.True(File.Exists(Path.Combine(outDir, "ZipMod_English_Translation.mod")));
    }

    [Fact]
    public async Task RunCommand_FromDotModFile_InPlaceWithBackup()
    {
        string hoi4Root = Path.Combine(_tempRoot, "HOI4");
        string modParent = Path.Combine(hoi4Root, "mod");
        Directory.CreateDirectory(modParent);
        string modDir = CreateSampleMod("DotMod", modParent);

        string dotModFile = Path.Combine(modParent, "DotMod.mod");
        File.WriteAllText(dotModFile, "name=\"DotMod\"\npath=\"mod/DotMod\"\n");

        string workDir = Path.Combine(_tempRoot, "dotmod_work");
        string cfgPath = Path.Combine(_tempRoot, "cfg_dotmod", "config.json");

        StringWriter stdout = new();
        StringWriter stderr = new();

        int exit = await CliRunner.RunAsync(
            ["run", dotModFile, "--mode", "in-place", "--work", workDir, "--yes", "--config", cfgPath],
            stdout,
            stderr,
            providerOverride: new FakeTranslator());

        Assert.Equal(0, exit);
        Assert.True(Directory.Exists(Path.Combine(workDir, "backups")));

        ParadoxYmlFormat format = new();
        LocalizationDocument updated = format.Parse(
            File.ReadAllBytes(Path.Combine(modDir, "localisation", "english", "sample_l_english.yml")));
        Assert.Equal("Welcome to Fontaine", updated.Entries.Single(e => e.Key == "hello").Value);
    }

    [Fact]
    public async Task BarePathDragAndDrop_RoutesToRunPipeline()
    {
        string modDir = CreateSampleMod("DropMod");
        string outDir = Path.Combine(_tempRoot, "out_drop");
        string cfgPath = Path.Combine(_tempRoot, "cfg_drop", "config.json");

        StringWriter stdout = new();
        StringWriter stderr = new();

        int exit = await CliRunner.RunAsync(
            [modDir, "--mode", "submod", "--out", outDir, "--yes", "--config", cfgPath],
            stdout,
            stderr,
            providerOverride: new FakeTranslator());

        Assert.Equal(0, exit);
        Assert.True(Directory.Exists(Path.Combine(outDir, "DropMod_English_Translation")));
    }

    [Fact]
    public async Task InteractiveWizard_FirstRunSetupAndFullTranslation_PersistsConfigAndBuildsSubmod()
    {
        string modDir = CreateSampleMod("WizardMod");
        string outDir = Path.Combine(_tempRoot, "out_wizard");
        string cfgPath = Path.Combine(_tempRoot, "cfg_wizard", "config.json");

        StringWriter stdout = new();
        StringWriter stderr = new();

        // First test setup directly (persists config)
        int setupExit = await CliRunner.RunAsync(
            ["setup", "--config", cfgPath],
            stdout,
            stderr,
            stdin: new StringReader("4\n\n\n\n1\n"));
        Assert.Equal(0, setupExit);

        ConfigStore store = new(cfgPath);
        ModLocConfig? saved = store.Load();
        Assert.NotNull(saved);
        Assert.Equal("ollama", saved!.ProviderPreset);
        Assert.Equal("http://localhost:11434/v1", saved.BaseUrl);
        Assert.Equal(OutputMode.Submod, saved.DefaultOutputMode);

        // Now run interactive wizard using saved config (providerOverride skips provider prompt)
        string runInput = string.Join(Environment.NewLine,
        [
            modDir,     // mod path
            "1",        // Submod
            outDir,     // output dir
            "",         // skip glossary
            "y"         // confirm translate
        ]) + Environment.NewLine;

        stdout = new();
        stderr = new();
        int runExit = await CliRunner.RunAsync(
            ["run", "--config", cfgPath],
            stdout,
            stderr,
            providerOverride: new FakeTranslator(),
            stdin: new StringReader(runInput));

        Assert.Equal(0, runExit);
        Assert.Contains("=== Scan Report ===", stdout.ToString());
        Assert.Contains("=== Done ===", stdout.ToString());
        Assert.True(Directory.Exists(Path.Combine(outDir, "WizardMod_English_Translation")));
    }

    private string CreateSampleMod(string name, string? parentDir = null)
    {
        string modDir = Path.Combine(parentDir ?? _tempRoot, name);
        Directory.CreateDirectory(Path.Combine(modDir, "localisation", "english"));
        File.WriteAllText(Path.Combine(modDir, "descriptor.mod"), $"""
            version="1.0"
            name="{name}"
            supported_version="1.15.*"
            """);

        ParadoxYmlFormat format = new();
        File.WriteAllBytes(
            Path.Combine(modDir, "localisation", "english", "sample_l_english.yml"),
            format.Serialize(new LocalizationDocument(
                "l_english",
                [
                    new LocalizationEntry("keep", 0, "Keep Me"),
                    new LocalizationEntry("hello", 0, "欢迎来到枫丹")
                ],
                HasUtf8Bom: true)));

        return modDir;
    }

    private sealed class FakeTranslator : ITranslationProvider
    {
        public string ProviderName => "fake-translator";

        public Task<IReadOnlyDictionary<string, string>> TranslateBatchAsync(
            IReadOnlyList<TranslationPromptItem> items,
            IReadOnlyDictionary<string, string> matchedGlossary,
            CancellationToken cancellationToken = default)
        {
            Dictionary<string, string> result = new(StringComparer.Ordinal);
            foreach (TranslationPromptItem item in items)
            {
                result[item.Id] = "Welcome to Fontaine";
            }

            return Task.FromResult<IReadOnlyDictionary<string, string>>(result);
        }
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempRoot))
        {
            Directory.Delete(_tempRoot, recursive: true);
        }
    }
}
