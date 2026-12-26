using System.IO.Compression;
using ModLoc.Core.Pipeline;

namespace ModLoc.Tests;

public sealed class ModInputResolverTests : IDisposable
{
    private readonly string _tempRoot;

    public ModInputResolverTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), $"modloc_resolver_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempRoot);
    }

    [Fact]
    public void NormalizeUserInputPath_StripsQuotesAndPowerShellCallOperator()
    {
        Assert.Equal(@"C:\Mods\MyMod", ModInputResolver.NormalizeUserInputPath("  \"C:\\Mods\\MyMod\"  "));
        Assert.Equal(@"C:\Mods\MyMod", ModInputResolver.NormalizeUserInputPath("& 'C:\\Mods\\MyMod'"));
        Assert.Equal(@"C:\Mods\MyMod", ModInputResolver.NormalizeUserInputPath(@"C:\Mods\MyMod"));
    }

    [Fact]
    public void Resolve_Directory_UnwrapsSingleNestedModDirectory()
    {
        string outer = Path.Combine(_tempRoot, "outer_wrapper");
        string inner = Path.Combine(outer, "actual_mod");
        Directory.CreateDirectory(Path.Combine(inner, "localisation", "english"));
        File.WriteAllText(Path.Combine(inner, "descriptor.mod"), "name=\"Wrapped Mod\"");

        using ModInputResolution resolved = ModInputResolver.Resolve(outer);

        Assert.Equal(ModInputKind.Directory, resolved.InputKind);
        Assert.True(resolved.CanApplyInPlace);
        Assert.False(resolved.IsTemporaryExtraction);
        Assert.Equal(Path.GetFullPath(inner), resolved.ResolvedModRoot);
    }

    [Fact]
    public void Resolve_ZipArchive_UnwrapsIgnoresMacOsxAndCleansUpOnDispose()
    {
        string zipPath = Path.Combine(_tempRoot, "demo_mod.zip");
        using (ZipArchive archive = ZipFile.Open(zipPath, ZipArchiveMode.Create))
        {
            archive.CreateEntry("__MACOSX/ignored");
            ZipArchiveEntry desc = archive.CreateEntry("DemoMod/descriptor.mod");
            using (StreamWriter w = new(desc.Open()))
            {
                w.Write("name=\"Zip Demo\"");
            }

            ZipArchiveEntry yml = archive.CreateEntry("DemoMod/localisation/english/demo_l_english.yml");
            using (StreamWriter w = new(yml.Open()))
            {
                w.Write("l_english:\r\n");
            }
        }

        string extractedRoot;
        using (ModInputResolution resolved = ModInputResolver.Resolve(zipPath))
        {
            Assert.Equal(ModInputKind.ZipArchive, resolved.InputKind);
            Assert.True(resolved.IsTemporaryExtraction);
            Assert.False(resolved.CanApplyInPlace);
            extractedRoot = resolved.ResolvedModRoot;
            Assert.True(File.Exists(Path.Combine(extractedRoot, "descriptor.mod")));
        }

        Assert.False(Directory.Exists(extractedRoot));
    }

    [Fact]
    public void Resolve_ZipArchive_RejectsZipSlipTraversal()
    {
        string zipPath = Path.Combine(_tempRoot, "evil.zip");
        using (ZipArchive archive = ZipFile.Open(zipPath, ZipArchiveMode.Create))
        {
            ZipArchiveEntry entry = archive.CreateEntry("../escape.txt");
            using StreamWriter w = new(entry.Open());
            w.Write("boom");
        }

        Assert.Throws<InvalidDataException>(() => ModInputResolver.Resolve(zipPath));
    }

    [Fact]
    public void Resolve_ModFile_HandlesRelativePathAbsolutePathArchiveAndDescriptor()
    {
        string hoi4Dir = Path.Combine(_tempRoot, "HOI4");
        string modDir = Path.Combine(hoi4Dir, "mod");
        string targetMod = Path.Combine(modDir, "my_mod");
        Directory.CreateDirectory(Path.Combine(targetMod, "localisation"));

        // 1. Relative path="mod/my_mod"
        string relModFile = Path.Combine(modDir, "my_mod.mod");
        File.WriteAllText(relModFile, "name=\"Relative Mod\"\npath=\"mod/my_mod\"\n");
        using (ModInputResolution r1 = ModInputResolver.Resolve(relModFile, hoi4Dir))
        {
            Assert.Equal(ModInputKind.ModFile, r1.InputKind);
            Assert.Equal("Relative Mod", r1.ModDisplayNameOverride);
            Assert.Equal(Path.GetFullPath(targetMod), r1.ResolvedModRoot);
            Assert.True(r1.CanApplyInPlace);
        }

        // 2. Absolute path="..."
        string absModFile = Path.Combine(_tempRoot, "abs.mod");
        string escapedPath = targetMod.Replace('\\', '/');
        File.WriteAllText(absModFile, $"name=\"Absolute Mod\"\npath=\"{escapedPath}\"\n");
        using (ModInputResolution r2 = ModInputResolver.Resolve(absModFile, hoi4Dir))
        {
            Assert.Equal("Absolute Mod", r2.ModDisplayNameOverride);
            Assert.Equal(Path.GetFullPath(targetMod), r2.ResolvedModRoot);
            Assert.True(r2.CanApplyInPlace);
        }

        // 3. archive="mod/archived.zip"
        string archiveZip = Path.Combine(modDir, "archived.zip");
        using (ZipArchive zip = ZipFile.Open(archiveZip, ZipArchiveMode.Create))
        {
            ZipArchiveEntry e = zip.CreateEntry("descriptor.mod");
            using StreamWriter w = new(e.Open());
            w.Write("name=\"Archive Inside\"");
        }

        string archiveModFile = Path.Combine(modDir, "archived.mod");
        File.WriteAllText(archiveModFile, "name=\"Archive Mod\"\narchive=\"mod/archived.zip\"\n");
        using (ModInputResolution r3 = ModInputResolver.Resolve(archiveModFile, hoi4Dir))
        {
            Assert.Equal("Archive Mod", r3.ModDisplayNameOverride);
            Assert.True(r3.IsTemporaryExtraction);
            Assert.False(r3.CanApplyInPlace);
            Assert.True(File.Exists(Path.Combine(r3.ResolvedModRoot, "descriptor.mod")));
        }

        // 4. In-folder descriptor.mod (no path= or archive=)
        string descriptorFile = Path.Combine(targetMod, "descriptor.mod");
        File.WriteAllText(descriptorFile, "name=\"Descriptor Only\"\n");
        using (ModInputResolution r4 = ModInputResolver.Resolve(descriptorFile, hoi4Dir))
        {
            Assert.Equal("Descriptor Only", r4.ModDisplayNameOverride);
            Assert.Equal(Path.GetFullPath(targetMod), r4.ResolvedModRoot);
            Assert.True(r4.CanApplyInPlace);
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
