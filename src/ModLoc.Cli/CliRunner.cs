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

public static class CliRunner
{
    public static async Task<int> RunAsync(
        string[] args,
        TextWriter stdout,
        TextWriter stderr,
        ITranslationProvider? providerOverride = null,
        CancellationToken cancellationToken = default,
        TextReader? stdin = null)
    {
        if (args.Length == 0)
        {
            if (stdin is not null && stdin != TextReader.Null)
            {
                InteractiveWizard wizard = new(stdin, stdout, stderr, providerOverride, cancellationToken);
                return await wizard.RunPipelineAsync(
                    ParsedOptions.Parse([]),
                    prefilledInput: null,
                    interactive: true,
                    new ConfigStore());
            }

            WriteHelp(stdout);
            return 0;
        }

        if (args[0] is "--help" or "-h" or "help")
        {
            WriteHelp(stdout);
            return 0;
        }

        string command = args[0].ToLowerInvariant();
        string[] rest = args[1..];

        try
        {
            switch (command)
            {
                case "setup":
                {
                    ParsedOptions setupOpts = ParsedOptions.Parse(rest);
                    ConfigStore configStore = new(setupOpts.Get("config"));
                    TextReader setupIn = stdin ?? TextReader.Null;
                    InteractiveWizard wizard = new(setupIn, stdout, stderr, providerOverride, cancellationToken);
                    await wizard.RunSetupAsync(configStore);
                    return 0;
                }
                case "run":
                {
                    string? positional = rest.Length > 0 && !rest[0].StartsWith("--", StringComparison.Ordinal)
                        ? rest[0]
                        : null;
                    string[] optionArgs = positional is not null ? rest[1..] : rest;
                    ParsedOptions runOpts = ParsedOptions.Parse(optionArgs);
                    ConfigStore configStore = new(runOpts.Get("config"));
                    bool interactive = stdin is not null && stdin != TextReader.Null && !runOpts.HasFlag("yes") && !runOpts.HasFlag("y");
                    InteractiveWizard wizard = new(stdin ?? TextReader.Null, stdout, stderr, providerOverride, cancellationToken);
                    return await wizard.RunPipelineAsync(runOpts, positional, interactive, configStore);
                }
                case "scan":
                    return HandleScan(ParsedOptions.Parse(rest), stdout, stderr);
                case "translate":
                    return await HandleTranslateAsync(ParsedOptions.Parse(rest), stdout, stderr, providerOverride, cancellationToken);
                case "lint":
                    return HandleLint(ParsedOptions.Parse(rest), stdout, stderr);
                case "build-submod":
                    return HandleBuildSubmod(ParsedOptions.Parse(rest), stdout, stderr);
                default:
                {
                    string maybePath = ModInputResolver.NormalizeUserInputPath(args[0]);
                    if (!string.IsNullOrWhiteSpace(maybePath) && (Directory.Exists(maybePath) || File.Exists(maybePath)))
                    {
                        ParsedOptions dropOpts = ParsedOptions.Parse(rest);
                        ConfigStore configStore = new(dropOpts.Get("config"));
                        bool interactive = stdin is not null && stdin != TextReader.Null && !dropOpts.HasFlag("yes") && !dropOpts.HasFlag("y");
                        InteractiveWizard wizard = new(stdin ?? TextReader.Null, stdout, stderr, providerOverride, cancellationToken);
                        return await wizard.RunPipelineAsync(dropOpts, args[0], interactive, configStore);
                    }

                    return UnknownCommand(command, stderr);
                }
            }
        }
        catch (Exception ex)
        {
            await stderr.WriteLineAsync($"Error: {ex.Message}");
            return 1;
        }
    }

    private static int HandleScan(ParsedOptions opts, TextWriter stdout, TextWriter stderr)
    {
        string? modPath = opts.Get("mod");
        if (string.IsNullOrWhiteSpace(modPath))
        {
            stderr.WriteLine("Error: --mod <path> is required.");
            return 1;
        }

        string workDir = opts.Get("work") ?? Path.Combine(Directory.GetCurrentDirectory(), ".modloc");
        int batchSize = int.TryParse(opts.Get("batch-size"), out int parsed) && parsed > 0 ? parsed : 40;

        using ModInputResolution resolved = ModInputResolver.Resolve(modPath);
        ModScanner scanner = new();
        ScanManifest manifest = scanner.Scan(resolved.ResolvedModRoot, workDir, batchSize);

        stdout.WriteLine($"Scan complete for: {manifest.ModRootPath}");
        stdout.WriteLine($"  Input type:          {resolved.InputKind}");
        stdout.WriteLine($"  English files found: {manifest.TotalEnglishFiles}");
        stdout.WriteLine($"  Chinese files found: {manifest.TotalChineseFiles}");
        stdout.WriteLine($"  Queued CJK items:    {manifest.TotalQueuedItems}");
        stdout.WriteLine($"  Batch files written: {manifest.TotalBatches} (dir: {Path.Combine(Path.GetFullPath(workDir), "batches")})");
        return 0;
    }

