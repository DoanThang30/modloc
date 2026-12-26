using System.IO.Compression;
using System.Text.RegularExpressions;
using ModLoc.Core.Packaging;

namespace ModLoc.Core.Pipeline;

public enum ModInputKind
{
    Directory,
    ZipArchive,
    ModFile
}

public sealed class ModInputResolution : IDisposable
{
    private string? _tempExtractionRoot;

    public ModInputResolution(
        ModInputKind inputKind,
        string originalInputPath,
        string resolvedModRoot,
        string? modDisplayNameOverride,
        bool isTemporaryExtraction,
        bool canApplyInPlace,
        string? tempExtractionRoot)
    {
        InputKind = inputKind;
        OriginalInputPath = originalInputPath;
        ResolvedModRoot = resolvedModRoot;
        ModDisplayNameOverride = modDisplayNameOverride;
        IsTemporaryExtraction = isTemporaryExtraction;
        CanApplyInPlace = canApplyInPlace;
        _tempExtractionRoot = tempExtractionRoot;
    }

    public ModInputKind InputKind { get; }
    public string OriginalInputPath { get; }
    public string ResolvedModRoot { get; }
    public string? ModDisplayNameOverride { get; }
    public bool IsTemporaryExtraction { get; }
    public bool CanApplyInPlace { get; }

    public void Dispose()
    {
        string? tempDir = Interlocked.Exchange(ref _tempExtractionRoot, null);
        if (string.IsNullOrWhiteSpace(tempDir))
        {
            return;
        }

        try
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
        catch
        {
            // Best-effort cleanup for temporary extraction folders.
        }
    }
}

public static partial class ModInputResolver
{
    public static string NormalizeUserInputPath(string rawInput)
    {
        string trimmed = (rawInput ?? string.Empty).Trim();
        if (trimmed.StartsWith("& ", StringComparison.Ordinal))
        {
            trimmed = trimmed[2..].TrimStart();
        }

        if (trimmed.Length >= 2)
        {
            char first = trimmed[0];
            char last = trimmed[^1];
            if ((first == '"' && last == '"') || (first == '\'' && last == '\''))
            {
                trimmed = trimmed[1..^1].Trim();
            }
        }

        return trimmed;
    }

    public static ModInputResolution Resolve(string rawInputPath, string? hoi4UserDataDirOverride = null)
    {
        string normalized = NormalizeUserInputPath(rawInputPath);
        if (string.IsNullOrWhiteSpace(normalized))
        {
            throw new ArgumentException("Mod path cannot be empty.", nameof(rawInputPath));
        }

        string fullPath = Path.GetFullPath(normalized);

        if (Directory.Exists(fullPath))
        {
            string unwrapped = UnwrapSingleNestedModDirectory(fullPath);
            return new ModInputResolution(
                ModInputKind.Directory,
                fullPath,
                unwrapped,
                modDisplayNameOverride: null,
                isTemporaryExtraction: false,
                canApplyInPlace: true,
                tempExtractionRoot: null);
        }

        if (File.Exists(fullPath))
        {
            string ext = Path.GetExtension(fullPath);
            if (ext.Equals(".zip", StringComparison.OrdinalIgnoreCase))
            {
                (string tempRoot, string unwrapped) = ExtractZipSafely(fullPath);
                return new ModInputResolution(
                    ModInputKind.ZipArchive,
                    fullPath,
                    unwrapped,
                    modDisplayNameOverride: null,
                    isTemporaryExtraction: true,
                    canApplyInPlace: false,
                    tempExtractionRoot: tempRoot);
            }

            if (ext.Equals(".mod", StringComparison.OrdinalIgnoreCase))
            {
                return ResolveModDescriptorFile(fullPath, hoi4UserDataDirOverride);
            }

            throw new NotSupportedException(
                $"Unsupported input file '{fullPath}'. Provide a HOI4 mod folder, a .zip archive, or a .mod descriptor file.");
        }

        throw new FileNotFoundException($"Mod path not found: {fullPath}");
    }

    private static ModInputResolution ResolveModDescriptorFile(string modFilePath, string? hoi4UserDataDirOverride)
    {
        string text = File.ReadAllText(modFilePath);
        string? name = MatchValue(NameRegex(), text);
        string? targetPath = MatchValue(PathRegex(), text);
        string? archivePath = MatchValue(ArchiveRegex(), text);

        string modFileDir = Path.GetDirectoryName(modFilePath)!;
        string hoi4UserData = string.IsNullOrWhiteSpace(hoi4UserDataDirOverride)
            ? Hoi4PathDetector.GetDefaultUserDataDirectory()
            : Path.GetFullPath(hoi4UserDataDirOverride);

        if (!string.IsNullOrWhiteSpace(targetPath))
        {
            string? resolvedDir = ResolveCandidateDirectory(targetPath, modFileDir, hoi4UserData);
            if (resolvedDir is null)
            {
                throw new DirectoryNotFoundException(
                    $"Could not resolve path=\"{targetPath}\" referenced by '{modFilePath}'.");
            }

            string unwrapped = UnwrapSingleNestedModDirectory(resolvedDir);
            return new ModInputResolution(
                ModInputKind.ModFile,
                modFilePath,
                unwrapped,
                modDisplayNameOverride: name,
                isTemporaryExtraction: false,
                canApplyInPlace: true,
                tempExtractionRoot: null);
        }

        if (!string.IsNullOrWhiteSpace(archivePath))
        {
            string? resolvedArchive = ResolveCandidateFile(archivePath, modFileDir, hoi4UserData);
            if (resolvedArchive is null)
            {
                throw new FileNotFoundException(
                    $"Could not resolve archive=\"{archivePath}\" referenced by '{modFilePath}'.");
            }

            (string tempRoot, string unwrapped) = ExtractZipSafely(resolvedArchive);
            return new ModInputResolution(
                ModInputKind.ModFile,
                modFilePath,
                unwrapped,
                modDisplayNameOverride: name,
                isTemporaryExtraction: true,
                canApplyInPlace: false,
                tempExtractionRoot: tempRoot);
        }

        // Fallback for descriptor.mod inside a mod folder.
        string unwrappedFallback = UnwrapSingleNestedModDirectory(modFileDir);
        return new ModInputResolution(
            ModInputKind.ModFile,
            modFilePath,
            unwrappedFallback,
            modDisplayNameOverride: name,
            isTemporaryExtraction: false,
            canApplyInPlace: true,
            tempExtractionRoot: null);
    }

