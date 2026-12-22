using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Detective.Core.Roslyn;

/// <summary>
/// Code with <c>#if</c>. The parser skips the branches whose preprocessor symbols are not
/// defined, so it can take several variants of a file to see all its code.
/// </summary>
internal static class ConditionalCode
{
    /// <summary>
    /// Parses the code with one of the options after the other until no line is missing. Returns only
    /// the variants it takes to see all of them; the first one skips the least.
    /// </summary>
    public static List<SyntaxTree> Parse(string text, IEnumerable<CSharpParseOptions> options, string file = "")
    {
        var parsed = new List<(SyntaxTree Tree, HashSet<int> Skipped)>();
        foreach (var option in options)
        {
            var tree = CSharpSyntaxTree.ParseText(text, option, file);
            parsed.Add((tree, SkippedLines(tree)));
            if (SkippedByAll(parsed).Count == 0) break;
        }

        var needed = new List<(SyntaxTree Tree, HashSet<int> Skipped)>();
        foreach (var variant in parsed.OrderBy(variant => variant.Skipped.Count))
            if (needed.Count == 0 || !SkippedByAll(needed).IsSubsetOf(variant.Skipped)) needed.Add(variant);
        return needed.Select(variant => variant.Tree).ToList();
    }

    /// <summary>
    /// One variant of a file, and the types that only the others declare. Code that uses those
    /// has to find them, whichever variant it is compiled with.
    /// </summary>
    public static IEnumerable<SyntaxTree> WithAllTypes(List<SyntaxTree> variants, int current)
    {
        yield return variants[current];

        var known = Types(variants[current]).Values.ToHashSet();
        foreach (var variant in variants.Where((_, i) => i != current))
        {
            var types = Types(variant);
            if (known.IsSupersetOf(types.Values)) continue;

            var root = variant.GetRoot().RemoveNodes(types.Keys.Where(type => known.Contains(types[type])), SyntaxRemoveOptions.KeepNoTrivia)!;
            yield return variant.WithRootAndOptions(root, variant.Options);
            known.UnionWith(types.Values);
        }
    }

    /// <summary>The types a file declares, without nested ones, and their full names.</summary>
    private static Dictionary<SyntaxNode, string> Types(SyntaxTree tree) => tree.GetRoot()
        .DescendantNodes(node => node is CompilationUnitSyntax or BaseNamespaceDeclarationSyntax)
        .Where(node => node is BaseTypeDeclarationSyntax or DelegateDeclarationSyntax)
        .ToDictionary(node => node, node => string.Join('.', node.AncestorsAndSelf().Reverse().Select(part => part switch
        {
            BaseNamespaceDeclarationSyntax @namespace => @namespace.Name.ToString(),
            BaseTypeDeclarationSyntax type => type.Identifier.ValueText,
            DelegateDeclarationSyntax type => type.Identifier.ValueText,
            _ => string.Empty,
        })));

    private static HashSet<int> SkippedByAll(List<(SyntaxTree Tree, HashSet<int> Skipped)> variants) =>
        variants.Select(variant => variant.Skipped).Aggregate((a, b) => a.Intersect(b).ToHashSet());

    private static HashSet<int> SkippedLines(SyntaxTree tree) => tree.GetRoot().DescendantTrivia(node => node.ContainsDirectives)
        .Where(trivia => trivia.IsKind(SyntaxKind.DisabledTextTrivia))
        .Select(trivia => tree.GetLineSpan(trivia.FullSpan))
        .SelectMany(span => Enumerable.Range(span.StartLinePosition.Line, span.EndLinePosition.Line - span.StartLinePosition.Line))
        .ToHashSet();
}
