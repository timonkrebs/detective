using System.Collections.Concurrent;
using System.Text.Json;
using Detective.Core.Infrastructure;

namespace Detective.Core.TypeScript;

/// <summary>
/// Finds the file behind an import: next to the importing one, by the <c>paths</c> and the <c>baseUrl</c>
/// of a <c>tsconfig.json</c>, or in a package of the repository. Everything else is an npm package.
/// </summary>
internal sealed class ModuleResolver
{
    // The compiler takes the first of these that exists.
    private static readonly string[] Endings = { ".ts", ".d.ts", "/index.ts", "/index.d.ts", "" };

    private static readonly string[] PackageEntries = { "src/public-api", "src/public_api", "src/index", "public-api", "public_api", "index" };

    private readonly HashSet<string> _files;
    private readonly ILookup<string, PathMapping> _mappings;
    private readonly List<(string Name, string Folder)> _packages;
    private readonly ConcurrentDictionary<(string Folder, string Module), string?> _resolved = new();

    /// <param name="files">All TypeScript files of the repository.</param>
    /// <param name="jsonFiles">All JSON files; only the ones that configure TypeScript and packages are read.</param>
    public ModuleResolver(string repoPath, IEnumerable<string> files, IEnumerable<string> jsonFiles)
    {
        _files = files.ToHashSet(StringComparer.Ordinal);
        var configs = jsonFiles.ToLookup(file => Path.GetFileName(file) is var name && name.StartsWith("tsconfig", StringComparison.Ordinal) ? "tsconfig" : name);
        _mappings = configs["tsconfig"]
            .Select(file => new PathMapping(PathUtils.Dirname(file), Read(file).Get("compilerOptions")))
            .ToLookup(mapping => mapping.Folder);
        _packages = configs["package.json"]
            .Select(file => (Name: Read(file).Text("name") ?? string.Empty, Folder: PathUtils.Dirname(file)))
            .Where(package => package.Name.Length > 0)
            .ToList();

        JsonElement? Read(string file) => JsonFile.Read(Path.Combine(repoPath, file));
    }

    /// <summary>Null when the module is not part of the repository.</summary>
    public string? Resolve(string file, string module) => _resolved.GetOrAdd((PathUtils.Dirname(file), module), key =>
    {
        if (module.StartsWith('.')) return Find(key.Folder + "/" + module);
        var found = FindByConfiguration(key.Folder, module);
        // For a library, "paths" often lead to its compiled files, which may or may not be there.
        return found == null || PathUtils.IsDeclaration(found) ? FindInPackages(module) ?? found : found;
    });

    /// <summary>The closest configuration counts, but it often just extends one further up.</summary>
    private string? FindByConfiguration(string folder, string module) =>
        _mappings[folder].SelectMany(mapping => mapping.Targets(module)).Select(Find).FirstOrDefault(found => found != null)
        ?? (folder == "." ? null : FindByConfiguration(PathUtils.Dirname(folder), module));

    private string? FindInPackages(string module) => (
        from package in _packages
        where module == package.Name || module.StartsWith(package.Name + "/", StringComparison.Ordinal)
        let path = package.Folder + module[package.Name.Length..]
        from entry in PackageEntries.Append(string.Empty)
        let found = Find(path + "/" + entry)
        where found != null
        orderby PathUtils.IsDeclaration(found) // the compiled package has the same name
        select found).FirstOrDefault();

    private string? Find(string path)
    {
        path = PathUtils.Normalize(path);
        // Imports may name the compiled file.
        if (path.EndsWith(".js", StringComparison.Ordinal) && !_files.Contains(path + ".ts")) path = path[..^3];
        return Endings.Select(ending => (path + ending).TrimStart('/')).FirstOrDefault(_files.Contains); // the root has no name
    }

    /// <summary>What a <c>tsconfig.json</c> says about the place of modules.</summary>
    private sealed class PathMapping
    {
        private readonly string? _baseUrl;
        private readonly List<(string Prefix, string? Suffix, List<string> Targets)> _paths; // a suffix only with "*"

        public PathMapping(string folder, JsonElement? options)
        {
            Folder = folder;
            _baseUrl = options.Text("baseUrl") is { } baseUrl ? folder + "/" + baseUrl : null;
            _paths = (from path in options.Get("paths").Properties()
                      let parts = path.Name.Split('*', 2)
                      orderby parts.Length, parts[0].Length descending
                      select (parts[0], parts.ElementAtOrDefault(1), ((JsonElement?)path.Value).Items().Select(target => ((JsonElement?)target).Text() ?? string.Empty).ToList()))
                .ToList()!;
        }

        public string Folder { get; }

        /// <summary>Where the module could be, the most specific place first.</summary>
        public IEnumerable<string> Targets(string module)
        {
            foreach (var (prefix, suffix, targets) in _paths)
            {
                if (suffix == null ? module != prefix : !IsMatch(prefix, suffix)) continue;
                var name = suffix == null ? string.Empty : module[prefix.Length..^suffix.Length];
                foreach (var target in targets) yield return (_baseUrl ?? Folder) + "/" + target.Replace("*", name);
            }
            if (_baseUrl != null) yield return _baseUrl + "/" + module;

            bool IsMatch(string prefix, string suffix) => module.Length >= prefix.Length + suffix.Length
                && module.StartsWith(prefix, StringComparison.Ordinal) && module.EndsWith(suffix, StringComparison.Ordinal);
        }
    }
}
