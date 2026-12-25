using System.Text.Json;
using System.Text.Json.Nodes;
using Detective.Core.Model;

namespace Detective.Core.Infrastructure;

/// <summary>
/// Loads (and, on first run, scaffolds) the configuration of a repository. The
/// scopes default to the directories that contain a <c>.csproj</c> — i.e. the
/// projects/modules — and to the modules of Angular code.
/// </summary>
public static class ConfigService
{
    // Written by the TypeScript version when it analyzes the same repository.
    private const string TypeScriptConfig = ".detective/config.json";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
    };
    private static readonly JsonNodeOptions NodeOptions = new() { PropertyNameCaseInsensitive = true };

    // Requests load the config in parallel, while another one may be saving it.
    private static readonly object FileAccess = new();

    public static Config LoadOrCreate(string repoPath, string configPath)
    {
        lock (FileAccess)
        {
            if (!File.Exists(configPath))
            {
                try { Save(CreateDefault(repoPath), configPath); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException && File.Exists(configPath))
                {
                    // Another process created it at the same time.
                }
            }

            var json = File.ReadAllText(configPath);
            var config = Read(json, configPath);
            // A file under version control may hold just the rules: a list of modules would become outdated there.
            if (JsonNode.Parse(json, NodeOptions)?["scopes"] == null) config.Scopes = DetectScopes(repoPath);
            if (config.Filter.Files.Count == 0) config.Filter.Files = DetectFiles(repoPath);
            config.Scopes.Sort(StringComparer.Ordinal);
            return config;
        }
    }

    public static void Save(Config config, string configPath)
    {
        lock (FileAccess) AtomicFile.Write(configPath, JsonSerializer.Serialize(config, JsonOptions));
    }

    /// <summary>A configuration someone else is responsible for; null if it is missing or invalid.</summary>
    public static Config? TryRead(string configPath)
    {
        try { return File.Exists(configPath) ? Read(File.ReadAllText(configPath), configPath) : null; }
        catch (InvalidDataException) { return null; }
    }

    private static Config Read(string json, string configPath)
    {
        try
        {
            return JsonSerializer.Deserialize<Config>(json, JsonOptions) ?? new Config();
        }
        catch (JsonException e)
        {
            throw new InvalidDataException($"{configPath} is not a valid configuration: {e.Message}", e);
        }
    }

    private static Config CreateDefault(string repoPath)
    {
        // In a repository with Angular and .NET code both versions share the people, but not
        // the modules: the TypeScript version knows only those of one language.
        var shared = TryRead(Path.Combine(repoPath, TypeScriptConfig));
        return new Config
        {
            Scopes = DetectScopes(repoPath),
            Filter = new Filter
            {
                Files = DetectFiles(repoPath),
                Logs = shared?.Filter.Logs ?? new List<string>(),
            },
            Teams = shared?.Teams ?? new Dictionary<string, List<string>>
            {
                ["example-team-a"] = new() { "John Doe", "Jane Doe" },
                ["example-team-b"] = new() { "Max Muster", "Susi Sorglos" },
            },
            Aliases = shared?.Aliases ?? new Dictionary<string, string>(),
        };
    }

    /// <summary>
    /// Modules = folders containing a .csproj; <c>.</c> is the repository root. When there is none
    /// below the root, the top-level folders are the modules, and <c>.</c> has the files next to them.
    /// Those of Angular code come on top.
    /// </summary>
    public static List<string> DetectScopes(string repoPath)
    {
        var scopes = SourceFiles.Find(repoPath, ".csproj").Select(PathUtils.Dirname).ToHashSet();
        if (scopes.All(scope => scope == "."))
            scopes = SourceFiles.Find(repoPath, ".cs")
                .Select(file => file.IndexOf('/') is > 0 and var end ? file[..end] : ".")
                .ToHashSet();
        return scopes.Union(AngularModules.Find(repoPath)).Order(StringComparer.Ordinal).ToList();
    }

    /// <summary>The file filter for the languages of the modules.</summary>
    private static List<string> DetectFiles(string repoPath) => AngularModules.Find(repoPath).Count > 0
        ? new List<string> { "**/*.cs", "**/*.ts", "!**/obj/**", "!**/bin/**", "!**/dist/**" }
        : new List<string> { "**/*.cs", "!**/obj/**", "!**/bin/**" };
}
