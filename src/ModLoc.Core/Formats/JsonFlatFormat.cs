using System.Text;
using System.Text.Json;
using ModLoc.Core.Abstractions;
using ModLoc.Core.Models;

namespace ModLoc.Core.Formats;

public sealed class JsonFlatFormat : ILocalizationFormat
{
    private static readonly JsonSerializerOptions WriteOptions = new()
    {
        WriteIndented = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    public string FormatId => "json-flat";

    public bool CanHandle(string filePath)
        => Path.GetExtension(filePath).Equals(".json", StringComparison.OrdinalIgnoreCase);

    public LocalizationDocument Parse(byte[] rawBytes, string relativePath = "")
    {
        bool hasBom = rawBytes.Length >= 3
            && rawBytes[0] == 0xEF
            && rawBytes[1] == 0xBB
            && rawBytes[2] == 0xBF;

        string json = Encoding.UTF8.GetString(rawBytes, hasBom ? 3 : 0, rawBytes.Length - (hasBom ? 3 : 0));
        Dictionary<string, string> dict = JsonSerializer.Deserialize<Dictionary<string, string>>(json) ?? [];

        List<LocalizationEntry> entries = dict
            .Select((kvp, index) => new LocalizationEntry(kvp.Key, null, kvp.Value, LineNumber: index + 1))
            .ToList();

        return new LocalizationDocument("json", entries, hasBom, relativePath);
    }

    public byte[] Serialize(LocalizationDocument document)
    {
        Dictionary<string, string> dict = new(StringComparer.Ordinal);
        foreach (LocalizationEntry entry in document.Entries)
        {
            dict[entry.Key] = entry.Value;
        }

        string json = JsonSerializer.Serialize(dict, WriteOptions);
        return Encoding.UTF8.GetBytes(json);
    }
}