    private static IEnumerable<string> GetCandidates(string target, string modFileDir, string hoi4UserData)
    {
        string normalized = target.Replace('/', Path.DirectorySeparatorChar).Replace('\\', Path.DirectorySeparatorChar);
        if (Path.IsPathRooted(normalized))
        {
            yield return Path.GetFullPath(normalized);
            yield break;
        }

        DirectoryInfo? parent = Directory.GetParent(modFileDir);
        if (parent is not null)
        {
            yield return Path.GetFullPath(Path.Combine(parent.FullName, normalized));
        }

        yield return Path.GetFullPath(Path.Combine(modFileDir, normalized));
        yield return Path.GetFullPath(Path.Combine(hoi4UserData, normalized));
    }

    private static string? ResolveCandidateDirectory(string target, string modFileDir, string hoi4UserData)
        => GetCandidates(target, modFileDir, hoi4UserData).FirstOrDefault(Directory.Exists);

    private static string? ResolveCandidateFile(string target, string modFileDir, string hoi4UserData)
        => GetCandidates(target, modFileDir, hoi4UserData).FirstOrDefault(File.Exists);

    private static (string TempRoot, string UnwrappedRoot) ExtractZipSafely(string zipPath)
    {
        string tempRoot = Path.Combine(Path.GetTempPath(), $"modloc_zip_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempRoot);
        string fullTempRoot = Path.GetFullPath(tempRoot);
        string rootWithSep = fullTempRoot.EndsWith(Path.DirectorySeparatorChar)
            ? fullTempRoot
            : fullTempRoot + Path.DirectorySeparatorChar;

        StringComparison pathComparison = OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;

        try
        {
            using ZipArchive archive = ZipFile.OpenRead(zipPath);
            foreach (ZipArchiveEntry entry in archive.Entries)
            {
                string destPath = Path.GetFullPath(Path.Combine(fullTempRoot, entry.FullName));
                bool insideRoot = string.Equals(destPath, fullTempRoot, pathComparison)
                    || destPath.StartsWith(rootWithSep, pathComparison);

                if (!insideRoot)
                {
                    throw new InvalidDataException(
                        $"Zip archive contains unsafe path traversal entry: '{entry.FullName}'.");
                }

                bool isDirectory = entry.FullName.EndsWith('/') || entry.FullName.EndsWith('\\');
                if (isDirectory)
                {
                    Directory.CreateDirectory(destPath);
                    continue;
                }

                string? destDir = Path.GetDirectoryName(destPath);
                if (!string.IsNullOrWhiteSpace(destDir))
                {
                    Directory.CreateDirectory(destDir);
                }

                using Stream src = entry.Open();
                using FileStream dst = File.Create(destPath);
                src.CopyTo(dst);
            }

            string unwrapped = UnwrapSingleNestedModDirectory(fullTempRoot);
            return (fullTempRoot, unwrapped);
        }
        catch
        {
            try
            {
                if (Directory.Exists(fullTempRoot))
                {
                    Directory.Delete(fullTempRoot, recursive: true);
                }
            }
            catch
            {
                // Best-effort cleanup on extraction failure.
            }

            throw;
        }
    }

    private static string UnwrapSingleNestedModDirectory(string dir)
    {
        string current = dir;
        for (int depth = 0; depth < 2; depth++)
        {
            bool hasDescriptor = File.Exists(Path.Combine(current, "descriptor.mod"));
            bool hasLocalisationDir = Directory.Exists(Path.Combine(current, "localisation"));
            bool hasDirectYml = Directory.EnumerateFiles(current, "*.yml", SearchOption.TopDirectoryOnly).Any();

            if (hasDescriptor || hasLocalisationDir || hasDirectYml)
            {
                return current;
            }

            string[] subDirs = Directory.GetDirectories(current)
                .Where(d => !string.Equals(Path.GetFileName(d), "__MACOSX", StringComparison.OrdinalIgnoreCase))
                .ToArray();

            if (subDirs.Length != 1)
            {
                return current;
            }

            current = subDirs[0];
        }

        return current;
    }

    private static string? MatchValue(Regex regex, string text)
    {
        Match m = regex.Match(text);
        return m.Success ? m.Groups[1].Value.Trim() : null;
    }

    [GeneratedRegex(@"^\s*name\s*=\s*""([^""]+)""", RegexOptions.Multiline)]
    private static partial Regex NameRegex();

    [GeneratedRegex(@"^\s*path\s*=\s*""([^""]+)""", RegexOptions.Multiline)]
    private static partial Regex PathRegex();

    [GeneratedRegex(@"^\s*archive\s*=\s*""([^""]+)""", RegexOptions.Multiline)]
    private static partial Regex ArchiveRegex();
}