    private static async Task<int> HandleTranslateAsync(
        ParsedOptions opts,
        TextWriter stdout,
        TextWriter stderr,
        ITranslationProvider? providerOverride,
        CancellationToken cancellationToken)
    {
        string workDir = opts.Get("work") ?? Path.Combine(Directory.GetCurrentDirectory(), ".modloc");
        string? glossaryPath = opts.Get("glossary");
        int maxRetries = int.TryParse(opts.Get("max-retries"), out int parsed) && parsed >= 0 ? parsed : 2;
        ConfigStore configStore = new(opts.Get("config"));
        ModLocConfig? savedConfig = configStore.Load();

        GlossaryMatcher? glossary = !string.IsNullOrWhiteSpace(glossaryPath)
            ? GlossaryMatcher.LoadFromFile(glossaryPath)
            : null;

        HttpClient? ownedClient = null;
        try
        {
            ITranslationProvider provider = CreateProvider(opts, savedConfig, providerOverride, out ownedClient);

            TranslationRunner runner = new();
            TranslationRunSummary summary = await runner.RunAsync(
                workDir,
                provider,
                glossary,
                maxRetries,
                msg => stdout.WriteLine(msg),
                cancellationToken);

            await stdout.WriteLineAsync(
                $"Summary: translated={summary.TranslatedCount}, skipped={summary.SkippedAlreadyTranslatedCount}, failedLint={summary.FailedLintCount}");

            return summary.FailedLintCount > 0 ? 1 : 0;
        }
        finally
        {
            ownedClient?.Dispose();
        }
    }

