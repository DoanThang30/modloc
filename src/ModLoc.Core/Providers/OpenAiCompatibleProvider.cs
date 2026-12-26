using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using ModLoc.Core.Abstractions;
using ModLoc.Core.Models;

namespace ModLoc.Core.Providers;

public sealed class OpenAiProviderOptions
{
    public required string BaseUrl { get; init; }
    public required string Model { get; init; }
    public string? ApiKey { get; init; }
    public double Temperature { get; init; } = 0.2;
}

public sealed class OpenAiCompatibleProvider : ITranslationProvider
{
    private readonly HttpClient _httpClient;
    private readonly OpenAiProviderOptions _options;

    public OpenAiCompatibleProvider(HttpClient httpClient, OpenAiProviderOptions options)
    {
        _httpClient = httpClient ?? throw new ArgumentNullException(nameof(httpClient));
        _options = options ?? throw new ArgumentNullException(nameof(options));
    }

    public string ProviderName => $"openai-compatible:{_options.Model}";

    public async Task<IReadOnlyDictionary<string, string>> TranslateBatchAsync(
        IReadOnlyList<TranslationPromptItem> items,
        IReadOnlyDictionary<string, string> matchedGlossary,
        CancellationToken cancellationToken = default)
    {
        string trimmedBase = _options.BaseUrl.TrimEnd('/');
        string endpoint = trimmedBase.EndsWith("/chat/completions", StringComparison.OrdinalIgnoreCase)
            ? trimmedBase
            : $"{trimmedBase}/chat/completions";

        string systemPrompt = """
            You are a game localization translator for Paradox Interactive / Hearts of Iron IV mods.
            Translate Simplified Chinese entries into clear, natural English.
            Strict rules:
            1. Preserve every protected game token EXACTLY as written: $VAR$, $VAR|+=2%$, [Root.GetName], §Y, §G, §R, §!, £icon, @TAG, and escaped \n.
            2. Do not insert raw newline characters inside translated string values; use escaped \n instead.
            3. Follow the provided glossary strictly whenever a source term appears.
            4. If an item includes retryFeedback, fix every reported issue in your revised translation.
            5. Output ONLY valid JSON matching: {"translations":{"<id>":"<english translation>"}}.
            """;

        var userPayload = new
        {
            glossary = matchedGlossary,
            items = items.Select(i => new
            {
                id = i.Id,
                key = i.Key,
                text = i.SourceText,
                retryFeedback = i.RetryFeedback
            })
        };

        var requestBody = new
        {
            model = _options.Model,
            temperature = _options.Temperature,
            response_format = new { type = "json_object" },
            messages = new object[]
            {
                new { role = "system", content = systemPrompt },
                new { role = "user", content = JsonSerializer.Serialize(userPayload) }
            }
        };

        using HttpRequestMessage req = new(HttpMethod.Post, endpoint)
        {
            Content = new StringContent(JsonSerializer.Serialize(requestBody), Encoding.UTF8, "application/json")
        };

        if (!string.IsNullOrWhiteSpace(_options.ApiKey))
        {
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _options.ApiKey.Trim());
        }

        using HttpResponseMessage response = await _httpClient.SendAsync(req, cancellationToken);
        string responseText = await response.Content.ReadAsStringAsync(cancellationToken);

        if (!response.IsSuccessStatusCode)
        {
            string hint = response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden
                ? " Check your API key or run 'modloc setup' to reconfigure."
                : string.Empty;
            throw new InvalidOperationException(
                $"Translation API returned HTTP {(int)response.StatusCode}: {responseText}{hint}");
        }

        using JsonDocument doc = JsonDocument.Parse(responseText);
        string content = doc.RootElement
            .GetProperty("choices")[0]
            .GetProperty("message")
            .GetProperty("content")
            .GetString() ?? "{}";

        string cleanedJson = StripCodeFence(content);
        using JsonDocument parsed = JsonDocument.Parse(cleanedJson);

        Dictionary<string, string> translations = new(StringComparer.Ordinal);
        JsonElement container = parsed.RootElement.TryGetProperty("translations", out JsonElement nested)
            ? nested
            : parsed.RootElement;

        if (container.ValueKind == JsonValueKind.Object)
        {
            foreach (JsonProperty prop in container.EnumerateObject())
            {
                if (prop.Value.ValueKind == JsonValueKind.String)
                {
                    translations[prop.Name] = prop.Value.GetString() ?? string.Empty;
                }
            }
        }

        return translations;
    }

    private static string StripCodeFence(string content)
    {
        string trimmed = content.Trim();
        if (!trimmed.StartsWith("```", StringComparison.Ordinal))
        {
            return trimmed;
        }

        int firstNewline = trimmed.IndexOf('\n');
        int lastFence = trimmed.LastIndexOf("```", StringComparison.Ordinal);
        if (firstNewline > 0 && lastFence > firstNewline)
        {
            return trimmed[(firstNewline + 1)..lastFence].Trim();
        }

        return trimmed;
    }
}
