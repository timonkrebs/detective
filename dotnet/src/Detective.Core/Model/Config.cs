using System.Text.Json;
using System.Text.Json.Serialization;

namespace Detective.Core.Model;

/// <summary>
/// Persisted analysis configuration (<c>.detective/dotnet/config.json</c>). Mirrors
/// the original TypeScript <c>Config</c> type. The <see cref="Scopes"/> are typically the
/// directories that contain a <c>.csproj</c> and the modules of an Angular application.
/// </summary>
public sealed class Config
{
    /// <summary>Module folders (relative, forward-slash). The analysis dimensions.</summary>
    [JsonPropertyName("scopes")]
    public List<string> Scopes { get; set; } = new();

    /// <summary>Optional grouping label per scope (parallel to <see cref="Scopes"/>).</summary>
    [JsonPropertyName("groups")]
    public List<string> Groups { get; set; } = new();

    [JsonPropertyName("filter")]
    public Filter Filter { get; set; } = new();

    /// <summary>Team name -&gt; member display names, used for team alignment.</summary>
    [JsonPropertyName("teams")]
    public Dictionary<string, List<string>> Teams { get; set; } = new();

    /// <summary>Maps alternate git author names onto a canonical display name.</summary>
    [JsonPropertyName("aliases")]
    public Dictionary<string, string> Aliases { get; set; } = new();

    /// <summary>Optional entry-point globs (reserved; auto-detection is used otherwise).</summary>
    [JsonPropertyName("entries")]
    public List<string> Entries { get; set; } = new();

    /// <summary>Dependencies that must not be added, see <c>DetectiveEngine.Check</c>.</summary>
    [JsonPropertyName("forbidden")]
    public List<DependencyRule> Forbidden { get; set; } = new();

    /// <summary>Settings only a client knows (e.g. the Angular app's <c>focus</c>), kept when saving.</summary>
    [JsonExtensionData]
    public Dictionary<string, JsonElement>? ClientSettings { get; set; }
}

/// <summary>
/// No file below the folder <see cref="From"/> may use one below <see cref="To"/>. Both can stand for
/// several folders (<c>src/*</c>), or for everything outside of a folder (<c>!src/Core</c>).
/// </summary>
public sealed record DependencyRule(
    [property: JsonPropertyName("from"), JsonRequired] string From,
    [property: JsonPropertyName("to"), JsonRequired] string To)
{
    public override string ToString() => $"{From} -> {To}";
}

public sealed class Filter
{
    /// <summary>Commit-message substrings; matching commits are skipped.</summary>
    [JsonPropertyName("logs")]
    public List<string> Logs { get; set; } = new();

    /// <summary>File globs to include/exclude (e.g. <c>**/*.cs</c>, <c>!**/*.g.cs</c>).</summary>
    [JsonPropertyName("files")]
    public List<string> Files { get; set; } = new();
}
