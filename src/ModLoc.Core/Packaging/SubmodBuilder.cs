using System.Text;
using System.Text.RegularExpressions;
using ModLoc.Core.Formats;
using ModLoc.Core.Models;
using ModLoc.Core.Pipeline;

namespace ModLoc.Core.Packaging;

public sealed record SubmodBuildResult(
    string SubmodDirectory,
    string OuterModFilePath,
    string DisplayName,
    int FilesWritten,
    int EntriesApplied);

public sealed partial class SubmodBuilder
{
    private static readonly UTF8Encoding Utf8WithoutBom = new(encoderShouldEmitUTF8Identifier: false);
    private readonly ParadoxYmlFormat _format = new();
    private readonly LocalizationMergeEngine _mergeEngine = new();

    public SubmodBuildResult Build(
        string modRootPath,
        string workDir,
        string outputRootDir,
        string? customSubmodName = null,
        string? originalModNameOverride = null)
    {
        string fullModRoot = Path.GetFullPath(modRootPath);
        string fullOutputRoot = Path.GetFullPath(outputRootDir);

        (string originalModName, string supportedVersion) = ReadOriginalDescriptor(fullModRoot, originalModNameOverride);
        string displayName = string.IsNullOrWhiteSpace(customSubmodName)
            ? $"{originalModName} English Translation"
            : customSubmodName.Trim();
        string folderName = SanitizeFolderName(displayName);

        IReadOnlyList<MergedLocalizationFile> mergedFiles = _mergeEngine.BuildMergedDocuments(fullModRoot, workDir);

        string submodDir = Path.Combine(fullOutputRoot, folderName);
        Directory.CreateDirectory(submodDir);

        int filesWritten = 0;
        int entriesApplied = 0;

        foreach (MergedLocalizationFile merged in mergedFiles)
        {
            string destFile = Path.Combine(submodDir, merged.RelativePath.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(destFile)!);
            File.WriteAllBytes(destFile, _format.Serialize(merged.Document));
            filesWritten++;
            entriesApplied += merged.EntriesApplied;
        }

        string internalDescriptor = BuildDescriptorContent(displayName, originalModName, supportedVersion, includePath: false, folderName);
        File.WriteAllText(Path.Combine(submodDir, "descriptor.mod"), internalDescriptor, Utf8WithoutBom);

        string outerModPath = Path.Combine(fullOutputRoot, $"{folderName}.mod");
        string outerDescriptor = BuildDescriptorContent(displayName, originalModName, supportedVersion, includePath: true, folderName);
        File.WriteAllText(outerModPath, outerDescriptor, Utf8WithoutBom);

        return new SubmodBuildResult(submodDir, outerModPath, displayName, filesWritten, entriesApplied);
    }

    private static (string Name, string SupportedVersion) ReadOriginalDescriptor(
        string modRootPath,
        string? originalModNameOverride)
    {
        string fallbackName = !string.IsNullOrWhiteSpace(originalModNameOverride)
            ? originalModNameOverride.Trim()
            : new DirectoryInfo(modRootPath).Name;
        string descriptorPath = Path.Combine(modRootPath, "descriptor.mod");
        if (!File.Exists(descriptorPath))
        {
            return (fallbackName, "1.*");
        }

        string text = File.ReadAllText(descriptorPath);
        Match nameMatch = NameRegex().Match(text);
        Match versionMatch = SupportedVersionRegex().Match(text);

        string name = nameMatch.Success ? nameMatch.Groups[1].Value : fallbackName;
        string version = versionMatch.Success ? versionMatch.Groups[1].Value : "1.*";
        return (name, version);
    }

    private static string BuildDescriptorContent(
        string displayName,
        string originalModName,
        string supportedVersion,
        bool includePath,
        string folderName)
    {
        StringBuilder sb = new();
        sb.AppendLine("version=\"1.0.0\"");
        sb.AppendLine("tags={");
        sb.AppendLine("\t\"Translation\"");
        sb.AppendLine("}");
        sb.Append("name=\"").Append(displayName.Replace("\"", "\\\"")).AppendLine("\"");
        sb.AppendLine("dependencies={");
        sb.Append("\t\"").Append(originalModName.Replace("\"", "\\\"")).AppendLine("\"");
        sb.AppendLine("}");
        sb.Append("supported_version=\"").Append(supportedVersion.Replace("\"", "\\\"")).AppendLine("\"");
        if (includePath)
        {
            sb.Append("path=\"mod/").Append(folderName).AppendLine("\"");
        }

        return sb.ToString();
    }

    private static string SanitizeFolderName(string name)
    {
        string cleaned = UnsafeFolderCharsRegex().Replace(name, string.Empty).Trim();
        return string.IsNullOrWhiteSpace(cleaned) ? "ModLoc_Submod" : cleaned.Replace(' ', '_');
    }

    [GeneratedRegex(@"^\s*name\s*=\s*""([^""]+)""", RegexOptions.Multiline)]
    private static partial Regex NameRegex();

    [GeneratedRegex(@"^\s*supported_version\s*=\s*""([^""]+)""", RegexOptions.Multiline)]
    private static partial Regex SupportedVersionRegex();

    [GeneratedRegex(@"[^A-Za-z0-9_\- ]+")]
    private static partial Regex UnsafeFolderCharsRegex();
}
