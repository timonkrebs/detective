namespace Detective.Core.TypeScript;

/// <summary>
/// Cyclomatic complexity of TypeScript. It counts the same as <see cref="Roslyn.CSharpComplexityAnalyzer"/>
/// does, so that hotspots in both languages can be compared.
/// </summary>
public static class TypeScriptComplexityAnalyzer
{
    public static int CyclomaticComplexity(string sourceCode)
    {
        var tokens = TypeScriptLexer.Tokenize(sourceCode);
        var positions = Enumerable.Range(0, tokens.Count).ToList();
        var inTypes = positions.Where(i => tokens[i].Is("extends") && !IsMember(tokens, i) && !IsAt(tokens, i + 1, ":"))
            .Select(i => FindConditionalType(tokens, i)).ToHashSet();
        return 1 + positions.Count(i => IsDecision(tokens, i) && !inTypes.Contains(i));
    }

    private static bool IsDecision(List<Token> tokens, int i)
    {
        if (tokens[i].Kind is not (TokenKind.Name or TokenKind.Punctuation)) return false;
        return tokens[i].Text switch
        {
            "&&" or "||" => true,
            "?" => IsConditional(tokens, i),
            "catch" => IsAt(tokens, i - 1, "}"),
            "if" or "while" => IsAt(tokens, i + 1, "(") && !IsMember(tokens, i), // "do" has a "while", too
            "for" => (IsAt(tokens, i + 1, "(") || IsAt(tokens, i + 1, "await")) && !IsMember(tokens, i),
            "case" => !IsAt(tokens, i + 1, ":") && !IsMember(tokens, i),
            _ => false,
        };
    }

    /// <summary>False when the question mark makes something optional: <c>name?: string</c>, <c>method?(): void</c>.</summary>
    private static bool IsConditional(List<Token> tokens, int i)
    {
        if (i + 1 == tokens.Count) return false;
        var next = tokens[i + 1];
        if (next.Kind == TokenKind.Punctuation && next.Text is ":" or ")" or "," or "]" or ";" or "=" or "}") return false;
        return !(next.Is("(") || next.Is("<")) || tokens[i].IsAfterSpace || next.IsAfterSpace;
    }

    /// <summary>The question mark in <c>T extends string ? A : B</c>. That is a type, not a branch in the code.</summary>
    private static int? FindConditionalType(List<Token> tokens, int extends)
    {
        var depth = 0;
        for (var i = extends + 1; i < tokens.Count; i++)
        {
            if (tokens[i].Kind != TokenKind.Punctuation) continue;
            var text = tokens[i].Text;
            if (depth == 0 && text == "?") return i;
            if (depth == 0 && text is ";" or "," or "=") return null;
            if (depth == 0 && text == "{" && i > extends + 1 && tokens[i - 1].Text is not ("|" or "&" or "=>" or "readonly" or "keyof")) return null; // class A extends B {
            if (tokens[i].Opens || text == "<") depth++;
            else if ((tokens[i].Closes || text == ">") && --depth < 0) return null;
        }
        return null;
    }

    private static bool IsMember(List<Token> tokens, int i) => IsAt(tokens, i - 1, ".") || IsAt(tokens, i - 1, "?.");

    private static bool IsAt(List<Token> tokens, int i, string text) => i >= 0 && i < tokens.Count && tokens[i].Is(text);
}
