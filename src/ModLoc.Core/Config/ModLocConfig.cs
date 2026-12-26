using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ModLoc.Core.Packaging;
using ModLoc.Core.Pipeline;

namespace ModLoc.Core.Config;

public enum OutputMode
{
    Submod,
    InPlace
}

public sealed record ProviderPreset(
    string Id,
    string DisplayName,
    string DefaultBaseUrl,
    string DefaultModel,
    bool RequiresApiKey,
    string Description);

public static class ProviderPresets
{
    public static readonly IReadOnlyList<ProviderPreset> All =
    [
        new(
            "openai",
            "OpenAI",
            "https://api.openai.com/v1",
            "gpt-4o-mini",
            RequiresApiKey: true,
            "Fast and affordable cloud translation via OpenAI API."),
        new(
            "gemini",
            "Google Gemini",
            "https://generativelanguage.googleapis.com/v1beta/openai",
            "gemini-2.5-flash",
            RequiresApiKey: true,
            "Google Gemini OpenAI-compatible endpoint."),
        new(
            "deepseek",
            "DeepSeek",
            "https://api.deepseek.com/v1",
            "deepseek-chat",
            RequiresApiKey: true,
            "Strong Chinese-to-English quality via DeepSeek API."),
        new(
            "ollama",
            "Ollama (Local / Free)",
            "http://localhost:11434/v1",
            "qwen2.5:14b",
            RequiresApiKey: false,
            "Runs completely offline on your machine via Ollama (no API key needed)."),
        new(
            "custom",
            "Custom OpenAI-Compatible",
            string.Empty,
            string.Empty,
            RequiresApiKey: false,
            "Any self-hosted or third-party /chat/completions endpoint.")
    ];

    public static ProviderPreset? FindById(string? id)
    {
        if (string.IsNullOrWhiteSpace(id))
        {
            return null;
        }

        return All.FirstOrDefault(p => p.Id.Equals(id.Trim(), StringComparison.OrdinalIgnoreCase));
    }
}

public sealed class ModLocConfig
{
    public string ProviderPreset { get; set; } = "openai";
    public string BaseUrl { get; set; } = "https://api.openai.com/v1";
    public string Model { get; set; } = "gpt-4o-mini";
    public string? ApiKey { get; set; }
    public OutputMode DefaultOutputMode { get; set; } = OutputMode.Submod;
    public string? DefaultHoi4ModDir { get; set; }
    public int BatchSize { get; set; } = 40;
    public int MaxRetries { get; set; } = 2;
}

public sealed class ConfigStore
{
    public static JsonSerializerOptions JsonOptions => BatchStore.JsonOptions;

    public string ConfigPath { get; }
    public string DataDirectory => Path.GetDirectoryName(ConfigPath) ?? GetDefaultDataDirectory();

    public ConfigStore(string? configPath = null)
    {
        ConfigPath = string.IsNullOrWhiteSpace(configPath)
            ? Path.Combine(GetDefaultDataDirectory(), "config.json")
            : Path.GetFullPath(configPath);
    }

    public static string GetDefaultDataDirectory()
    {
        string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        if (!string.IsNullOrWhiteSpace(appData))
        {
            return Path.Combine(appData, "modloc");
        }

        string userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return Path.Combine(userProfile, ".modloc");
    }

    public bool Exists() => File.Exists(ConfigPath);

    public ModLocConfig? Load()
    {
        if (!File.Exists(ConfigPath))
        {
            return null;
        }

        return JsonSerializer.Deserialize<ModLocConfig>(File.ReadAllText(ConfigPath), JsonOptions);
    }

    public void Save(ModLocConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);

        string? parentDir = Path.GetDirectoryName(ConfigPath);
        if (!string.IsNullOrWhiteSpace(parentDir))
        {
            Directory.CreateDirectory(parentDir);
        }

        string tmp = ConfigPath + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(config, JsonOptions), Encoding.UTF8);
        File.Move(tmp, ConfigPath, overwrite: true);

        if (!OperatingSystem.IsWindows())
        {
            try
            {
                File.SetUnixFileMode(ConfigPath, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            }
            catch
            {
                // Best effort on filesystems that do not support POSIX permissions.
            }
        }
    }

    public static string MaskApiKey(string? apiKey)
    {
        if (string.IsNullOrWhiteSpace(apiKey))
        {
            return "(none)";
        }

        string trimmed = apiKey.Trim();
        if (trimmed.Length <= 8)
        {
            return "****";
        }

        return $"{trimmed[..4]}...{trimmed[^4..]}";
    }

    public static string GetModWorkDirectory(string canonicalInputPath, string displayName, string? dataRoot = null)
    {
        string normalizedPath = Path.GetFullPath(canonicalInputPath).ToLowerInvariant();
        byte[] hashBytes = SHA256.HashData(Encoding.UTF8.GetBytes(normalizedPath));
        string shortHash = Convert.ToHexString(hashBytes).ToLowerInvariant()[..8];

        string sanitized = ModTextUtils.SanitizeIdentifier(displayName, "mod", maxLength: 48);
        string root = string.IsNullOrWhiteSpace(dataRoot) ? GetDefaultDataDirectory() : Path.GetFullPath(dataRoot);
        return Path.Combine(root, "work", $"{sanitized}_{shortHash}");
    }
}
