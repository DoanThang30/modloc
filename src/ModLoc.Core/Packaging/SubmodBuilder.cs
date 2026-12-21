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

    public SubmodBuildResult Build(
        string modRootPath,
        string workDir,
        string outputRootDir,
        string? customSubmodName = null)
    {
        string fullModRoot = Path.GetFullPath(modRootPath);
        string fullOutputRoot = Path.GetFullPath(outputRootDir);

        (string originalModName, string supportedVersion) = ReadOriginalDescriptor(fullModRoot);
        string displayName = string.IsNullOrWhiteSpace(customSubmodName)
            ? $"{originalModName} English Translation"
            : customSubmodName.Trim();
        string folderName = SanitizeFolderName(displayName);

        BatchStore store = new(workDir);
        ScanManifest? manifest = store.LoadManifest();
        IReadOnlyList<BatchFile> batches = store.LoadAllBatches();

        Dictionary<string, List<BatchItem>> translatedByFile = batches
            .SelectMany(b => b.Items)
            .Where(i => i.Status == BatchItemStatus.Translated && !string.IsNullOrEmpty(i.TranslatedText))
            .GroupBy(i => i.RelativeTargetFile.Replace('\\', '/'), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.OrdinalIgnoreCase);

        HashSet<string> targetFiles = new(translatedByFile.Keys, StringComparer.OrdinalIgnoreCase);
        if (manifest is not null)
        {
            foreach (string passFile in manifest.PassThroughByTargetFile.Keys)
            {
                targetFiles.Add(passFile.Replace('\\', '/'));
            }
        }

        string submodDir = Path.Combine(fullOutputRoot, folderName);
        Directory.CreateDirectory(submodDir);

        int filesWritten = 0;
        int entriesApplied = 0;

        foreach (string relPath in targetFiles.OrderBy(p => p, StringComparer.OrdinalIgnoreCase))
        {
            Dictionary<string, BatchItem> translatedMap = translatedByFile.TryGetValue(relPath, out List<BatchItem>? list)
                ? list.GroupBy(i => i.Key, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.Last(), StringComparer.Ordinal)
                : new Dictionary<string, BatchItem>(StringComparer.Ordinal);

            string sourceEnglishPath = Path.Combine(fullModRoot, relPath.Replace('/', Path.DirectorySeparatorChar));
            List<LocalizationEntry> outEntries = [];

            if (File.Exists(sourceEnglishPath))
            {
                LocalizationDocument origDoc = _format.Parse(File.ReadAllBytes(sourceEnglishPath), relPath);
                HashSet<string> replacedKeys = new(StringComparer.Ordinal);

                foreach (LocalizationEntry orig in origDoc.Entries)
                {
                    if (translatedMap.TryGetValue(orig.Key, out BatchItem? replacement))
                    {
                        outEntries.Add(orig with { Value = replacement.TranslatedText! });
                        replacedKeys.Add(orig.Key);
                        entriesApplied++;
                    }
                    else
                    {
                        outEntries.Add(orig);
                    }
                }

                // Append any keys that came from l_simp_chinese but were missing in l_english
                foreach ((string key, BatchItem extra) in translatedMap)
                {
                    if (!replacedKeys.Contains(key))
                    {
                        outEntries.Add(new LocalizationEntry(key, extra.Version ?? 0, extra.TranslatedText!));
                        entriesApplied++;
                    }
                }
            }
            else
            {
                if (manifest is not null
                    && manifest.PassThroughByTargetFile.TryGetValue(relPath, out List<PassThroughEntry>? passEntries))
                {
                    foreach (PassThroughEntry p in passEntries)
                    {
                        outEntries.Add(new LocalizationEntry(p.Key, p.Version ?? 0, p.Value));
                    }
                }

                foreach (BatchItem item in translatedMap.Values)
                {
                    outEntries.Add(new LocalizationEntry(item.Key, item.Version ?? 0, item.TranslatedText!));
                    entriesApplied++;
                }
            }

            if (outEntries.Count == 0)
            {
                continue;
            }

            LocalizationDocument outDoc = new("l_english", outEntries, HasUtf8Bom: true, relPath);
            string destFile = Path.Combine(submodDir, relPath.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(destFile)!);
            File.WriteAllBytes(destFile, _format.Serialize(outDoc));
            filesWritten++;
        }

        string internalDescriptor = BuildDescriptorContent(displayName, originalModName, supportedVersion, includePath: false, folderName);
        File.WriteAllText(Path.Combine(submodDir, "descriptor.mod"), internalDescriptor, Utf8WithoutBom);

        string outerModPath = Path.Combine(fullOutputRoot, $"{folderName}.mod");
        string outerDescriptor = BuildDescriptorContent(displayName, originalModName, supportedVersion, includePath: true, folderName);
        File.WriteAllText(outerModPath, outerDescriptor, Utf8WithoutBom);

        return new SubmodBuildResult(submodDir, outerModPath, displayName, filesWritten, entriesApplied);
    }

    private static (string Name, string SupportedVersion) ReadOriginalDescriptor(string modRootPath)
    {
        string fallbackName = new DirectoryInfo(modRootPath).Name;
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
