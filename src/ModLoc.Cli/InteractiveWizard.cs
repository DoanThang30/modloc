using ModLoc.Core.Abstractions;
using ModLoc.Core.Config;
using ModLoc.Core.Formats;
using ModLoc.Core.Glossary;
using ModLoc.Core.Linting;
using ModLoc.Core.Models;
using ModLoc.Core.Packaging;
using ModLoc.Core.Pipeline;
using ModLoc.Core.Providers;

namespace ModLoc.Cli;

internal sealed class InteractiveWizard(
    TextReader stdin,
    TextWriter stdout,
    TextWriter stderr,
    ITranslationProvider? providerOverride = null,
    CancellationToken cancellationToken = default)
{
    public async Task<ModLocConfig> RunSetupAsync(ConfigStore configStore)
    {
        ModLocConfig existing = configStore.Load() ?? new ModLocConfig();

        await stdout.WriteLineAsync();
        await stdout.WriteLineAsync("=== ModLoc Translation Provider Setup ===");
        await stdout.WriteLineAsync("Choose your translation provider:");

        for (int i = 0; i < ProviderPresets.All.Count; i++)
        {
            ProviderPreset p = ProviderPresets.All[i];
            await stdout.WriteLineAsync($"  {i + 1}. {p.DisplayName} - {p.Description}");
        }

        int defaultChoice = 1;
        for (int i = 0; i < ProviderPresets.All.Count; i++)
        {
            if (ProviderPresets.All[i].Id.Equals(existing.ProviderPreset, StringComparison.OrdinalIgnoreCase))
            {
                defaultChoice = i + 1;
                break;
            }
        }

        ProviderPreset selected = ProviderPresets.All[defaultChoice - 1];
        while (true)
        {
            string? choiceRaw = await PromptAsync($"Select provider [1-{ProviderPresets.All.Count}] (default {defaultChoice}): ");
            if (string.IsNullOrWhiteSpace(choiceRaw))
            {
                break;
            }

            if (int.TryParse(choiceRaw.Trim(), out int idx) && idx >= 1 && idx <= ProviderPresets.All.Count)
            {
                selected = ProviderPresets.All[idx - 1];
                break;
            }

            ProviderPreset? byId = ProviderPresets.FindById(choiceRaw);
            if (byId is not null)
            {
                selected = byId;
                break;
            }

            await stdout.WriteLineAsync($"Please enter a number between 1 and {ProviderPresets.All.Count}.");
        }

        string defaultBaseUrl = !string.IsNullOrWhiteSpace(selected.DefaultBaseUrl)
            ? selected.DefaultBaseUrl
            : existing.BaseUrl;

        string baseUrl;
        while (true)
        {
            string label = string.IsNullOrWhiteSpace(defaultBaseUrl)
                ? "API Base URL (required): "
                : $"API Base URL (default: {defaultBaseUrl}): ";
            string? rawUrl = await PromptAsync(label);
            baseUrl = string.IsNullOrWhiteSpace(rawUrl) ? defaultBaseUrl : rawUrl.Trim();
            if (!string.IsNullOrWhiteSpace(baseUrl))
            {
                break;
            }

            await stdout.WriteLineAsync("Base URL is required for a custom provider.");
        }

        string defaultModel = !string.IsNullOrWhiteSpace(selected.DefaultModel)
            ? selected.DefaultModel
            : existing.Model;

        string model;
        while (true)
        {
            string label = string.IsNullOrWhiteSpace(defaultModel)
                ? "Model name (required): "
                : $"Model name (default: {defaultModel}): ";
            string? rawModel = await PromptAsync(label);
            model = string.IsNullOrWhiteSpace(rawModel) ? defaultModel : rawModel.Trim();
            if (!string.IsNullOrWhiteSpace(model))
            {
                break;
            }

            await stdout.WriteLineAsync("Model name is required.");
        }

        string? apiKey = null;
        bool keepingExistingKey = selected.Id.Equals(existing.ProviderPreset, StringComparison.OrdinalIgnoreCase)
            && !string.IsNullOrWhiteSpace(existing.ApiKey);

        if (selected.Id.Equals("ollama", StringComparison.OrdinalIgnoreCase))
        {
            string? rawKey = await PromptAsync("API Key (optional for Ollama, press Enter to skip): ");
            apiKey = string.IsNullOrWhiteSpace(rawKey) ? null : rawKey.Trim();
        }
        else
        {
            string prompt = keepingExistingKey
                ? $"API Key (press Enter to keep {ConfigStore.MaskApiKey(existing.ApiKey)}): "
                : selected.RequiresApiKey
                    ? "API Key: "
                    : "API Key (optional, press Enter to skip): ";

            string? rawKey = await PromptAsync(prompt);
            if (!string.IsNullOrWhiteSpace(rawKey))
            {
                apiKey = rawKey.Trim();
            }
            else if (keepingExistingKey)
            {
                apiKey = existing.ApiKey;
            }
        }

        await stdout.WriteLineAsync();
        await stdout.WriteLineAsync("Default output mode:");
        await stdout.WriteLineAsync("  1. Standalone HOI4 Submod (Recommended - safe, survives Workshop updates)");
        await stdout.WriteLineAsync("  2. In-Place Translation (modifies the mod folder directly with automatic backup)");
        int defaultModeChoice = existing.DefaultOutputMode == OutputMode.InPlace ? 2 : 1;
        string? modeRaw = await PromptAsync($"Select default output mode [1-2] (default {defaultModeChoice}): ");
        OutputMode outputMode = modeRaw?.Trim() switch
        {
            "2" => OutputMode.InPlace,
            "1" => OutputMode.Submod,
            _ => existing.DefaultOutputMode
        };

        ModLocConfig updated = new()
        {
            ProviderPreset = selected.Id,
            BaseUrl = baseUrl,
            Model = model,
            ApiKey = apiKey,
            DefaultOutputMode = outputMode,
            DefaultHoi4ModDir = existing.DefaultHoi4ModDir,
            BatchSize = existing.BatchSize > 0 ? existing.BatchSize : 40,
            MaxRetries = existing.MaxRetries >= 0 ? existing.MaxRetries : 2
        };

        configStore.Save(updated);

        await stdout.WriteLineAsync();
        await stdout.WriteLineAsync("Configuration saved:");
        await stdout.WriteLineAsync($"  Provider:    {selected.DisplayName} ({updated.Model})");
        await stdout.WriteLineAsync($"  Base URL:    {updated.BaseUrl}");
        await stdout.WriteLineAsync($"  API Key:     {ConfigStore.MaskApiKey(updated.ApiKey)}");
        await stdout.WriteLineAsync($"  Output Mode: {updated.DefaultOutputMode}");
        await stdout.WriteLineAsync($"  Config File: {configStore.ConfigPath}");
        await stdout.WriteLineAsync();

        return updated;
    }

    public async Task<int> RunPipelineAsync(
        ParsedOptions opts,
        string? prefilledInput,
        bool interactive,
        ConfigStore configStore)
    {
        bool assumeYes = opts.HasFlag("yes") || opts.HasFlag("y");
        bool scanOnly = opts.HasFlag("scan-only");
        bool noBackup = opts.HasFlag("no-backup");
        bool useInteractivePrompts = interactive && !assumeYes;

        await stdout.WriteLineAsync("=== ModLoc - HOI4 Mod Localization Translator ===");

        ModLocConfig? savedConfig = configStore.Load();
        bool hasCliProviderOverride = !string.IsNullOrWhiteSpace(opts.Get("base-url"))
            || !string.IsNullOrWhiteSpace(opts.Get("model"))
            || !string.IsNullOrWhiteSpace(opts.Get("api-key"));
        bool hasEnvProviderOverride = !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("MODLOC_BASE_URL"))
            || !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("MODLOC_MODEL"))
            || !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("MODLOC_API_KEY"))
            || !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("OPENAI_API_KEY"));

        // Step A: Provider config (only required when not --scan-only)
        if (!scanOnly && providerOverride is null)
        {
            if (savedConfig is null && !hasCliProviderOverride && !hasEnvProviderOverride && useInteractivePrompts)
            {
                await stdout.WriteLineAsync("First-time setup: let's configure your translation provider.");
                savedConfig = await RunSetupAsync(configStore);
            }
            else if (savedConfig is not null && !hasCliProviderOverride && useInteractivePrompts)
            {
                ProviderPreset? preset = ProviderPresets.FindById(savedConfig.ProviderPreset);
                string presetLabel = preset?.DisplayName ?? savedConfig.ProviderPreset;
                await stdout.WriteLineAsync(
                    $"Using saved provider: {presetLabel} | model: {savedConfig.Model} | key: {ConfigStore.MaskApiKey(savedConfig.ApiKey)}");
                string? answer = await PromptAsync("Press Enter to use this provider, or type 's' to change settings: ");
                if (string.Equals(answer?.Trim(), "s", StringComparison.OrdinalIgnoreCase))
                {
                    savedConfig = await RunSetupAsync(configStore);
                }
            }
        }

        // Step B: Resolve mod input (folder, .zip, or .mod)
        string? rawInput = !string.IsNullOrWhiteSpace(prefilledInput)
            ? prefilledInput
            : opts.Get("input") ?? opts.Get("mod");

        ModInputResolution? resolved = null;
        try
        {
            while (resolved is null)
            {
                if (string.IsNullOrWhiteSpace(rawInput))
                {
                    if (!useInteractivePrompts)
                    {
                        await stderr.WriteLineAsync("Error: Mod path is required. Pass a folder, .zip archive, or .mod file.");
                        return 1;
                    }

                    rawInput = await PromptAsync(
                        "Enter or drag-and-drop your HOI4 mod folder, .zip archive, or .mod file (or 'q' to quit): ");
                    if (rawInput is null || string.Equals(rawInput.Trim(), "q", StringComparison.OrdinalIgnoreCase))
                    {
                        await stdout.WriteLineAsync("Cancelled.");
                        return 0;
                    }
                }

                try
                {
                    resolved = ModInputResolver.Resolve(rawInput);
                }
                catch (Exception ex) when (useInteractivePrompts)
                {
                    await stderr.WriteLineAsync($"Could not open input: {ex.Message}");
                    rawInput = null;
                }
            }

            // Step C: Scan first
            int batchSize = int.TryParse(opts.Get("batch-size"), out int parsedBatch) && parsedBatch > 0
                ? parsedBatch
                : (savedConfig?.BatchSize > 0 ? savedConfig.BatchSize : 40);
            int maxRetries = int.TryParse(opts.Get("max-retries"), out int parsedRetries) && parsedRetries >= 0
                ? parsedRetries
                : (savedConfig?.MaxRetries >= 0 ? savedConfig.MaxRetries : 2);

            string displayLabel = !string.IsNullOrWhiteSpace(resolved.ModDisplayNameOverride)
                ? resolved.ModDisplayNameOverride
                : new DirectoryInfo(resolved.ResolvedModRoot).Name;

            string workDir = opts.Get("work") is { Length: > 0 } explicitWork
                ? Path.GetFullPath(explicitWork)
                : ConfigStore.GetModWorkDirectory(resolved.OriginalInputPath, displayLabel, configStore.DataDirectory);

            await stdout.WriteLineAsync();
            await stdout.WriteLineAsync("Scanning mod localization files...");

            ModScanner scanner = new();
            ScanManifest manifest = scanner.Scan(resolved.ResolvedModRoot, workDir, batchSize);

            BatchStore store = new(workDir);
            IReadOnlyList<BatchFile> batches = store.LoadAllBatches();
            int alreadyTranslated = batches.SelectMany(b => b.Items).Count(i => i.Status == BatchItemStatus.Translated);
            int pendingItems = batches.SelectMany(b => b.Items).Count(i => i.Status != BatchItemStatus.Translated);
            int pendingBatches = batches.Count(b => b.Items.Any(i => i.Status != BatchItemStatus.Translated));
            int passThroughCount = manifest.PassThroughByTargetFile.Values.Sum(list => list.Count);

            await stdout.WriteLineAsync();
            await stdout.WriteLineAsync("=== Scan Report ===");
            await stdout.WriteLineAsync($"  Input Type:         {resolved.InputKind}");
            await stdout.WriteLineAsync($"  Resolved Mod Path:  {resolved.ResolvedModRoot}");
            await stdout.WriteLineAsync($"  English .yml files: {manifest.TotalEnglishFiles}");
            await stdout.WriteLineAsync($"  Chinese .yml files: {manifest.TotalChineseFiles}");
            await stdout.WriteLineAsync($"  Total CJK items:    {manifest.TotalQueuedItems}");
            await stdout.WriteLineAsync($"  Already translated: {alreadyTranslated}");
            await stdout.WriteLineAsync($"  Remaining items:    {pendingItems} ({pendingBatches} pending batch(es) / {manifest.TotalBatches} total)");
            await stdout.WriteLineAsync($"  Pass-through keys:  {passThroughCount}");
            await stdout.WriteLineAsync($"  Checkpoint dir:     {workDir}");

            if (scanOnly)
            {
                await stdout.WriteLineAsync("Scan-only mode finished.");
                return 0;
            }

            if (manifest.TotalEnglishFiles == 0 && manifest.TotalChineseFiles == 0)
            {
                await stderr.WriteLineAsync(
                    "Warning: No HOI4 '_l_english.yml' or '_l_simp_chinese.yml' localization files were found in this input.");
                return 1;
            }

            if (pendingItems == 0 && alreadyTranslated == 0 && passThroughCount == 0)
            {
                await stdout.WriteLineAsync();
                await stdout.WriteLineAsync("No untranslated CJK text found in this mod. Nothing to translate!");
                return 0;
            }

            // Step D: Output mode & destination
            OutputMode outputMode = await ResolveOutputModeAsync(opts, savedConfig, useInteractivePrompts);
            string? explicitOut = opts.Get("out");
            string? submodName = opts.Get("name");
            string outDir = string.Empty;

            if (outputMode == OutputMode.Submod)
            {
                string defaultSubmodOut = !string.IsNullOrWhiteSpace(savedConfig?.DefaultHoi4ModDir)
                    ? savedConfig.DefaultHoi4ModDir
                    : (Hoi4PathDetector.DetectExistingModDirectory() ?? Hoi4PathDetector.GetDefaultModDirectory());

                if (!string.IsNullOrWhiteSpace(explicitOut))
                {
                    outDir = Path.GetFullPath(explicitOut);
                }
                else if (useInteractivePrompts)
                {
                    string? rawOut = await PromptAsync($"Submod output directory (default: {defaultSubmodOut}): ");
                    string chosen = string.IsNullOrWhiteSpace(rawOut)
                        ? defaultSubmodOut
                        : ModInputResolver.NormalizeUserInputPath(rawOut);
                    outDir = Path.GetFullPath(chosen);
                }
                else
                {
                    outDir = Path.GetFullPath(defaultSubmodOut);
                }
            }
            else if (!resolved.CanApplyInPlace)
            {
                string zipDir = Path.GetDirectoryName(resolved.OriginalInputPath) ?? Directory.GetCurrentDirectory();
                string zipStem = Path.GetFileNameWithoutExtension(resolved.OriginalInputPath);
                string defaultCopyDir = Path.Combine(zipDir, $"{zipStem}_translated");

                if (!string.IsNullOrWhiteSpace(explicitOut))
                {
                    outDir = Path.GetFullPath(explicitOut);
                }
                else if (useInteractivePrompts)
                {
                    await stdout.WriteLineAsync(
                        "Note: Input is a .zip archive, so ModLoc will write a translated mod folder copy instead of modifying the zip.");
                    string? rawCopyOut = await PromptAsync($"Translated mod folder path (default: {defaultCopyDir}): ");
                    string chosen = string.IsNullOrWhiteSpace(rawCopyOut)
                        ? defaultCopyDir
                        : ModInputResolver.NormalizeUserInputPath(rawCopyOut);
                    outDir = Path.GetFullPath(chosen);
                }
                else
                {
                    outDir = Path.GetFullPath(defaultCopyDir);
                }
            }
            else if (!noBackup)
            {
                await stdout.WriteLineAsync("In-place mode: original files will be backed up automatically before editing.");
            }

            // Step E: Optional glossary
            string? glossaryPath = opts.Get("glossary");
            if (string.IsNullOrWhiteSpace(glossaryPath) && useInteractivePrompts)
            {
                string? rawGlossary = await PromptAsync("Optional glossary file (.csv/.tsv/.json, press Enter to skip): ");
                if (!string.IsNullOrWhiteSpace(rawGlossary))
                {
                    glossaryPath = ModInputResolver.NormalizeUserInputPath(rawGlossary);
                }
            }

            GlossaryMatcher? glossary = !string.IsNullOrWhiteSpace(glossaryPath)
                ? GlossaryMatcher.LoadFromFile(glossaryPath)
                : null;

            // Step F: Confirm & translate
            bool hasUnresolvedFailures = false;
            if (pendingItems > 0)
            {
                if (useInteractivePrompts)
                {
                    bool proceed = await PromptYesNoAsync(
                        $"Start translating {pendingItems} item(s) across {pendingBatches} batch(es)? [Y/n]: ",
                        defaultYes: true);
                    if (!proceed)
                    {
                        await stdout.WriteLineAsync($"Scan saved to {workDir}. Run ModLoc again anytime to continue.");
                        return 0;
                    }
                }

                ITranslationProvider provider;
                HttpClient? ownedClient = null;
                try
                {
                    if (providerOverride is not null)
                    {
                        provider = providerOverride;
                    }
                    else
                    {
                        string baseUrl = opts.Get("base-url")
                            ?? Environment.GetEnvironmentVariable("MODLOC_BASE_URL")
                            ?? savedConfig?.BaseUrl
                            ?? "https://api.openai.com/v1";
                        string model = opts.Get("model")
                            ?? Environment.GetEnvironmentVariable("MODLOC_MODEL")
                            ?? savedConfig?.Model
                            ?? "gpt-4o-mini";
                        string? apiKey = opts.Get("api-key")
                            ?? Environment.GetEnvironmentVariable("MODLOC_API_KEY")
                            ?? Environment.GetEnvironmentVariable("OPENAI_API_KEY")
                            ?? savedConfig?.ApiKey;

                        ownedClient = new HttpClient { Timeout = TimeSpan.FromMinutes(3) };
                        provider = new OpenAiCompatibleProvider(ownedClient, new OpenAiProviderOptions
                        {
                            BaseUrl = baseUrl,
                            Model = model,
                            ApiKey = apiKey
                        });
                    }

                    await stdout.WriteLineAsync();
                    TranslationRunner runner = new();
                    TranslationRunSummary summary = await runner.RunAsync(
                        workDir,
                        provider,
                        glossary,
                        maxRetries,
                        msg => stdout.WriteLine(msg),
                        cancellationToken);

                    await stdout.WriteLineAsync(
                        $"Translation summary: translated={summary.TranslatedCount}, skipped={summary.SkippedAlreadyTranslatedCount}, failedLint={summary.FailedLintCount}");

                    if (summary.FailedLintCount > 0)
                    {
                        hasUnresolvedFailures = true;
                        if (useInteractivePrompts)
                        {
                            int okCount = summary.TranslatedCount + summary.SkippedAlreadyTranslatedCount;
                            bool continueBuild = await PromptYesNoAsync(
                                $"Continue building output with the {okCount} translated item(s)? [y/N]: ",
                                defaultYes: false);
                            if (!continueBuild)
                            {
                                await stdout.WriteLineAsync($"Progress saved in {workDir}. Fix failed items or re-run to resume.");
                                return 1;
                            }
                        }
                        else
                        {
                            await stderr.WriteLineAsync(
                                $"Aborting output because {summary.FailedLintCount} item(s) still failed lint. Checkpoints saved in {workDir}.");
                            return 1;
                        }
                    }
                }
                finally
                {
                    ownedClient?.Dispose();
                }
            }
            else
            {
                await stdout.WriteLineAsync();
                await stdout.WriteLineAsync("All items are already translated! Proceeding to output...");
            }

            // Step G: Build output
            await stdout.WriteLineAsync();
            string lintRootDir;
            List<string> filesToLint = [];
            int filesWritten;
            int entriesApplied;
            string outputSummaryPath;
            string? extraPathLabel = null;
            string? extraPathValue = null;

            if (outputMode == OutputMode.Submod)
            {
                SubmodBuilder builder = new();
                SubmodBuildResult buildResult = builder.Build(
                    resolved.ResolvedModRoot,
                    workDir,
                    outDir,
                    submodName,
                    resolved.ModDisplayNameOverride);

                lintRootDir = Path.Combine(buildResult.SubmodDirectory, "localisation");
                if (Directory.Exists(lintRootDir))
                {
                    filesToLint.AddRange(Directory.GetFiles(lintRootDir, "*.yml", SearchOption.AllDirectories)
                        .OrderBy(p => p, StringComparer.OrdinalIgnoreCase));
                }

                filesWritten = buildResult.FilesWritten;
                entriesApplied = buildResult.EntriesApplied;
                outputSummaryPath = buildResult.SubmodDirectory;
                extraPathLabel = "Mod Descriptor";
                extraPathValue = buildResult.OuterModFilePath;
            }
            else
            {
                LocalizationMergeEngine mergeEngine = new();
                IReadOnlyList<MergedLocalizationFile> mergedPreview = mergeEngine.BuildMergedDocuments(
                    resolved.ResolvedModRoot,
                    workDir);

                InPlaceModApplier applier = new();
                InPlaceApplyResult applyResult = resolved.CanApplyInPlace
                    ? applier.Apply(resolved.ResolvedModRoot, workDir, createBackup: !noBackup)
                    : applier.ApplyToCopy(resolved.ResolvedModRoot, workDir, outDir);

                lintRootDir = applyResult.TargetDirectory;
                foreach (MergedLocalizationFile m in mergedPreview)
                {
                    string candidate = Path.Combine(
                        applyResult.TargetDirectory,
                        m.RelativePath.Replace('/', Path.DirectorySeparatorChar));
                    if (File.Exists(candidate))
                    {
                        filesToLint.Add(candidate);
                    }
                }

                filesWritten = applyResult.FilesWritten;
                entriesApplied = applyResult.EntriesApplied;
                outputSummaryPath = applyResult.TargetDirectory;

                if (applyResult.BackupDirectory is not null)
                {
                    extraPathLabel = "Backup Folder";
                    extraPathValue = applyResult.BackupDirectory;
                }
                else if (applyResult.WroteCopyInsteadOfInPlace)
                {
                    extraPathLabel = "Note";
                    extraPathValue = "Wrote translated copy from .zip archive.";
                }
            }

            // Step H: Automatic post-build lint
            ParadoxYmlFormat format = new();
            int lintErrors = 0;
            int lintWarnings = 0;

            foreach (string file in filesToLint)
            {
                LocalizationDocument doc = format.Parse(File.ReadAllBytes(file), file);
                IReadOnlyList<LintIssue> issues = TokenLinter.LintDocument(
                    doc,
                    referenceSourceDoc: null,
                    requireUtf8Bom: true,
                    checkUntranslatedCjk: true);

                foreach (LintIssue issue in issues)
                {
                    if (issue.Severity == LintSeverity.Error)
                    {
                        lintErrors++;
                        string location = issue.LineNumber.HasValue ? $":{issue.LineNumber.Value}" : string.Empty;
                        string keyText = !string.IsNullOrEmpty(issue.Key) ? $" [{issue.Key}]" : string.Empty;
                        await stdout.WriteLineAsync($"[ERROR] {file}{location}{keyText} {issue.Code}: {issue.Message}");
                    }
                    else
                    {
                        lintWarnings++;
                    }
                }
            }

            await stdout.WriteLineAsync();
            await stdout.WriteLineAsync("=== Done ===");
            await stdout.WriteLineAsync($"  Output Folder: {outputSummaryPath}");
            if (extraPathLabel is not null && extraPathValue is not null)
            {
                await stdout.WriteLineAsync($"  {extraPathLabel}: {extraPathValue}");
            }

            await stdout.WriteLineAsync($"  Files Written: {filesWritten}");
            await stdout.WriteLineAsync($"  Keys Applied:  {entriesApplied}");
            await stdout.WriteLineAsync($"  Post-Build Lint: {filesToLint.Count} file(s), {lintErrors} error(s), {lintWarnings} warning(s)");
            await stdout.WriteLineAsync();

            if (outputMode == OutputMode.Submod)
            {
                await stdout.WriteLineAsync("Next steps in Hearts of Iron IV Launcher:");
                await stdout.WriteLineAsync("  1. Open the Paradox / HOI4 Launcher.");
                await stdout.WriteLineAsync("  2. Add the generated English Translation submod to your playset.");
                await stdout.WriteLineAsync("  3. Keep BOTH the original mod and the translation submod enabled.");
            }
            else
            {
                await stdout.WriteLineAsync("Next steps:");
                await stdout.WriteLineAsync("  Launch Hearts of Iron IV and verify the translated mod text in-game.");
                if (extraPathLabel == "Backup Folder" && extraPathValue is not null)
                {
                    await stdout.WriteLineAsync($"  To revert changes, copy files back from: {extraPathValue}");
                }
            }

            return (lintErrors == 0 && !hasUnresolvedFailures) ? 0 : 1;
        }
        finally
        {
            resolved?.Dispose();
        }
    }

    private async Task<OutputMode> ResolveOutputModeAsync(
        ParsedOptions opts,
        ModLocConfig? savedConfig,
        bool interactive)
    {
        string? modeArg = opts.Get("mode");
        if (!string.IsNullOrWhiteSpace(modeArg))
        {
            if (modeArg.Equals("in-place", StringComparison.OrdinalIgnoreCase)
                || modeArg.Equals("inplace", StringComparison.OrdinalIgnoreCase))
            {
                return OutputMode.InPlace;
            }

            if (modeArg.Equals("submod", StringComparison.OrdinalIgnoreCase))
            {
                return OutputMode.Submod;
            }

            throw new ArgumentException($"Invalid --mode '{modeArg}'. Use 'submod' or 'in-place'.");
        }

        OutputMode defaultMode = savedConfig?.DefaultOutputMode ?? OutputMode.Submod;
        if (!interactive)
        {
            return defaultMode;
        }

        await stdout.WriteLineAsync();
        await stdout.WriteLineAsync("Choose output mode:");
        await stdout.WriteLineAsync("  1. Standalone HOI4 Submod (Recommended - safe, survives Workshop updates)");
        await stdout.WriteLineAsync("  2. In-Place Translation (modifies the mod folder directly with automatic backup)");
        int defaultNum = defaultMode == OutputMode.InPlace ? 2 : 1;
        string? choice = await PromptAsync($"Output mode [1-2] (default {defaultNum}): ");
        return choice?.Trim() switch
        {
            "2" => OutputMode.InPlace,
            "1" => OutputMode.Submod,
            _ => defaultMode
        };
    }

    private async Task<string?> PromptAsync(string message)
    {
        await stdout.WriteAsync(message);
        await stdout.FlushAsync();
        return await stdin.ReadLineAsync(cancellationToken);
    }

    private async Task<bool> PromptYesNoAsync(string message, bool defaultYes)
    {
        string? raw = await PromptAsync(message);
        if (string.IsNullOrWhiteSpace(raw))
        {
            return defaultYes;
        }

        string trimmed = raw.Trim();
        if (trimmed.StartsWith('y') || trimmed.StartsWith('Y'))
        {
            return true;
        }

        if (trimmed.StartsWith('n') || trimmed.StartsWith('N'))
        {
            return false;
        }

        return defaultYes;
    }
}