    private static int HandleLint(ParsedOptions opts, TextWriter stdout, TextWriter stderr)
    {
        string? targetPath = opts.Get("target");
        if (string.IsNullOrWhiteSpace(targetPath))
        {
            stderr.WriteLine("Error: --target <file-or-directory> is required.");
            return 1;
        }

        string? sourcePath = opts.Get("source");
        bool checkCjk = opts.HasFlag("check-cjk");
        ParadoxYmlFormat format = new();

        List<string> targetFiles;
        if (File.Exists(targetPath))
        {
            targetFiles = [targetPath];
        }
        else if (Directory.Exists(targetPath))
        {
            targetFiles = Directory.GetFiles(targetPath, "*.yml", SearchOption.AllDirectories)
                .OrderBy(p => p, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }
        else
        {
            stderr.WriteLine($"Error: Target path not found: {targetPath}");
            return 1;
        }

        LocalizationDocument? singleSource = !string.IsNullOrWhiteSpace(sourcePath) && File.Exists(sourcePath)
            ? format.Parse(File.ReadAllBytes(sourcePath), sourcePath)
            : null;

        (int errorCount, int warningCount) = LintFiles(targetFiles, stdout, singleSource, checkCjk, printWarnings: true);

        stdout.WriteLine($"Linted {targetFiles.Count} file(s): {errorCount} error(s), {warningCount} warning(s).");
        return errorCount > 0 ? 1 : 0;
    }

    internal static ITranslationProvider CreateProvider(
        ParsedOptions opts,
        ModLocConfig? savedConfig,
        ITranslationProvider? providerOverride,
        out HttpClient? ownedClient)
    {
        if (providerOverride is not null)
        {
            ownedClient = null;
            return providerOverride;
        }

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
        return new OpenAiCompatibleProvider(ownedClient, new OpenAiProviderOptions
        {
            BaseUrl = baseUrl,
            Model = model,
            ApiKey = apiKey
        });
    }

    internal static (int Errors, int Warnings) LintFiles(
        IReadOnlyList<string> files,
        TextWriter stdout,
        LocalizationDocument? referenceSourceDoc,
        bool checkCjk,
        bool printWarnings)
    {
        ParadoxYmlFormat format = new();
        int errorCount = 0;
        int warningCount = 0;

        foreach (string file in files)
        {
            LocalizationDocument doc = format.Parse(File.ReadAllBytes(file), file);
            IReadOnlyList<LintIssue> issues = TokenLinter.LintDocument(
                doc,
                referenceSourceDoc,
                requireUtf8Bom: true,
                checkUntranslatedCjk: checkCjk);

            foreach (LintIssue issue in issues)
            {
                if (issue.Severity == LintSeverity.Error)
                {
                    errorCount++;
                }
                else
                {
                    warningCount++;
                    if (!printWarnings)
                    {
                        continue;
                    }
                }

                string level = issue.Severity == LintSeverity.Error ? "ERROR" : "WARN";
                string location = issue.LineNumber.HasValue ? $":{issue.LineNumber.Value}" : string.Empty;
                string keyText = !string.IsNullOrEmpty(issue.Key) ? $" [{issue.Key}]" : string.Empty;
                stdout.WriteLine($"[{level}] {file}{location}{keyText} {issue.Code}: {issue.Message}");
            }
        }

        return (errorCount, warningCount);
    }

    private static int HandleBuildSubmod(ParsedOptions opts, TextWriter stdout, TextWriter stderr)
    {
        string? modPath = opts.Get("mod");
        string? outDir = opts.Get("out");
        if (string.IsNullOrWhiteSpace(modPath) || string.IsNullOrWhiteSpace(outDir))
        {
            stderr.WriteLine("Error: --mod <path> and --out <dir> are required.");
            return 1;
        }

        string workDir = opts.Get("work") ?? Path.Combine(Directory.GetCurrentDirectory(), ".modloc");
        string? customName = opts.Get("name");

        using ModInputResolution resolved = ModInputResolver.Resolve(modPath);
        SubmodBuilder builder = new();
        SubmodBuildResult result = builder.Build(
            resolved.ResolvedModRoot,
            workDir,
            outDir,
            customName,
            resolved.ModDisplayNameOverride);

        stdout.WriteLine($"Built submod: {result.DisplayName}");
        stdout.WriteLine($"  Submod folder: {result.SubmodDirectory}");
        stdout.WriteLine($"  Mod file:      {result.OuterModFilePath}");
        stdout.WriteLine($"  Files written: {result.FilesWritten}");
        stdout.WriteLine($"  Keys applied:  {result.EntriesApplied}");
        return 0;
    }

    private static int UnknownCommand(string command, TextWriter stderr)
    {
        stderr.WriteLine($"Unknown command: {command}");
        stderr.WriteLine("Run 'modloc --help' to list available commands.");
        return 1;
    }

    private static void WriteHelp(TextWriter stdout)
    {
        stdout.WriteLine("""
            ModLoc - HOI4 Mod Localization Scanner, Linter & Translator

            Quick Start (Guided Interactive Mode):
              modloc                     Launch interactive setup, scan, translate, and build wizard
              modloc <folder|.zip|.mod>  Scan and translate a mod directly (supports drag-and-drop)
              modloc setup               Configure translation provider (OpenAI, Gemini, DeepSeek, Ollama)

            One-Command Pipeline:
              modloc run <folder|.zip|.mod> [--mode submod|in-place] [--out <dir>] [--glossary <file>]
                         [--work <dir>] [--name <submod-name>] [--scan-only] [--no-backup] [--yes]
                         [--base-url <url>] [--model <name>] [--api-key <key>] [--batch-size <int>]
                         [--max-retries <int>] [--config <path>]

            Advanced Commands:
              modloc scan --mod <path> [--work <dir>] [--batch-size <int>]
              modloc translate [--work <dir>] [--glossary <file>] [--base-url <url>] [--model <name>] [--api-key <key>] [--max-retries <int>] [--config <path>]
              modloc lint --target <file-or-dir> [--source <file>] [--check-cjk]
              modloc build-submod --mod <path> --out <dir> [--work <dir>] [--name <submod-name>]

            Environment variables:
              MODLOC_BASE_URL   OpenAI-compatible endpoint base URL (overrides saved config)
              MODLOC_MODEL      Model identifier (overrides saved config)
              MODLOC_API_KEY    API key for the translation endpoint (falls back to OPENAI_API_KEY)
            """);
    }
}
