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

    // What an "extends" may leave out.
    private static readonly string[] ConfigurationEndings = { "", ".json", "/tsconfig.json" };

    private static readonly string[] PackageEntries = { "src/public-api", "src/public_api", "src/index", "public-api", "public_api", "index" };

    private readonly string _repoPath;
    private readonly HashSet<string> _files;
    private readonly HashSet<string> _jsonFiles;
    private readonly Dictionary<string, PathMapping> _configurations = new();
    private readonly ILookup<string, PathMapping> _mappings;
    private readonly List<Package> _packages;
    private readonly ILookup<string, string?> _libraries; // the entry files of Angular libraries, by folder
    private readonly ConcurrentDictionary<(string Folder, string Module), string?> _resolved = new();

    /// <param name="files">All TypeScript files of the repository.</param>
    /// <param name="jsonFiles">All JSON files; only the ones that configure TypeScript and packages are read.</param>
    public ModuleResolver(string repoPath, IEnumerable<string> files, IEnumerable<string> jsonFiles)
    {
        _repoPath = repoPath;
        _files = files.ToHashSet(StringComparer.Ordinal);
        _jsonFiles = jsonFiles.ToHashSet(StringComparer.Ordinal);
        var configs = jsonFiles.ToLookup(file => Path.GetFileName(file) is var name && name.StartsWith("tsconfig", StringComparison.Ordinal) ? "tsconfig" : name);
        _packages = configs["package.json"]
            .Select(file => (File: file, Json: Read(file)))
            .Where(package => !string.IsNullOrEmpty(package.Json.Text("name")))
            .Select(package => new Package(package.Json.Text("name")!, PathUtils.Dirname(package.File),
                new[] { "types", "typings", "main" }.Select(entry => package.Json.Text(entry)).OfType<string>().Concat(PackageEntries).ToList()))
            .ToList();
        _libraries = configs["ng-package.json"]
            .SelectMany(file => Read(file).Get("lib").Get("entryFile").Texts(), (file, entry) => (File: file, Entry: entry))
            .ToLookup(library => PathUtils.Normalize(PathUtils.Dirname(library.File)), library => (string?)library.Entry);
        _mappings = configs["tsconfig"].ToLookup(PathUtils.Dirname, ReadConfiguration);
    }

    private JsonElement? Read(string file) => JsonFile.Read(Path.Combine(_repoPath, file));

    private PathMapping ReadConfiguration(string file)
    {
        if (_configurations.TryGetValue(file, out var known)) return known;
        _configurations[file] = new PathMapping(); // for files that extend each other by mistake

        var json = Read(file);
        return _configurations[file] = Extended(file, json).Select(ReadConfiguration)
            .Append(PathMapping.Read(PathUtils.Dirname(file), json.Get("compilerOptions")))
            .Aggregate((all, next) => all.With(next));
    }

    /// <summary>The files that a configuration extends, the most important one last.</summary>
    private IEnumerable<string> Extended(string file, JsonElement? json) =>
        from name in json.Get("extends").Texts()
        let found = (from place in name.StartsWith('.') ? new[] { PathUtils.Dirname(file) + "/" + name } : _packages.Where(package => package.Has(name)).Select(package => package.PathOf(name))
                     from ending in ConfigurationEndings
                     select PathUtils.Normalize(place + ending)).FirstOrDefault(_jsonFiles.Contains)
        where found != null
        select found;

    /// <summary>Null when the module is not part of the repository.</summary>
    public string? Resolve(string file, string module) => _resolved.GetOrAdd((PathUtils.Dirname(file), module), key =>
    {
        if (module.StartsWith('.')) return Find(key.Folder + "/" + module);
        var found = FindByConfiguration(key.Folder, module);
        // For a library, "paths" often lead to its compiled files, which may or may not be there. Its source code counts.
        return found == null || PathUtils.IsDeclaration(found) ? FindInPackages(module) ?? found : found;
    });

    /// <summary>The closest configuration counts. If it does not know the module, one further up may do.</summary>
    private string? FindByConfiguration(string folder, string module) =>
        _mappings[folder].SelectMany(mapping => mapping.Targets(module, folder)).Select(Find).OfType<string>().OrderBy(PathUtils.IsDeclaration).FirstOrDefault()
        ?? (folder == "." ? null : FindByConfiguration(PathUtils.Dirname(folder), module));

    private string? FindInPackages(string module) => (
        from package in _packages
        where package.Has(module)
        let path = package.PathOf(module)
        let ofLibrary = _libraries[PathUtils.Normalize(path)] // also in folders like "ui/testing"
        from entry in ofLibrary.Concat(module == package.Name ? package.Entries : PackageEntries.Prepend(null))
        let found = Find(entry == null ? path : path + "/" + entry)
        where found != null
        orderby PathUtils.IsDeclaration(found) // the compiled package has the same name
        select found).FirstOrDefault();

    private string? Find(string path)
    {
        // "." and "./items/" stand for a folder, even if there is an "items.ts" next to it.
        var isFolder = path.EndsWith('/') || path.EndsWith("/.", StringComparison.Ordinal) || path.EndsWith("/..", StringComparison.Ordinal);
        path = PathUtils.Normalize(path);
        // Imports may name the compiled file.
        if (path.EndsWith(".js", StringComparison.Ordinal) && !_files.Contains(path + ".ts")) path = path[..^3];
        return Endings.Where(ending => !isFolder || ending.StartsWith('/'))
            .Select(ending => (path + ending).TrimStart('/')).FirstOrDefault(_files.Contains); // the root has no name
    }

    /// <summary>A <c>package.json</c>, and where the code of its package could start.</summary>
    private sealed record Package(string Name, string Folder, List<string> Entries)
    {
        public bool Has(string module) =>
            module.StartsWith(Name, StringComparison.Ordinal) && (module.Length == Name.Length || module[Name.Length] == '/');

        public string PathOf(string module) => Folder + module[Name.Length..];
    }

    /// <summary>What a configuration says about the place of modules. Null stands for what it does not mention.</summary>
    private sealed record PathMapping(string? BaseUrl = null, string? PathsFolder = null, List<(string Prefix, string? Suffix, List<string> Targets)>? Paths = null)
    {
        // Shared configurations use it for the folder of the one that extends them.
        private const string ConfigFolder = "${configDir}";

        public static PathMapping Read(string folder, JsonElement? options)
        {
            var baseUrl = options.Get("baseUrl");
            var paths = options.Get("paths");
            return new PathMapping(
                BaseUrl: baseUrl == null ? null : baseUrl.Text() is { } url ? folder + "/" + url : string.Empty,
                PathsFolder: paths == null ? null : folder,
                Paths: paths == null ? null : (
                    from path in paths.Properties()
                    let parts = path.Name.Split('*', 2) // a suffix only with "*"
                    orderby parts.Length, parts[0].Length descending
                    select (parts[0], parts.ElementAtOrDefault(1), ((JsonElement?)path.Value).Texts().ToList())).ToList()!);
        }

        /// <summary>The other one replaces options as a whole.</summary>
        public PathMapping With(PathMapping other) =>
            new(other.BaseUrl ?? BaseUrl, other.PathsFolder ?? PathsFolder, other.Paths ?? Paths);

        /// <summary>Where the module could be, the most specific place first.</summary>
        /// <param name="folder">The one of the configuration that is in use.</param>
        public IEnumerable<string> Targets(string module, string folder)
        {
            var baseUrl = string.IsNullOrEmpty(BaseUrl) ? null : BaseUrl;
            foreach (var (prefix, suffix, targets) in Paths ?? new())
            {
                if (suffix == null ? module != prefix : !IsMatch(prefix, suffix)) continue;
                var name = suffix == null ? string.Empty : module[prefix.Length..^suffix.Length];
                foreach (var target in targets) yield return Place((baseUrl ?? PathsFolder) + "/" + target.Replace("*", name));
            }
            if (baseUrl != null) yield return Place(baseUrl + "/" + module);

            bool IsMatch(string prefix, string suffix) => module.Length >= prefix.Length + suffix.Length
                && module.StartsWith(prefix, StringComparison.Ordinal) && module.EndsWith(suffix, StringComparison.Ordinal);

            string Place(string path) =>
                path.LastIndexOf(ConfigFolder, StringComparison.Ordinal) is >= 0 and var start ? folder + path[(start + ConfigFolder.Length)..] : path;
        }
    }
}
