using ModLoc.Core.Abstractions;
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
        CancellationToken cancellationToken = default)
    {
        if (args.Length == 0 || args[0] is "--help" or "-h" or "help")
        {
            WriteHelp(stdout);
            return 0;
        }

        string command = args[0].ToLowerInvariant();
        ParsedOptions opts = ParseOptions(args.Skip(1).ToArray());

        try
        {
            return command switch
            {
                "scan" => HandleScan(opts, stdout, stderr),
                "translate" => await HandleTranslateAsync(opts, stdout, stderr, providerOverride, cancellationToken),
                "lint" => HandleLint(opts, stdout, stderr),
                "build-submod" => HandleBuildSubmod(opts, stdout, stderr),
                _ => UnknownCommand(command, stderr)
            };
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

        ModScanner scanner = new();
        ScanManifest manifest = scanner.Scan(modPath, workDir, batchSize);

        stdout.WriteLine($"Scan complete for: {manifest.ModRootPath}");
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

        GlossaryMatcher? glossary = !string.IsNullOrWhiteSpace(glossaryPath)
            ? GlossaryMatcher.LoadFromFile(glossaryPath)
            : null;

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
                    ?? "https://api.openai.com/v1";
                string model = opts.Get("model")
                    ?? Environment.GetEnvironmentVariable("MODLOC_MODEL")
                    ?? "gpt-4o-mini";
                string? apiKey = opts.Get("api-key")
                    ?? Environment.GetEnvironmentVariable("MODLOC_API_KEY")
                    ?? Environment.GetEnvironmentVariable("OPENAI_API_KEY");

                ownedClient = new HttpClient { Timeout = TimeSpan.FromMinutes(3) };
                provider = new OpenAiCompatibleProvider(ownedClient, new OpenAiProviderOptions
                {
                    BaseUrl = baseUrl,
                    Model = model,
                    ApiKey = apiKey
                });
            }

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

        int errorCount = 0;
        int warningCount = 0;

        foreach (string file in targetFiles)
        {
            LocalizationDocument doc = format.Parse(File.ReadAllBytes(file), file);
            IReadOnlyList<LintIssue> issues = TokenLinter.LintDocument(
                doc,
                singleSource,
                requireUtf8Bom: true,
                checkUntranslatedCjk: checkCjk);

            foreach (LintIssue issue in issues)
            {
                string level = issue.Severity == LintSeverity.Error ? "ERROR" : "WARN";
                if (issue.Severity == LintSeverity.Error) errorCount++;
                else warningCount++;

                string location = issue.LineNumber.HasValue ? $":{issue.LineNumber.Value}" : string.Empty;
                string keyText = !string.IsNullOrEmpty(issue.Key) ? $" [{issue.Key}]" : string.Empty;
                stdout.WriteLine($"[{level}] {file}{location}{keyText} {issue.Code}: {issue.Message}");
            }
        }

        stdout.WriteLine($"Linted {targetFiles.Count} file(s): {errorCount} error(s), {warningCount} warning(s).");
        return errorCount > 0 ? 1 : 0;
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

        SubmodBuilder builder = new();
        SubmodBuildResult result = builder.Build(modPath, workDir, outDir, customName);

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
            ModLoc - Localization Linter & Batch Pipeline CLI (Paradox / HOI4)

            Usage:
              modloc scan --mod <path> [--work <dir>] [--batch-size <int>]
              modloc translate [--work <dir>] [--glossary <file>] [--base-url <url>] [--model <name>] [--api-key <key>] [--max-retries <int>]
              modloc lint --target <file-or-dir> [--source <file>] [--check-cjk]
              modloc build-submod --mod <path> --out <dir> [--work <dir>] [--name <submod-name>]

            Environment variables:
              MODLOC_BASE_URL   OpenAI-compatible endpoint base URL (default: https://api.openai.com/v1)
              MODLOC_MODEL      Model identifier (default: gpt-4o-mini)
              MODLOC_API_KEY    API key for the translation endpoint (falls back to OPENAI_API_KEY)
            """);
    }

    private static ParsedOptions ParseOptions(string[] args)
    {
        Dictionary<string, string> values = new(StringComparer.OrdinalIgnoreCase);
        HashSet<string> flags = new(StringComparer.OrdinalIgnoreCase);

        for (int i = 0; i < args.Length; i++)
        {
            string token = args[i];
            if (!token.StartsWith("--", StringComparison.Ordinal))
            {
                continue;
            }

            string key = token[2..];
            if (i + 1 < args.Length && !args[i + 1].StartsWith("--", StringComparison.Ordinal))
            {
                values[key] = args[i + 1];
                i++;
            }
            else
            {
                flags.Add(key);
            }
        }

        return new ParsedOptions(values, flags);
    }

    private sealed class ParsedOptions(Dictionary<string, string> values, HashSet<string> flags)
    {
        public string? Get(string key) => values.TryGetValue(key, out string? v) ? v : null;
        public bool HasFlag(string key) => flags.Contains(key);
    }
}
