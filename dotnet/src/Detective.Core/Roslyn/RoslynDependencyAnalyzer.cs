using Detective.Core.Infrastructure;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Detective.Core.Roslyn;

/// <summary>
/// Builds a file-level dependency map for a C# repository: <c>file -&gt; repo files
/// whose types or members it uses</c>. It takes the place of the Sheriff-produced
/// map the original (TypeScript) tool consumed.
///
/// <para>Names are resolved to symbols by Roslyn. A <c>using</c> directive would not
/// be enough: it names a namespace, which usually spans many files and often
/// several projects. Every project gets its own compilation that sees only the
/// projects it references, so types of the same name stay apart. NuGet packages are
/// not loaded; code that cannot be resolved without them adds no dependency.</para>
/// </summary>
public static class RoslynDependencyAnalyzer
{
    private static readonly CSharpParseOptions ParseOptions = new(LanguageVersion.Preview);

    // Only the runtime's own assemblies. The rest of this process (Roslyn, MemoizR,
    // Detective itself) would compete with the source of a repo that contains them.
    private static readonly Lazy<List<MetadataReference>> Framework = new(() =>
    {
        var runtime = Path.GetDirectoryName(typeof(object).Assembly.Location);
        var assemblies = AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES") as string ?? string.Empty;
        return assemblies.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .Where(path => Path.GetDirectoryName(path) == runtime)
            .Select(path => (MetadataReference)MetadataReference.CreateFromFile(path))
            .ToList();
    });

    public static Dictionary<string, List<string>> BuildDeps(string repoPath, IEnumerable<string> fileGlobs)
    {
        var trees = Parse(repoPath);
        var projects = CSharpProject.ReadAll(repoPath);
        var compilations = Compile(projects, trees);

        // Filtered files are compiled as well, so that code using them still resolves.
        var filter = new GlobMatcher(fileGlobs);
        var deps = trees.Keys.Where(filter.IsMatch)
            .ToDictionary(file => file, _ => new HashSet<string>(StringComparer.Ordinal), StringComparer.Ordinal);

        // A linked file is part of several compilations; what it uses in any of them counts.
        var work = compilations.SelectMany(c => c.SyntaxTrees, (compilation, tree) => (compilation, tree))
            .Where(w => deps.ContainsKey(w.tree.FilePath));
        Parallel.ForEach(work, w =>
        {
            var used = UsedFiles(w.compilation, w.tree);
            used.RemoveWhere(file => file == w.tree.FilePath || !deps.ContainsKey(file));
            var imports = deps[w.tree.FilePath];
            lock (imports) imports.UnionWith(used);
        });

        return deps.ToDictionary(
            d => d.Key, d => d.Value.Order(StringComparer.Ordinal).ToList(), StringComparer.Ordinal);
    }

