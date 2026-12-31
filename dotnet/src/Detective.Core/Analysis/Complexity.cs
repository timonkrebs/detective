using Detective.Core.Roslyn;
using Detective.Core.TypeScript;

namespace Detective.Core.Analysis;

internal static class Complexity
{
    public static bool IsKnownFor(string fileName) => fileName.EndsWith(".cs") || fileName.EndsWith(".ts");

    /// <summary>The cyclomatic complexity of a source file in the language its name stands for.</summary>
    public static int Of(string fileName, string sourceCode) =>
        fileName.EndsWith(".cs") ? CSharpComplexityAnalyzer.CyclomaticComplexity(sourceCode)
        : fileName.EndsWith(".ts") ? TypeScriptComplexityAnalyzer.CyclomaticComplexity(sourceCode)
        : 1; // Nothing is known about other languages; treat them as neutral.
}
