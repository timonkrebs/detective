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
    private readonly AngularScopes _scopes;
    private readonly AngularTemplates _templates;
    private readonly ConcurrentDictionary<Reference, Reference?> _declarations = new(); // for a file, not a module
    private readonly ConcurrentDictionary<string, Dictionary<string, string>> _passedOnAsAWhole = new();

    private TypeScriptDependencyAnalyzer(string repoPath, IReadOnlyCollection<string> files, IEnumerable<string> jsonFiles)
    {
        _repoPath = repoPath;
        _modules = files.AsParallel().Select(file => (File: file, Module: TypeScriptModule.Parse(file, Read(file))))
            .ToDictionary(parsed => parsed.File, parsed => parsed.Module);
        _resolver = new ModuleResolver(repoPath, files, jsonFiles);
        _scopes = new AngularScopes(_modules, Find);
        _templates = new AngularTemplates(_modules.Values.SelectMany(module => module.Classes).ToList());
    }

    public static Dictionary<string, List<string>> BuildDeps(string repoPath, IEnumerable<string> fileGlobs)
    {
        var filter = new GlobMatcher(fileGlobs);
        var found = SourceFiles.Find(repoPath, ".ts", ".json").ToLookup(file => file.EndsWith(".json", StringComparison.OrdinalIgnoreCase));
        var analyzed = found[false].Where(filter.IsMatch).ToHashSet(StringComparer.Ordinal);
        if (analyzed.Count == 0) return new Dictionary<string, List<string>>();

        // Filtered files are read as well, because others may get something through them.
        var analyzer = new TypeScriptDependencyAnalyzer(repoPath, found[false].ToList(), found[true]);
        return analyzed.AsParallel()
            .Select(file => (File: file, Used: analyzer.UsedFiles(file).Where(used => used != file && analyzed.Contains(used))
                .Distinct().Order(StringComparer.Ordinal).ToList()))
            .ToDictionary(file => file.File, file => file.Used, StringComparer.Ordinal);
    }

    private IEnumerable<string> UsedFiles(string file)
    {
        foreach (var (module, name) in _modules[file].Uses)
        {
            if (_resolver.Resolve(file, module) is not { } imported) continue;
            yield return imported;
            if (name != null && FindDeclaration(imported, name) is { } declaration) yield return declaration.Module;
        }

        foreach (var component in _modules[file].Classes)
        {
            var html = component.Texts.GetValueOrDefault("template")
                ?? (component.Texts.TryGetValue("templateUrl", out var url) ? Read(PathUtils.Normalize(PathUtils.Dirname(file) + "/" + url)) : null);
            if (html == null) continue;
            foreach (var used in _templates.UsedFiles(html, _scopes.Of(component))) yield return used;
        }
    }

    /// <summary>
    /// The declaration of what a file calls by a name. It can have a member, as in <c>Lists.items</c>. When that is a
    /// method, the result is the same as without it: <c>SharedModule.forRoot()</c> stands for the module.
    /// </summary>
    private Reference? Find(string file, string name)
    {
        var parts = new Queue<string>(name.Split('.'));
        Reference? found = new Reference(file, parts.Dequeue());
        if (_modules[file].Imported.TryGetValue(found.Value.Name!, out var source))
        {
            if (_resolver.Resolve(file, source.Module) is not { } imported) return null;
            found = source.Name == null ? new Reference(imported, null) : FindDeclaration(imported, source.Name);
        }
        // import * as shared from './shared'; shared.SharedModule
        if (found is { Name: null } && parts.TryDequeue(out var exported)) found = FindDeclaration(found.Value.Module, exported.Replace("()", null));
        return found is { } declaration && parts.TryDequeue(out var member) && !member.EndsWith(')')
            ? declaration with { Name = declaration.Name + "." + member } : found;
    }

    /// <summary>Follows an exported name to the file that declares it, and to the name it has there.</summary>
    private Reference? FindDeclaration(string file, string name) => _declarations.GetOrAdd(new Reference(file, name), start =>
    {
        var visited = new HashSet<Reference>();
        var (at, wanted) = start;
        while (wanted != null)
        {
            if (!visited.Add(new Reference(at, wanted))) return null; // modules can import each other
            var module = _modules[at];
            if (module.LocalName(wanted) is { } local) return new Reference(at, local);
            if (module.PassedOn.TryGetValue(wanted, out var source))
            {
                if (_resolver.Resolve(at, source.Module) is not { } next) return null;
                (at, wanted) = (next, source.Name);
            }
            else if (PassedOnAsAWhole(at).TryGetValue(wanted, out var other)) at = other;
            else return null;
        }
        return new Reference(at, null); // import * as a from './a'; export { a };
    });

    /// <summary>
    /// For everything that a file passes on with <c>export *</c>, also through others, the file that declares it
    /// or passes it on by name. An <c>index.ts</c> can stand for thousands of files, so they are only searched once.
    /// </summary>
    private Dictionary<string, string> PassedOnAsAWhole(string file) => _passedOnAsAWhole.GetOrAdd(file, _ =>
    {
        var found = new Dictionary<string, string>();
        var visited = new HashSet<string> { file };
        Search(file);
        return found;

        void Search(string from)
        {
            foreach (var next in _modules[from].PassedOnAsAWhole.Select(module => _resolver.Resolve(from, module)).OfType<string>().Where(visited.Add))
            {
                foreach (var name in _modules[next].Names) found.TryAdd(name, next);
                Search(next);
            }
        }
    });

    private string Read(string file)
    {
        try { return File.ReadAllText(Path.Combine(_repoPath, file)); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return string.Empty; }
    }
}
