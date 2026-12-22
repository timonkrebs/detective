using Basic.Reference.Assemblies;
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
///
/// <para>What a file uses counts in any project that compiles it, and for any of the
/// project's target frameworks and build configurations.</para>
/// </summary>
public static class RoslynDependencyAnalyzer
{
    public static Dictionary<string, List<string>> BuildDeps(string repoPath, IEnumerable<string> fileGlobs)
    {
        var projects = CSharpProject.ReadAll(repoPath);
        var loose = CSharpProject.ForLooseFiles(projects);
        var files = Parse(repoPath, projects, loose);
        var compilations = Compile(projects.Append(loose), files);

        // Filtered files are compiled as well, so that code using them still resolves.
        var filter = new GlobMatcher(fileGlobs);
        var deps = files.SelectMany(project => project.Select(variants => variants[0].FilePath)).Distinct().Where(filter.IsMatch)
            .ToDictionary(file => file, _ => new HashSet<string>(StringComparer.Ordinal), StringComparer.Ordinal);

        var work = files.SelectMany(project => AllVariants(compilations[project.Key], project.ToList()))
            .Where(w => deps.ContainsKey(w.Tree.FilePath));
        Parallel.ForEach(work, w =>
        {
            var used = UsedFiles(w.Compilation, w.Tree);
            used.RemoveWhere(file => file == w.Tree.FilePath || !deps.ContainsKey(file));
            var imports = deps[w.Tree.FilePath];
            lock (imports) imports.UnionWith(used);
        });

        return deps.ToDictionary(
            d => d.Key, d => d.Value.Order(StringComparer.Ordinal).ToList(), StringComparer.Ordinal);
    }

    /// <summary>
    /// Parses the files of each project with its preprocessor symbols. When these depend on the framework
    /// or the configuration, a file can have several variants, see <see cref="ConditionalCode"/>.
    /// </summary>
    private static ILookup<CSharpProject, List<SyntaxTree>> Parse(string repoPath, List<CSharpProject> projects, CSharpProject loose)
    {
        var closestFirst = projects.OrderByDescending(p => p.Folder.Length).ToList();
        return SourceFiles.Find(repoPath, ".cs").AsParallel().SelectMany(ParseFile).ToLookup(x => x.Project, x => x.Variants);

        IEnumerable<(CSharpProject Project, List<SyntaxTree> Variants)> ParseFile(string file)
        {
            // A file belongs to the project in the closest parent folder.
            var owner = closestFirst.Find(p => CSharpProject.IsBelow(p.Folder, file));
            var users = projects.FindAll(p => p.Compiles(file, isInFolder: p == owner));
            if (owner == null && users.Count == 0) users.Add(loose);

            string text;
            try { text = File.ReadAllText(Path.Combine(repoPath, file)); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return Array.Empty<(CSharpProject, List<SyntaxTree>)>(); }
            return users.Select(project => (project, ConditionalCode.Parse(text, project.ParseOptions, file)));
        }
    }

    /// <summary>One compilation per project, with the first variant of each file and all types of the others.</summary>
    private static Dictionary<CSharpProject, CSharpCompilation> Compile(
        IEnumerable<CSharpProject> projects, ILookup<CSharpProject, List<SyntaxTree>> files)
    {
        var compilations = new Dictionary<CSharpProject, CSharpCompilation>();
        var started = new HashSet<CSharpProject>();

        foreach (var project in projects) CompileProject(project);
        return compilations;

        void CompileProject(CSharpProject project)
        {
            // MSBuild rejects circular references, but a broken repository must not hang the analysis.
            if (!started.Add(project)) return;
            var references = project.Reachable();
            foreach (var reference in references) CompileProject(reference);

            compilations[project] = CSharpCompilation.Create(
                "project" + compilations.Count,
                files[project].SelectMany(variants => ConditionalCode.WithAllTypes(variants, 0))
                    .Append(CSharpSyntaxTree.ParseText(project.GlobalUsings, project.ParseOptions[0])),
                // Not the assemblies of this process: depending on how it was published they are missing or
                // mixed with others (Roslyn, MemoizR, Detective itself) that a repo may contain as source.
                Net100.References.All.Concat<MetadataReference>(references
                    .Select(reference => compilations.GetValueOrDefault(reference)?.ToMetadataReference())
                    .OfType<MetadataReference>()),
                new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        }
    }

    /// <summary>Every variant of the files, with a compilation that contains it.</summary>
    private static IEnumerable<(CSharpCompilation Compilation, SyntaxTree Tree)> AllVariants(
        CSharpCompilation compilation, List<List<SyntaxTree>> files)
    {
        foreach (var variants in files) yield return (compilation, variants[0]);
        for (var i = 1; files.FindAll(variants => variants.Count > i) is { Count: > 0 } changed; i++)
        {
            var paths = changed.Select(variants => variants[i].FilePath).ToHashSet();
            var other = compilation.RemoveSyntaxTrees(compilation.SyntaxTrees.Where(tree => paths.Contains(tree.FilePath)))
                .AddSyntaxTrees(changed.SelectMany(variants => ConditionalCode.WithAllTypes(variants, i)));
            foreach (var variants in changed) yield return (other, variants[i]);
        }
    }

    private static HashSet<string> UsedFiles(CSharpCompilation compilation, SyntaxTree tree)
    {
        var files = new HashSet<string>(StringComparer.Ordinal);
        var model = compilation.GetSemanticModel(tree, ignoreAccessibility: true);

        foreach (var node in tree.GetRoot().DescendantNodes(node => node is not UsingDirectiveSyntax))
        {
            if (node is not SimpleNameSyntax && !UsesMemberWithoutName(node)) continue;

            // Without the NuGet packages an overload may stay ambiguous; its candidates still name the type.
            var info = node is SimpleNameSyntax name && IsInInitializer(name)
                ? GetInfoInInitializer(model, name)
                : model.GetSymbolInfo(node);
            var symbols = info.Symbol is { } symbol ? new[] { symbol } : info.CandidateSymbols.AsEnumerable();
            files.UnionWith(symbols.SelectMany(Declarations).Select(d => d.SyntaxTree.FilePath));
        }
        return files;
    }

    /// <summary>True for indexers, <c>new()</c> and operators, which code uses without writing their name.</summary>
    private static bool UsesMemberWithoutName(SyntaxNode node) => node is ElementAccessExpressionSyntax
        or ElementBindingExpressionSyntax or ImplicitElementAccessSyntax or ImplicitObjectCreationExpressionSyntax
        or BinaryExpressionSyntax or PrefixUnaryExpressionSyntax or PostfixUnaryExpressionSyntax or AssignmentExpressionSyntax;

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

    /// <summary>
    /// Where a used type or member is declared; nothing for locals, namespaces, built-in operators and framework code.
    /// </summary>
    private static IEnumerable<SyntaxReference> Declarations(ISymbol symbol)
    {
        if (symbol is IAliasSymbol alias) symbol = alias.Target;
        if (symbol is IMethodSymbol { ReducedFrom: { } extension }) symbol = extension;
        if (symbol is IMethodSymbol { MethodKind: MethodKind.BuiltinOperator }
            or not (INamedTypeSymbol or IMethodSymbol or IPropertySymbol or IFieldSymbol or IEventSymbol))
            return Array.Empty<SyntaxReference>();

        var declarations = symbol.OriginalDefinition.DeclaringSyntaxReferences;
        // E.g. the implicit constructor behind "new Foo()".
        return declarations.IsEmpty && symbol.ContainingType is { } type
            ? type.OriginalDefinition.DeclaringSyntaxReferences
            : declarations;
    }
}
