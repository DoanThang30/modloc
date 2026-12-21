using ModLoc.Core.Models;

namespace ModLoc.Core.Abstractions;

public interface ILocalizationFormat
{
    string FormatId { get; }
    bool CanHandle(string filePath);
    LocalizationDocument Parse(byte[] rawBytes, string relativePath = "");
    byte[] Serialize(LocalizationDocument document);
}
