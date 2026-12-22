using System.Text.Json;
using Detective.Core.Model;

namespace Detective.Core.Infrastructure;

/// <summary>
/// Loads (and, on first run, scaffolds) the configuration of a repository. The
/// scopes default to the directories that contain a <c>.csproj</c> — i.e. the
/// projects/modules — mirroring how the original tool inferred modules from an
/// Nx/TypeScript workspace.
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

            var config = Read(configPath);
            config.Scopes.Sort(StringComparer.Ordinal);
            return config;
        }
    }

    public static void Save(Config config, string configPath)
    {
        lock (FileAccess) AtomicFile.Write(configPath, JsonSerializer.Serialize(config, JsonOptions));
    }

    private static Config Read(string configPath)
    {
        try
        {
            return JsonSerializer.Deserialize<Config>(File.ReadAllText(configPath), JsonOptions) ?? new Config();
        }
        catch (JsonException e)
        {
            throw new InvalidDataException($"{configPath} is not a valid configuration: {e.Message}", e);
        }
    }

    private static Config CreateDefault(string repoPath)
    {
        var shared = ReadTypeScriptConfig(repoPath);
        return new Config
        {
            Scopes = DetectScopes(repoPath),
            Filter = new Filter
            {
                Files = new List<string> { "**/*.cs", "!**/obj/**", "!**/bin/**" },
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
    /// In a repository with Angular and .NET code both versions share the people, but
    /// not the modules: scopes and file filters of one make no sense for the other.
    /// </summary>
    private static Config? ReadTypeScriptConfig(string repoPath)
    {
        var path = Path.Combine(repoPath, TypeScriptConfig);
        try { return File.Exists(path) ? Read(path) : null; }
        catch (InvalidDataException) { return null; }
    }

    /// <summary>Modules = folders containing a .csproj (fallback: top-level folders).</summary>
    public static List<string> DetectScopes(string repoPath)
    {
        var scopes = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var csproj in SourceFiles.Find(repoPath, ".csproj"))
        {
            var dir = PathUtils.Dirname(csproj);
            if (dir != ".") scopes.Add(dir);
        }

        if (scopes.Count == 0)
        {
            foreach (var dir in Directory.EnumerateDirectories(repoPath))
            {
                var name = Path.GetFileName(dir);
                if (!SourceFiles.IsIgnored(name)) scopes.Add(name);
            }
        }

        return scopes.ToList();
    }
}
