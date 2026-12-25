using System.Collections.Concurrent;
using Detective.Core.Infrastructure;

namespace Detective.Core.TypeScript;

/// <summary>
/// Builds the same file-level dependency map for TypeScript as <see cref="Roslyn.RoslynDependencyAnalyzer"/>
/// does for C#. A file uses what it imports: the imported file and, when that one only passes something on
/// as an <c>index.ts</c> does, also the file it comes from. An Angular component also uses what is in its template.
/// </summary>
public sealed class TypeScriptDependencyAnalyzer
{
    private readonly string _repoPath;
    private readonly Dictionary<string, TypeScriptModule> _modules;
    private readonly ModuleResolver _resolver;
    private readonly AngularTemplates _templates;
    private readonly ConcurrentDictionary<Reference, string?> _declarations = new(); // for a file, not a module

    private TypeScriptDependencyAnalyzer(string repoPath, IReadOnlyCollection<string> files, IEnumerable<string> jsonFiles)
    {
        _repoPath = repoPath;
        _modules = files.AsParallel().ToDictionary(file => file, file => TypeScriptModule.Parse(Read(file)));
        _resolver = new ModuleResolver(repoPath, files, jsonFiles);

        var settings = _modules.SelectMany(module => module.Value.Settings, (module, setting) => (setting.Name, setting.Text, File: module.Key))
            .ToLookup(setting => setting.Name, setting => (setting.Text, setting.File));
        _templates = new AngularTemplates(selectors: settings["selector"], pipes: settings["name"]);
    }

    public static Dictionary<string, List<string>> BuildDeps(string repoPath, IEnumerable<string> fileGlobs)
    {
        var filter = new GlobMatcher(fileGlobs);
        var found = SourceFiles.Find(repoPath, ".ts", ".json").ToLookup(file => file.EndsWith(".json", StringComparison.OrdinalIgnoreCase));
        var analyzed = found[false].Where(filter.IsMatch).ToHashSet(StringComparer.Ordinal);
        if (analyzed.Count == 0) return new Dictionary<string, List<string>>();

        // Filtered files are read as well, because others may get something through them.
        var analyzer = new TypeScriptDependencyAnalyzer(repoPath, found[false].ToList(), found[true]);
        return analyzed.AsParallel().ToDictionary(
            file => file,
            file => analyzer.UsedFiles(file).Where(used => used != file && analyzed.Contains(used))
                .Distinct().Order(StringComparer.Ordinal).ToList(),
            StringComparer.Ordinal);
    }

    private IEnumerable<string> UsedFiles(string file)
    {
        foreach (var (module, name) in _modules[file].Uses)
        {
            if (_resolver.Resolve(file, module) is not { } imported) continue;
            yield return imported;
            if (name != null && FindDeclaration(imported, name) is { } declaration) yield return declaration;
        }

        foreach (var (name, text) in _modules[file].Settings)
        {
            if (name is not ("template" or "templateUrl")) continue;
            var html = name == "template" ? text : Read(PathUtils.Normalize(PathUtils.Dirname(file) + "/" + text));
            foreach (var used in _templates.UsedFiles(html, file)) yield return used;
        }
    }

    private string? FindDeclaration(string file, string name) =>
        _declarations.GetOrAdd(new Reference(file, name), _ => Find(file, name, new HashSet<Reference>()));

    private string? Find(string file, string name, HashSet<Reference> visited)
    {
        if (!visited.Add(new Reference(file, name))) return null; // modules can import each other
        var module = _modules[file];
        if (module.Declares(name)) return file;
        if (module.PassedOn.TryGetValue(name, out var source))
            return _resolver.Resolve(file, source.Module) is { } next && source.Name != null ? Find(next, source.Name, visited) : null;
        return module.PassedOnAsAWhole.Select(other => _resolver.Resolve(file, other)).OfType<string>()
            .Select(next => Find(next, name, visited)).FirstOrDefault(found => found != null);
    }

    private string Read(string file)
    {
        try { return File.ReadAllText(Path.Combine(_repoPath, file)); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return string.Empty; }
    }
}
