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
    public static List<SyntaxTree> Parse(string text, IEnumerable<CSharpParseOptions> options)
    {
        var parsed = new List<(SyntaxTree Tree, HashSet<int> Skipped)>();
        foreach (var option in options)
        {
            var tree = CSharpSyntaxTree.ParseText(text, option);
            parsed.Add((tree, SkippedLines(tree)));
            if (SkippedByAll(parsed).Count == 0) break;
        }

        var needed = new List<(SyntaxTree Tree, HashSet<int> Skipped)>();
        foreach (var variant in parsed.OrderBy(variant => variant.Skipped.Count))
            if (needed.Count == 0 || !SkippedByAll(needed).IsSubsetOf(variant.Skipped)) needed.Add(variant);
        return needed.Select(variant => variant.Tree).ToList();
    }

    /// <summary>The variant of a file for each of the options. Those that make no difference to it share one.</summary>
    public static SyntaxTree[] ParseAll(string text, IReadOnlyList<CSharpParseOptions> options, string file)
    {
        var first = CSharpSyntaxTree.ParseText(text, options[0], file);
        var symbols = Symbols(first);
        var variants = new Dictionary<string, SyntaxTree> { [Defined(options[0])] = first };
        return options.Select(option => variants.TryGetValue(Defined(option), out var known)
            ? known
            : variants[Defined(option)] = CSharpSyntaxTree.ParseText(text, option, file)).ToArray();

        string Defined(CSharpParseOptions option) => string.Join(' ', option.PreprocessorSymbolNames.Where(symbols.Contains));
    }

    /// <summary>The symbols in the conditions of a file, also of those in a branch the parser skipped.</summary>
    public static HashSet<string> Symbols(SyntaxTree tree) => tree.GetRoot().DescendantTrivia(node => node.ContainsDirectives)
        .Select(trivia => trivia.GetStructure()).OfType<ConditionalDirectiveTriviaSyntax>()
        .SelectMany(directive => directive.Condition.DescendantNodesAndSelf().OfType<IdentifierNameSyntax>())
        .Select(symbol => symbol.Identifier.ValueText).ToHashSet();

    private static HashSet<int> SkippedByAll(List<(SyntaxTree Tree, HashSet<int> Skipped)> variants) =>
        variants.Select(variant => variant.Skipped).Aggregate((a, b) => a.Intersect(b).ToHashSet());

    private static HashSet<int> SkippedLines(SyntaxTree tree) => tree.GetRoot().DescendantTrivia(node => node.ContainsDirectives)
        .Where(trivia => trivia.IsKind(SyntaxKind.DisabledTextTrivia))
        .Select(trivia => tree.GetLineSpan(trivia.FullSpan))
        .SelectMany(span => Enumerable.Range(span.StartLinePosition.Line, span.EndLinePosition.Line - span.StartLinePosition.Line))
        .ToHashSet();
}
