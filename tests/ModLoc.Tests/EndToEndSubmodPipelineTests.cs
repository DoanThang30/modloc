using ModLoc.Cli;
using ModLoc.Core.Abstractions;
using ModLoc.Core.Formats;
using ModLoc.Core.Linting;
using ModLoc.Core.Models;

namespace ModLoc.Tests;

public sealed class EndToEndSubmodPipelineTests : IDisposable
{
    private readonly string _tempRoot;

    public EndToEndSubmodPipelineTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), $"modloc_e2e_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempRoot);
    }

    [Fact]
    public async Task CliPipeline_ScansTranslatesWithRetryBuildsValidSubmodAndPassesLint()
    {
        string modDir = Path.Combine(_tempRoot, "orig_mod");
        string workDir = Path.Combine(_tempRoot, "work");
        string outDir = Path.Combine(_tempRoot, "out_mods");
        string glossaryPath = Path.Combine(_tempRoot, "glossary.json");

        Directory.CreateDirectory(Path.Combine(modDir, "localisation", "english"));
        Directory.CreateDirectory(Path.Combine(modDir, "localisation", "simp_chinese"));

        File.WriteAllText(Path.Combine(modDir, "descriptor.mod"), """
            version="1.0"
            name="Fontaine Demo Mod"
            supported_version="1.15.*"
            """);

        File.WriteAllText(glossaryPath, """{"枫丹":"Fontaine"}""");

        ParadoxYmlFormat format = new();
        File.WriteAllBytes(
            Path.Combine(modDir, "localisation", "english", "fontaine_l_english.yml"),
            format.Serialize(new LocalizationDocument(
                "l_english",
                [
                    new LocalizationEntry("keep_me", 0, "Existing English"),
                    new LocalizationEntry("greet", 0, "$COUNTRY|Y$ 欢迎来到枫丹 §G+5%§!")
                ],
                HasUtf8Bom: true)));

        File.WriteAllBytes(
            Path.Combine(modDir, "localisation", "simp_chinese", "events_l_simp_chinese.yml"),
            format.Serialize(new LocalizationDocument(
                "l_simp_chinese",
                [
                    new LocalizationEntry("token_only", 0, "[Root.GetName]"),
                    new LocalizationEntry("ev1_title", 0, "枫丹庆典")
                ],
                HasUtf8Bom: true)));

        FakeRetryProvider fakeProvider = new();

        StringWriter stdout = new();
        StringWriter stderr = new();

        // 1. Scan
        int scanExit = await CliRunner.RunAsync(
            ["scan", "--mod", modDir, "--work", workDir, "--batch-size", "10"],
            stdout,
            stderr);
        Assert.Equal(0, scanExit);

        // 2. Translate (attempt 1 intentionally drops $COUNTRY|Y$ and §!, attempt 2 fixes it!)
        int translateExit = await CliRunner.RunAsync(
            ["translate", "--work", workDir, "--glossary", glossaryPath, "--max-retries", "2"],
            stdout,
            stderr,
            providerOverride: fakeProvider);
        Assert.Equal(0, translateExit);
        Assert.Equal(2, fakeProvider.CallCount);

        // 3. Build submod
        int buildExit = await CliRunner.RunAsync(
            ["build-submod", "--mod", modDir, "--work", workDir, "--out", outDir],
            stdout,
            stderr);
        Assert.Equal(0, buildExit);

        string submodDir = Path.Combine(outDir, "Fontaine_Demo_Mod_English_Translation");
        string outerModFile = Path.Combine(outDir, "Fontaine_Demo_Mod_English_Translation.mod");
        Assert.True(Directory.Exists(submodDir));
        Assert.True(File.Exists(outerModFile));

        string outerModContent = File.ReadAllText(outerModFile);
        Assert.Contains("dependencies={", outerModContent);
        Assert.Contains("\"Fontaine Demo Mod\"", outerModContent);
        Assert.Contains("path=\"mod/Fontaine_Demo_Mod_English_Translation\"", outerModContent);

        // 4. Lint generated submod localisation folder
        int lintExit = await CliRunner.RunAsync(
            ["lint", "--target", Path.Combine(submodDir, "localisation"), "--check-cjk"],
            stdout,
            stderr);
        Assert.Equal(0, lintExit);

        byte[] generatedBytes = File.ReadAllBytes(
            Path.Combine(submodDir, "localisation", "english", "fontaine_l_english.yml"));
        LocalizationDocument generatedDoc = format.Parse(generatedBytes);
        Assert.True(generatedDoc.HasUtf8Bom);
        Assert.Equal("Existing English", generatedDoc.Entries.Single(e => e.Key == "keep_me").Value);
        Assert.Equal("$COUNTRY|Y$ Welcome to Fontaine §G+5%§!", generatedDoc.Entries.Single(e => e.Key == "greet").Value);
        Assert.Empty(TokenLinter.LintDocument(generatedDoc, requireUtf8Bom: true, checkUntranslatedCjk: true));
    }

    private sealed class FakeRetryProvider : ITranslationProvider
    {
        public string ProviderName => "fake-retry";
        public int CallCount { get; private set; }

        public Task<IReadOnlyDictionary<string, string>> TranslateBatchAsync(
            IReadOnlyList<TranslationPromptItem> items,
            IReadOnlyDictionary<string, string> matchedGlossary,
            CancellationToken cancellationToken = default)
        {
            CallCount++;
            Assert.Equal("Fontaine", matchedGlossary["枫丹"]);

            Dictionary<string, string> results = new(StringComparer.Ordinal);
            foreach (TranslationPromptItem item in items)
            {
                if (item.Key == "greet")
                {
                    if (CallCount == 1)
                    {
                        // Intentionally broken on first attempt (missing $COUNTRY|Y$ and §!)
                        results[item.Id] = "Welcome to Fontaine §G+5%";
                    }
                    else
                    {
                        Assert.NotNull(item.RetryFeedback);
                        Assert.NotEmpty(item.RetryFeedback!);
                        results[item.Id] = "$COUNTRY|Y$ Welcome to Fontaine §G+5%§!";
                    }
                }
                else if (item.Key == "ev1_title")
                {
                    results[item.Id] = "Fontaine Festival";
                }
            }

            return Task.FromResult<IReadOnlyDictionary<string, string>>(results);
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
