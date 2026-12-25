using System.Text.Json;

namespace Detective.Core.Infrastructure;

/// <summary>
/// Reads files like <c>tsconfig.json</c>, which may hold comments and trailing commas. What is
/// missing or has another type than expected is null, as the files belong to someone else.
/// </summary>
internal static class JsonFile
{
    private static readonly JsonDocumentOptions Options = new() { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };

    public static JsonElement? Read(string path)
    {
        try { return JsonDocument.Parse(File.ReadAllText(path), Options).RootElement; }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException) { return null; }
    }

    public static JsonElement? Get(this JsonElement? json, string name) =>
        json is { ValueKind: JsonValueKind.Object } value && value.TryGetProperty(name, out var property) ? property : null;

    public static string? Text(this JsonElement? json, string name) => json.Get(name).Text();

    public static string? Text(this JsonElement? json) => json is { ValueKind: JsonValueKind.String } value ? value.GetString() : null;

    public static IEnumerable<JsonProperty> Properties(this JsonElement? json) =>
        json is { ValueKind: JsonValueKind.Object } value ? value.EnumerateObject() : Enumerable.Empty<JsonProperty>();

    public static IEnumerable<JsonElement> Items(this JsonElement? json) =>
        json is { ValueKind: JsonValueKind.Array } value ? value.EnumerateArray() : Enumerable.Empty<JsonElement>();
}
