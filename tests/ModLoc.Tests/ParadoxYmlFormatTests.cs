using System.Text;
using ModLoc.Core.Formats;
using ModLoc.Core.Models;

namespace ModLoc.Tests;

public sealed class ParadoxYmlFormatTests
{
    [Fact]
    public void Parse_DetectsBomPresenceAndParsesClausewitzEntries()
    {
        ParadoxYmlFormat format = new();
        string content = """
            l_english:
             # Comment line
             key_with_version:0 "Hello $NAME$" # trailing comment
             key_no_version: "Plain text"
             key_version_one:1 "Line1\nLine2"
             key_inner_quote:0 "He said "hi" to [Root.GetName]"
            """;

        byte[] withBom = [0xEF, 0xBB, 0xBF, .. Encoding.UTF8.GetBytes(content)];
        LocalizationDocument docBom = format.Parse(withBom, "localisation/english/test_l_english.yml");

        Assert.True(docBom.HasUtf8Bom);
        Assert.Equal("l_english", docBom.Header);
        Assert.Equal(4, docBom.Entries.Count);

        Assert.Equal("key_with_version", docBom.Entries[0].Key);
        Assert.Equal(0, docBom.Entries[0].Version);
        Assert.Equal("Hello $NAME$", docBom.Entries[0].Value);
        Assert.Equal("# trailing comment", docBom.Entries[0].Comment);

        Assert.Equal("key_no_version", docBom.Entries[1].Key);
        Assert.Null(docBom.Entries[1].Version);
        Assert.Equal("Plain text", docBom.Entries[1].Value);

        Assert.Equal(1, docBom.Entries[2].Version);
        Assert.Equal(@"Line1\nLine2", docBom.Entries[2].Value);

        Assert.Equal("He said \"hi\" to [Root.GetName]", docBom.Entries[3].Value);

        byte[] withoutBom = Encoding.UTF8.GetBytes(content);
        LocalizationDocument docNoBom = format.Parse(withoutBom);
        Assert.False(docNoBom.HasUtf8Bom);
    }

    [Fact]
    public void Serialize_AlwaysEmitsUtf8BomAndCrlfAndEscapesQuotes()
    {
        ParadoxYmlFormat format = new();
        LocalizationDocument doc = new(
            "l_english",
            [
                new LocalizationEntry("greeting", 0, "Hello \"World\"\nWelcome"),
                new LocalizationEntry("no_ver", null, "Simple")
            ],
            HasUtf8Bom: false);

        byte[] bytes = format.Serialize(doc);

        Assert.True(bytes.Length > 3);
        Assert.Equal(0xEF, bytes[0]);
        Assert.Equal(0xBB, bytes[1]);
        Assert.Equal(0xBF, bytes[2]);

        string text = Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3);
        Assert.Contains("l_english:\r\n", text);
        Assert.Contains(" greeting:0 \"Hello \\\"World\\\"\\nWelcome\"\r\n", text);
        Assert.Contains(" no_ver: \"Simple\"\r\n", text);
        Assert.DoesNotContain("\r\n\r\n", text);
    }

    [Fact]
    public void JsonFlatFormat_RoundTripsEntries()
    {
        JsonFlatFormat format = new();
        LocalizationDocument original = new(
            "json",
            [
                new LocalizationEntry("ui.start", null, "Start Game"),
                new LocalizationEntry("ui.quit", null, "Quit")
            ],
            HasUtf8Bom: false);

        byte[] serialized = format.Serialize(original);
        LocalizationDocument parsed = format.Parse(serialized, "ui.json");

        Assert.Equal(2, parsed.Entries.Count);
        Assert.Equal("Start Game", parsed.Entries[0].Value);
        Assert.Equal("Quit", parsed.Entries[1].Value);
    }
}
