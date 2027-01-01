using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization.Metadata;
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
        RespectNullableAnnotations = true, // a rule needs both of its folders
        TypeInfoResolver = new DefaultJsonTypeInfoResolver { Modifiers = { IgnoreNull } },
    };
    private static readonly JsonNodeOptions NodeOptions = new() { PropertyNameCaseInsensitive = true };

    // Requests load the config in parallel, while another one may be saving it.
    private static readonly object FileAccess = new();

    /// <param name="create">Whether to write the default configuration into the file if it is missing.</param>
    public static Config Load(string repoPath, string configPath, bool create = true)
    {
        string json;
        lock (FileAccess)
        {
            if (!File.Exists(configPath))
            {
                if (!create) return CreateDefault(repoPath);
                try { Save(CreateDefault(repoPath), configPath); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException && File.Exists(configPath))
                {
                    // Another process created it at the same time.
                }
            }

            json = File.ReadAllText(configPath);
        }

        var config = Read(json, configPath);
        Complete(config, repoPath, hasScopes: JsonNode.Parse(json, NodeOptions)?["scopes"] != null);
        config.Scopes.Sort(StringComparer.Ordinal);
        return config;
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
        var config = new Config
        {
            Filter = new Filter { Logs = shared?.Filter.Logs ?? new List<string>() },
            Teams = shared?.Teams ?? new Dictionary<string, List<string>>
            {
                ["example-team-a"] = new() { "John Doe", "Jane Doe" },
                ["example-team-b"] = new() { "Max Muster", "Susi Sorglos" },
            },
            Aliases = shared?.Aliases ?? new Dictionary<string, string>(),
        };
        Complete(config, repoPath, hasScopes: false);
        return config;
    }

    /// <summary>
    /// Detects what is not in the file. One under version control may hold just the rules, because a list
    /// of modules would become outdated there.
    /// </summary>
    private static void Complete(Config config, string repoPath, bool hasScopes)
    {
        var hasFiles = config.Filter.Files.Count > 0;
        if (hasScopes && hasFiles) return;
        var angular = AngularModules.Find(repoPath, new GlobMatcher(hasFiles ? config.Filter.Files : FilesFor(withAngular: true)).IsMatch);
        if (!hasScopes) config.Scopes = DetectScopes(repoPath, angular);
        if (!hasFiles) config.Filter.Files = FilesFor(withAngular: angular.Exists(module => config.Scopes.Exists(scope => Overlap(module, scope))));
    }

    /// <summary>
    /// Modules = folders containing a .csproj; <c>.</c> is the repository root. When there is none
    /// below the root, the top-level folders are the modules, and <c>.</c> has the files next to them.
    /// Those of Angular code come on top.
    /// </summary>
    public static List<string> DetectScopes(string repoPath) =>
        DetectScopes(repoPath, AngularModules.Find(repoPath, new GlobMatcher(FilesFor(withAngular: true)).IsMatch));

    private static List<string> DetectScopes(string repoPath, List<string> angular)
    {
        var scopes = SourceFiles.Find(repoPath, ".csproj").Select(PathUtils.Dirname).ToHashSet();
        if (scopes.All(scope => scope == "."))
            scopes = SourceFiles.Find(repoPath, ".cs")
                .Select(file => file.IndexOf('/') is > 0 and var end ? file[..end] : ".")
                .ToHashSet();
        return scopes.Union(angular).Order(StringComparer.Ordinal).ToList();
    }

    /// <summary>Whether one of the folders is in the other one, or both are the same.</summary>
    private static bool Overlap(string one, string other)
    {
        var (first, second) = (PathUtils.NormalizeFolder(one), PathUtils.NormalizeFolder(other));
        return first.StartsWith(second, StringComparison.Ordinal) || second.StartsWith(first, StringComparison.Ordinal);
    }

    /// <summary>The file filter for the languages of the modules.</summary>
    private static List<string> FilesFor(bool withAngular) => withAngular
        ? new List<string> { "**/*.cs", "**/*.ts", "!**/obj/**", "!**/bin/**", "!**/dist/**" }
        : new List<string> { "**/*.cs", "!**/obj/**", "!**/bin/**" };

    /// <summary>For everything that has a default, <c>null</c> is the same as leaving it out.</summary>
    private static void IgnoreNull(JsonTypeInfo type)
    {
        foreach (var property in type.Properties.Where(property => !property.IsRequired))
        {
            if (property.Set is not { } set) continue;
            property.IsSetNullable = property.IsGetNullable = true;
            property.Set = (target, value) => { if (value != null) set(target, value); };
        }
    }
}
