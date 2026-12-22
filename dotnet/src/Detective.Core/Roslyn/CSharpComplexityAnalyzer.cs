using Detective.Core.Model;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Detective.Core.Roslyn;

/// <summary>
/// Roslyn-powered code metrics for C#. Replaces the TypeScript-compiler based
/// <c>complexity.ts</c>/x-ray analyzers from the original tool. Cyclomatic
/// complexity counts decision points (if/while/for/foreach/case/catch, the
/// ternary and switch-expression arms, and the <c>&amp;&amp;</c>/<c>||</c> operators).
/// Code in every branch of <c>#if</c> counts: whoever changes the file has to read all of it.
/// </summary>
public static class CSharpComplexityAnalyzer
{
    public static int CyclomaticComplexity(string sourceCode) => CyclomaticComplexity(Nodes(sourceCode));

    private static int CyclomaticComplexity(List<SyntaxNode> nodes) => 1 + Count(nodes, node => node
        is IfStatementSyntax or WhileStatementSyntax or DoStatementSyntax or ForStatementSyntax
        or CommonForEachStatementSyntax or CatchClauseSyntax or ConditionalExpressionSyntax
        or CaseSwitchLabelSyntax or CasePatternSwitchLabelSyntax or SwitchExpressionArmSyntax
        || node.IsKind(SyntaxKind.LogicalAndExpression) || node.IsKind(SyntaxKind.LogicalOrExpression));

    /// <summary>Rich per-file metrics used by the x-ray view.</summary>
    public static CodeMetrics FileMetrics(string sourceCode, string filePath)
    {
        var nodes = Nodes(sourceCode);
        return new CodeMetrics
        {
            FilePath = filePath,
            Lines = CountLines(sourceCode),
            CyclomaticComplexity = CyclomaticComplexity(nodes),
            MethodCount = Count(nodes, node => node is BaseMethodDeclarationSyntax),
            // For Roslyn, the "extension(...) { }" blocks of C# 14 are type declarations as well.
            TypeCount = Count(nodes, node => node is TypeDeclarationSyntax and not ExtensionBlockDeclarationSyntax),
            MaxNestingDepth = Max(nodes.Where(AddsLevel), node => node.AncestorsAndSelf().Count(AddsLevel)),
            MaxMethodLength = Max(nodes.OfType<BaseMethodDeclarationSyntax>(), method => CountLines(method.ToString())),
        };
    }

    /// <summary>The syntax nodes of a file; when it has several variants, their common nodes are repeated.</summary>
    private static List<SyntaxNode> Nodes(string sourceCode)
    {
        return ConditionalCode.Parse(sourceCode, Options()).SelectMany(variant => variant.GetRoot().DescendantNodes()).ToList();

        // No symbol, all, each alone, all but one: that reaches the code behind nearly every condition.
        IEnumerable<CSharpParseOptions> Options()
        {
            yield return CSharpParseOptions.Default;

            var symbols = CSharpSyntaxTree.ParseText(sourceCode).GetRoot().DescendantTrivia(node => node.ContainsDirectives)
                .Select(trivia => trivia.GetStructure()).OfType<ConditionalDirectiveTriviaSyntax>()
                .SelectMany(directive => directive.Condition.DescendantNodesAndSelf().OfType<IdentifierNameSyntax>())
                .Select(symbol => symbol.Identifier.ValueText).Distinct().ToList();
            yield return CSharpParseOptions.Default.WithPreprocessorSymbols(symbols);
            foreach (var symbol in symbols) yield return CSharpParseOptions.Default.WithPreprocessorSymbols(symbol);
            foreach (var symbol in symbols) yield return CSharpParseOptions.Default.WithPreprocessorSymbols(symbols.Where(s => s != symbol));
        }
    }

    /// <summary>Counts what stands at the same place in the file only once.</summary>
    private static int Count(List<SyntaxNode> nodes, Func<SyntaxNode, bool> counts) => nodes.Where(counts).Select(node => node switch
    {
        // "a && b && c" are two nodes that both start at a, and attributes or modifiers can depend on a symbol.
        BinaryExpressionSyntax binary => binary.OperatorToken.SpanStart,
        TypeDeclarationSyntax type => type.Keyword.SpanStart,
        BaseMethodDeclarationSyntax method => method.ParameterList.SpanStart,
        _ => node.SpanStart,
    }).Distinct().Count();

    private static int Max<T>(IEnumerable<T> nodes, Func<T, int> value) => nodes.Select(value).DefaultIfEmpty().Max();

    public static int CountLines(string text)
    {
        if (string.IsNullOrEmpty(text)) return 0;
        var lines = 1;
        foreach (var c in text) if (c == '\n') lines++;
        return lines;
    }

    /// <summary>Whether a control statement counts for the nesting depth. Braces make no difference.</summary>
    private static bool AddsLevel(SyntaxNode node) => node switch
    {
        // "else if" and "using" directly below another "using" continue on the same level.
        IfStatementSyntax { Parent: ElseClauseSyntax } or UsingStatementSyntax { Parent: UsingStatementSyntax } => false,
        IfStatementSyntax or SwitchStatementSyntax or ForStatementSyntax or CommonForEachStatementSyntax
            or WhileStatementSyntax or DoStatementSyntax or TryStatementSyntax or UsingStatementSyntax or LockStatementSyntax => true,
        _ => false,
    };
}
