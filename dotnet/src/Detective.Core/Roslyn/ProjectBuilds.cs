using System.Collections.Concurrent;
using Basic.Reference.Assemblies;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Detective.Core.Roslyn;

/// <summary>
/// Compiles projects for each of their target frameworks and build configurations. As in MSBuild, each of these
/// builds sees the build of a referenced project that fits: for another framework, a class can have other members.
/// </summary>
internal sealed class ProjectBuilds
{
    /// <param name="Index">The position in <see cref="CSharpProject.Builds"/>.</param>
    /// <param name="Choice">0 to see the best fitting build of each referenced project, 1 for the second best and so on.</param>
    private readonly record struct Build(CSharpProject Project, int Index, int Choice = 0);

    // Not the assemblies of this process: depending on how it was published they are missing or
    // mixed with others (Roslyn, MemoizR, Detective itself) that a repo may contain as source.
    private static readonly CSharpCompilation Framework = CSharpCompilation.Create(
        "framework", references: Net100.References.All, options: new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

    private readonly ILookup<CSharpProject, SyntaxTree[]> _files;
    private readonly Dictionary<SyntaxTree, ILookup<string, SyntaxNode>> _types;
    private readonly ILookup<CSharpProject, (string Name, SyntaxTree Tree)> _conditionalTypes;
    private readonly Dictionary<SyntaxTree, int> _surfaces;

    private readonly ConcurrentDictionary<(CSharpProject, int), List<List<Build>>> _fitting = new();
    private readonly ConcurrentDictionary<(CSharpProject, int), List<SyntaxTree>> _trees = new();
    private readonly Dictionary<Build, CSharpCompilation?> _compilations = new();
    private readonly List<CSharpProject> _compiled = new();

    /// <param name="files">The files each project compiles, with a syntax tree for each of its builds.</param>
    public ProjectBuilds(ILookup<CSharpProject, SyntaxTree[]> files)
    {
        _files = files;
        _types = files.SelectMany(project => project).SelectMany(variants => variants).Distinct().AsParallel().ToDictionary(tree => tree, TypesIn);
        _conditionalTypes = files.SelectMany(project => project.SelectMany(ConditionalTypes), (project, type) => (Project: project.Key, Type: type))
            .ToLookup(x => x.Project, x => x.Type);

        // To compare builds, a number for each different text is enough. Files without #if are the same in all of them.
        _surfaces = files.SelectMany(project => project).Where(variants => variants.Distinct().Skip(1).Any()).SelectMany(variants => variants)
            .Concat(_conditionalTypes.SelectMany(types => types).Select(type => type.Tree)).Distinct()
            .AsParallel().GroupBy(Surface).AsSequential()
            .SelectMany((same, number) => same.Select(tree => (tree, number))).ToDictionary(x => x.tree, x => x.number);
    }

    /// <summary>All variants of all files, each with every compilation in which something is different for them.</summary>
    public IEnumerable<(CSharpCompilation Compilation, SyntaxTree Tree)> CompileAll() =>
        _files.AsParallel().SelectMany(project => NeededBuilds(project.Key)).ToList().Select(x => (Compile(x.Build)!, x.Tree));

    private IEnumerable<(Build Build, SyntaxTree Tree)> NeededBuilds(CSharpProject project)
    {
        var visible = BuildsOf(project).ToDictionary(build => build, build => string.Join(' ',
            References(build).Append(build).SelectMany(Trees).Where(_surfaces.ContainsKey).Select(tree => _surfaces[tree])));
        return from variants in _files[project]
               from build in visible.Keys.DistinctBy(build => (variants[build.Index], visible[build]))
               select (build, variants[build.Index]);
    }

    /// <summary>
    /// Nothing tells which configuration of a referenced project belongs to which of this one.
    /// So there are as many builds as it takes to see each of them.
    /// </summary>
    private IEnumerable<Build> BuildsOf(CSharpProject project)
    {
        var indexes = Enumerable.Range(0, project.Builds.Count).ToList();
        var choices = indexes.SelectMany(index => FittingBuilds(project, index)).Select(builds => builds.Count).DefaultIfEmpty(1).Max();
        var seen = new HashSet<Build>();
        for (var choice = 0; choice < choices; choice++)
            foreach (var index in indexes)
            {
                var build = new Build(project, index, choice);
                if (References(build).Count(seen.Add) > 0 || choice == 0) yield return build;
            }
    }

    private IEnumerable<Build> References(Build build) =>
        FittingBuilds(build.Project, build.Index).Select(builds => builds[Math.Min(build.Choice, builds.Count - 1)]);

    /// <summary>For each referenced project its builds for the framework that fits, the one with the most similar symbols first.</summary>
    private List<List<Build>> FittingBuilds(CSharpProject project, int index) => _fitting.GetOrAdd((project, index), _ =>
    {
        var symbols = Symbols(new Build(project, index)).ToHashSet();
        return project.Reachable().Select(reference => Enumerable.Range(0, reference.Builds.Count)
            .GroupBy(i => FrameworkSymbols.Fit(project.Builds[index].Framework, reference.Builds[i].Framework))
            .MaxBy(builds => builds.Key)!.Select(i => new Build(reference, i))
            .OrderByDescending(build => Symbols(build).Count(symbols.Contains)).ThenBy(build => Symbols(build).Count())
            .ToList()).ToList();

        static IEnumerable<string> Symbols(Build build) => build.Project.Builds[build.Index].Symbols.PreprocessorSymbolNames;
    });

    /// <summary>
    /// The files as a build sees them. Nor does anything tell which constants a project defines together, so types
    /// that only its other builds declare are there as well, unless they stand in for one of the framework.
    /// </summary>
    private List<SyntaxTree> Trees(Build build) => _trees.GetOrAdd((build.Project, build.Index), _ =>
    {
        var trees = _files[build.Project].Select(variants => variants[build.Index]).ToList();
        var declared = trees.SelectMany(tree => _types[tree]).Select(type => type.Key).ToHashSet();
        trees.AddRange(_conditionalTypes[build.Project].Where(type => declared.Add(type.Name)).Select(type => type.Tree));
        return trees;
    });

    /// <summary>The types that not every variant of a file declares, each in a tree of its own.</summary>
    private IEnumerable<(string Name, SyntaxTree Tree)> ConditionalTypes(SyntaxTree[] variants) =>
        from variant in variants.Distinct()
        from type in _types[variant]
        where variants.Any(other => !_types[other].Contains(type.Key))
        // [Serializable] can stand for both.
        where Framework.GetTypeByMetadataName(type.Key) == null && Framework.GetTypeByMetadataName(type.Key + "Attribute") == null
        let others = _types[variant].Where(other => other != type).SelectMany(other => other)
        select (type.Key, variant.WithRootAndOptions(variant.GetRoot().RemoveNodes(others, SyntaxRemoveOptions.KeepNoTrivia)!, variant.Options));

    /// <summary>The types a file declares, without nested ones, by their full name as in metadata.</summary>
    private static ILookup<string, SyntaxNode> TypesIn(SyntaxTree tree) => tree.GetRoot()
        .DescendantNodes(node => node is CompilationUnitSyntax or BaseNamespaceDeclarationSyntax)
        .Where(node => node is BaseTypeDeclarationSyntax or DelegateDeclarationSyntax)
        .ToLookup(type => string.Join('.', type.Ancestors().OfType<BaseNamespaceDeclarationSyntax>().Reverse()
            .Select(@namespace => @namespace.Name.ToString()).Append(MetadataName(type))));

    private static string MetadataName(SyntaxNode type) => type switch
    {
        TypeDeclarationSyntax { TypeParameterList: { } parameters } generic => $"{generic.Identifier.ValueText}`{parameters.Parameters.Count}",
        DelegateDeclarationSyntax { TypeParameterList: { } parameters } generic => $"{generic.Identifier.ValueText}`{parameters.Parameters.Count}",
        DelegateDeclarationSyntax @delegate => @delegate.Identifier.ValueText,
        _ => ((BaseTypeDeclarationSyntax)type).Identifier.ValueText,
    };

    /// <summary>The code of a file without the bodies of methods and properties: they make no difference to other files.</summary>
    private static string Surface(SyntaxTree tree) => string.Join(' ', tree.GetRoot()
        .DescendantTokens(node => node is not (BlockSyntax or ArrowExpressionClauseSyntax))
        .Select(token => token.ValueText).Prepend(tree.FilePath));

    private CSharpCompilation? Compile(Build build)
    {
        if (_compilations.TryGetValue(build, out var known)) return known;
        // MSBuild rejects circular references, but a broken repository must not hang the analysis.
        _compilations[build] = null;

        // All builds of a project are the same assembly for those that use it.
        if (!_compiled.Contains(build.Project)) _compiled.Add(build.Project);
        var name = "project" + _compiled.IndexOf(build.Project);

        var references = References(build).Select(Compile).OfType<CSharpCompilation>().Select(reference => reference.ToMetadataReference()).ToList();
        return _compilations[build] = CSharpCompilation.Create(name,
            Trees(build).Append(CSharpSyntaxTree.ParseText(build.Project.GlobalUsings, build.Project.Builds[0].Symbols)),
            Framework.References.Concat(references), Framework.Options);
    }
}
