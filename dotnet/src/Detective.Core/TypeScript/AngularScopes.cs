using System.Collections.Concurrent;

namespace Detective.Core.TypeScript;

/// <summary>
/// Knows what the template of a component can use, by the rules of Angular. The selector alone does not tell:
/// each application of a repository can have an <c>app-header</c>, and tests replace components with others.
/// </summary>
internal sealed class AngularScopes
{
    private readonly IReadOnlyDictionary<string, TypeScriptModule> _files;
    private readonly Func<string, string, Reference?> _find;
    private readonly ILookup<Reference, AngularClass> _classes; // by file and name
    private readonly ILookup<AngularClass, AngularClass> _modules; // by what they declare
    private readonly ConcurrentDictionary<AngularClass, HashSet<AngularClass>> _ofModules = new();

    /// <param name="files">All files by their path.</param>
    /// <param name="find">Finds the declaration of what is called by a name in a file.</param>
    public AngularScopes(IReadOnlyDictionary<string, TypeScriptModule> files, Func<string, string, Reference?> find)
    {
        _files = files;
        _find = find;
        _classes = files.Values.SelectMany(file => file.Classes).ToLookup(found => new Reference(found.File, found.Name));
        _modules = files.Values.SelectMany(file => file.Classes).Where(found => found.IsModule)
            .SelectMany(module => Behind(module.File, module.NamesIn("declarations")), (module, declared) => (Module: module, Declared: declared))
            .ToLookup(pair => pair.Declared, pair => pair.Module);
    }

    /// <summary>The components, directives and pipes that the template of a component can use.</summary>
    public IReadOnlySet<AngularClass> Of(AngularClass component)
    {
        if (component.IsStandalone) return Behind(component.File, component.NamesIn("imports"));

        // A module that is not exported is part of a test, unless it is the only one.
        var modules = _modules[component].GroupBy(module => module.IsExported).MaxBy(group => group.Key)?.ToList();
        return modules switch
        {
            null => Behind(component.File, _files[component.File].Imported.Keys), // a component for a test, for example
            [var module] => OfModule(module),
            _ => modules.SelectMany(OfModule).ToHashSet(),
        };
    }

    private HashSet<AngularClass> OfModule(AngularClass module) => _ofModules.GetOrAdd(module,
        _ => Behind(module.File, module.NamesIn("declarations").Concat(module.NamesIn("imports"))));

    /// <summary>What a list with these names contains: for a module what it exports, for the name of another list what is in there.</summary>
    private HashSet<AngularClass> Behind(string file, IEnumerable<string> names)
    {
        var found = new HashSet<AngularClass>();
        var visited = new HashSet<Reference>();
        Add(file, names);
        return found;

        void Add(string from, IEnumerable<string> listed)
        {
            foreach (var name in listed)
            {
                if (_find(from, name) is not { Name: not null } declaration || !visited.Add(declaration)) continue;
                var classes = _classes[declaration];
                if (!classes.Any()) Add(declaration.Module, _files[declaration.Module].NamesIn(declaration.Name));
                foreach (var angular in classes)
                {
                    if (angular.IsModule) Add(angular.File, angular.NamesIn("exports"));
                    else found.Add(angular);
                }
            }
        }
    }
}
