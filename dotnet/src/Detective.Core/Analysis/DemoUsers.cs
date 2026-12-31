namespace Detective.Core.Analysis;

/// <summary>Take the place of the authors in demo mode.</summary>
internal static class DemoUsers
{
    private static readonly string[] Names = ["Max Muster", "John Doe", "Jane Doe", "Maria Muster"];

    public static string Of(int commit) => Names[commit % Names.Length];
}