    private static Dictionary<string, SyntaxTree> Parse(string repoPath) =>
        SourceFiles.Find(repoPath, ".cs").AsParallel()
            .Select(file =>
            {
                try { return CSharpSyntaxTree.ParseText(File.ReadAllText(Path.Combine(repoPath, file)), ParseOptions, file); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
            })
            .OfType<SyntaxTree>()
            .ToDictionary(tree => tree.FilePath, StringComparer.Ordinal);

    private static List<CSharpCompilation> Compile(List<CSharpProject> projects, Dictionary<string, SyntaxTree> trees)
    {
        // A file belongs to the project in the closest parent folder.
        var closestFirst = projects.OrderByDescending(p => p.Folder.Length).ToList();
        var ownFiles = trees.Keys.ToLookup(
            file => closestFirst.Find(p => CSharpProject.IsBelow(p.Folder, file)));

        var byFolder = projects.ToDictionary(p => p.Folder, StringComparer.Ordinal);
        var compilations = new Dictionary<string, CSharpCompilation>(StringComparer.Ordinal);
        var started = new HashSet<string>(StringComparer.Ordinal);
        var linked = new HashSet<string>(StringComparer.Ordinal);

        foreach (var project in projects) CompileProject(project);

        var loose = ownFiles[null].Where(file => !linked.Contains(file)).ToList();
        var result = compilations.Values.ToList();
        if (loose.Count > 0) result.Add(Create(CSharpProject.ForLooseFiles(projects), loose));
        return result;

        void CompileProject(CSharpProject project)
        {
            // MSBuild rejects circular references, but a broken repository must not hang the analysis.
            if (!started.Add(project.Folder)) return;
            foreach (var reference in Reachable(project)) CompileProject(byFolder[reference]);

            var links = project.LinkedFiles(trees.Keys).ToList();
            linked.UnionWith(links);
            compilations[project.Folder] = Create(project, ownFiles[project].Union(links));
        }

        // References are transitive, as in SDK-style projects.
        HashSet<string> Reachable(CSharpProject project)
        {
            var reached = new HashSet<string>(StringComparer.Ordinal);
            var open = new Queue<string>(project.References);
            while (open.TryDequeue(out var folder))
                if (folder != project.Folder && reached.Add(folder))
                    foreach (var next in byFolder[folder].References) open.Enqueue(next);
            return reached;
        }

        CSharpCompilation Create(CSharpProject project, IEnumerable<string> files) => CSharpCompilation.Create(
            "project" + compilations.Count,
            files.Select(f => trees[f]).Append(CSharpSyntaxTree.ParseText(project.GlobalUsings, ParseOptions)),
            Framework.Value.Concat(Reachable(project)
                .Select(folder => compilations.GetValueOrDefault(folder)?.ToMetadataReference())
                .OfType<MetadataReference>()),
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
    }

    private static HashSet<string> UsedFiles(CSharpCompilation compilation, SyntaxTree tree)
    {
        var files = new HashSet<string>(StringComparer.Ordinal);
        var model = compilation.GetSemanticModel(tree, ignoreAccessibility: true);

        var names = tree.GetRoot().DescendantNodes(node => node is not UsingDirectiveSyntax).OfType<SimpleNameSyntax>();
        foreach (var name in names)
        {
            // Without the NuGet packages an overload may stay ambiguous; its candidates still name the type.
            var info = IsInInitializer(name) ? GetInfoInInitializer(model, name) : model.GetSymbolInfo(name);
            var symbols = info.Symbol is { } symbol ? new[] { symbol } : info.CandidateSymbols.AsEnumerable();
            files.UnionWith(symbols.SelectMany(Declarations).Select(d => d.SyntaxTree.FilePath));
        }
        return files;
    }

    private static bool IsInInitializer(SyntaxNode node) => node.FirstAncestorOrSelf<EqualsValueClauseSyntax>(
        clause => clause.Parent is PropertyDeclarationSyntax || clause.Parent?.Parent?.Parent is FieldDeclarationSyntax) != null;

    /// <summary>
    /// Same result as <c>GetSymbolInfo(name)</c>, but fast for large tables in fields and properties. For
    /// types, called methods and namespaces, Roslyn would bind the entire initializer again for every
    /// single name, which takes 20 seconds for 1600 entries. (In method bodies it does not do that.)
    /// </summary>
    private static SymbolInfo GetInfoInInitializer(SemanticModel model, SimpleNameSyntax name)
    {
        // The name with its qualifier, e.g. "A.B" for the B in "A.B.C".
        ExpressionSyntax full = name.Parent switch
        {
            QualifiedNameSyntax qualified when qualified.Right == name => qualified,
            AliasQualifiedNameSyntax aliased when aliased.Name == name => aliased,
            MemberAccessExpressionSyntax access when access.Name == name => access,
            MemberBindingExpressionSyntax binding => binding,
            _ => name,
        };

        if (full.Parent is InvocationExpressionSyntax call && call.Expression == full)
            return model.GetSymbolInfo(call);

        if ((SyntaxFacts.IsInTypeOnlyContext(full) && !name.IsVar) || full.Parent is QualifiedNameSyntax)
            return model.GetSpeculativeSymbolInfo(name.SpanStart, full, SpeculativeBindingOption.BindAsTypeOrNamespace);

        // Namespaces declare nothing themselves.
        if (full.Parent is AliasQualifiedNameSyntax) return default;
        if (full.Parent is MemberAccessExpressionSyntax && IsDotted(full) && model.GetSpeculativeSymbolInfo(
                name.SpanStart, full, SpeculativeBindingOption.BindAsExpression).Symbol is INamespaceSymbol) return default;

        return model.GetSymbolInfo(name);

        static bool IsDotted(ExpressionSyntax expression) =>
            expression is IdentifierNameSyntax or AliasQualifiedNameSyntax
            || (expression is MemberAccessExpressionSyntax access && IsDotted(access.Expression));
    }

    /// <summary>Where a used type or member is declared; nothing for locals, namespaces and framework code.</summary>
    private static IEnumerable<SyntaxReference> Declarations(ISymbol symbol)
    {
        if (symbol is IAliasSymbol alias) symbol = alias.Target;
        if (symbol is IMethodSymbol { ReducedFrom: { } extension }) symbol = extension;
        if (symbol is not (INamedTypeSymbol or IMethodSymbol or IPropertySymbol or IFieldSymbol or IEventSymbol))
            return Array.Empty<SyntaxReference>();

        var declarations = symbol.OriginalDefinition.DeclaringSyntaxReferences;
        // E.g. the implicit constructor behind "new Foo()".
        return declarations.IsEmpty && symbol.ContainingType is { } type
            ? type.OriginalDefinition.DeclaringSyntaxReferences
            : declarations;
    }
}
