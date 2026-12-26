using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using ModLoc.Core.Formats;

namespace ModLoc.Core.Packaging;

public sealed record InPlaceApplyResult(
    string TargetDirectory,
    string? BackupDirectory,
    int FilesWritten,
    int FilesBackedUp,
    int EntriesApplied,
    bool WroteCopyInsteadOfInPlace);

public sealed partial class InPlaceModApplier
{
    private readonly ParadoxYmlFormat _format = new();
    private readonly LocalizationMergeEngine _mergeEngine = new();

    public InPlaceApplyResult Apply(
        string modRootPath,
        string workDir,
        bool createBackup = true,
        string? backupRootDir = null)
    {
        string fullModRoot = Path.GetFullPath(modRootPath);
        if (!Directory.Exists(fullModRoot))
        {
            throw new DirectoryNotFoundException($"Target mod directory not found: {fullModRoot}");
        }

        IReadOnlyList<MergedLocalizationFile> mergedFiles = _mergeEngine.BuildMergedDocuments(fullModRoot, workDir);

        string? backupDir = null;
        int filesBackedUp = 0;

        if (createBackup && mergedFiles.Count > 0)
        {
            string modName = SanitizeName(new DirectoryInfo(fullModRoot).Name);
            string baseBackupRoot = string.IsNullOrWhiteSpace(backupRootDir)
                ? Path.Combine(Path.GetFullPath(workDir), "backups")
                : Path.GetFullPath(backupRootDir);

            string stamp = DateTime.Now.ToString("yyyyMMdd_HHmmss");
            backupDir = Path.Combine(baseBackupRoot, $"{modName}_{stamp}");
            if (Directory.Exists(backupDir))
            {
                backupDir = Path.Combine(baseBackupRoot, $"{modName}_{stamp}_{DateTime.Now:fff}");
            }

            Directory.CreateDirectory(backupDir);

            List<string> backedUpFiles = [];
            List<string> createdFiles = [];

            foreach (MergedLocalizationFile merged in mergedFiles)
            {
                string destFile = Path.Combine(fullModRoot, merged.RelativePath.Replace('/', Path.DirectorySeparatorChar));
                if (File.Exists(destFile))
                {
                    string backupFile = Path.Combine(backupDir, merged.RelativePath.Replace('/', Path.DirectorySeparatorChar));
                    Directory.CreateDirectory(Path.GetDirectoryName(backupFile)!);
                    File.Copy(destFile, backupFile, overwrite: true);
                    backedUpFiles.Add(merged.RelativePath);
                    filesBackedUp++;
                }
                else
                {
                    createdFiles.Add(merged.RelativePath);
                }
            }

            var manifest = new
            {
                modRootPath = fullModRoot,
                createdAtUtc = DateTimeOffset.UtcNow,
                backedUpFiles,
                createdFiles
            };

            File.WriteAllText(
                Path.Combine(backupDir, "backup_manifest.json"),
                JsonSerializer.Serialize(manifest, new JsonSerializerOptions { WriteIndented = true }),
                Encoding.UTF8);
        }

        int filesWritten = 0;
        int entriesApplied = 0;

        foreach (MergedLocalizationFile merged in mergedFiles)
        {
            string destFile = Path.Combine(fullModRoot, merged.RelativePath.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(destFile)!);
            File.WriteAllBytes(destFile, _format.Serialize(merged.Document));
            filesWritten++;
            entriesApplied += merged.EntriesApplied;
        }

        return new InPlaceApplyResult(
            fullModRoot,
            backupDir,
            filesWritten,
            filesBackedUp,
            entriesApplied,
            WroteCopyInsteadOfInPlace: false);
    }

    public InPlaceApplyResult ApplyToCopy(string modRootPath, string workDir, string destinationModDir)
    {
        string fullSrc = Path.GetFullPath(modRootPath);
        string fullDst = Path.GetFullPath(destinationModDir);

        CopyDirectoryRecursive(fullSrc, fullDst);

        InPlaceApplyResult inner = Apply(fullDst, workDir, createBackup: false);
        return inner with { WroteCopyInsteadOfInPlace = true };
    }

    private static void CopyDirectoryRecursive(string sourceDir, string destinationDir)
    {
        Directory.CreateDirectory(destinationDir);

        foreach (string file in Directory.GetFiles(sourceDir))
        {
            string destFile = Path.Combine(destinationDir, Path.GetFileName(file));
            File.Copy(file, destFile, overwrite: true);
        }

        foreach (string subDir in Directory.GetDirectories(sourceDir))
        {
            string destSubDir = Path.Combine(destinationDir, Path.GetFileName(subDir));
            CopyDirectoryRecursive(subDir, destSubDir);
        }
    }

    private static string SanitizeName(string name)
    {
        string cleaned = UnsafeCharsRegex().Replace(name, string.Empty).Trim();
        return string.IsNullOrWhiteSpace(cleaned) ? "mod" : cleaned.Replace(' ', '_');
    }

    [GeneratedRegex(@"[^A-Za-z0-9_\- ]+")]
    private static partial Regex UnsafeCharsRegex();
}
