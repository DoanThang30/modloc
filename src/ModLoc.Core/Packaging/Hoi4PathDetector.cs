namespace ModLoc.Core.Packaging;

public static class Hoi4PathDetector
{
    public static string GetDefaultUserDataDirectory()
    {
        if (OperatingSystem.IsWindows())
        {
            return Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
                "Paradox Interactive",
                "Hearts of Iron IV");
        }

        if (OperatingSystem.IsMacOS())
        {
            return Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                "Documents",
                "Paradox Interactive",
                "Hearts of Iron IV");
        }

        return Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            ".local",
            "share",
            "Paradox Interactive",
            "Hearts of Iron IV");
    }

    public static string GetDefaultModDirectory()
        => Path.Combine(GetDefaultUserDataDirectory(), "mod");

    public static string? DetectExistingModDirectory()
    {
        string candidate = GetDefaultModDirectory();
        return Directory.Exists(candidate) ? candidate : null;
    }
}
