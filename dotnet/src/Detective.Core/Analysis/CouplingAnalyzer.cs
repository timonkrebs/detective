using Detective.Core.Infrastructure;
using Detective.Core.Model;

namespace Detective.Core.Analysis;

/// <summary>
/// Static (dependency based) coupling between modules, plus per-module cohesion.
/// Port of <c>coupling.ts</c> + <c>module-info.ts</c>, fed by the Roslyn
/// dependency map instead of Sheriff.
/// </summary>
public static class CouplingAnalyzer
{
    public static CouplingResult Calc(Dictionary<string, List<string>> deps, Config config)
    {
        var files = deps.Keys.ToList();
        var scopes = config.Scopes;
        var modules = scopes.Select(PathUtils.NormalizeFolder).ToList();

        var size = modules.Count;
        var matrix = Matrix.Empty(size);

        for (var i = 0; i < size; i++)
            for (var j = 0; j < size; j++)
                matrix[i][j] = CalcCell(files, deps, modules[i], modules[j]);

        return new CouplingResult
        {
            Groups = config.Groups,
            Dimensions = scopes,
            FileCount = CalcFileCount(deps, scopes),
            Cohesion = modules.Select(module => CalcCohesion(deps, module)).ToList(),
            Matrix = matrix,
        };
    }

    /// <summary>Number of analyzed files per scope.</summary>
    public static List<int> CalcFileCount(Dictionary<string, List<string>> deps, List<string> scopes) =>
        scopes.Select(PathUtils.NormalizeFolder)
            .Select(module => deps.Keys.Count(file => file.StartsWith(module, StringComparison.Ordinal)))
            .ToList();

    private static int CalcCell(List<string> files, Dictionary<string, List<string>> deps, string row, string col)
    {
        var count = 0;
        foreach (var file in files)
            if (file.StartsWith(row, StringComparison.Ordinal))
                count += deps[file].Count(imp => imp.StartsWith(col, StringComparison.Ordinal));
        return count;
    }

    /// <summary>
    /// Share of the module's file pairs that are connected. Pairs, not imports: C# files
    /// often use each other mutually, which would count twice and exceed 100 %.
    /// </summary>
    private static int CalcCohesion(Dictionary<string, List<string>> deps, string module)
    {
        var files = deps.Keys.Where(file => file.StartsWith(module, StringComparison.Ordinal)).ToList();
        var connected = files
            .SelectMany(file => deps[file], (file, import) => (file, import))
            .Where(edge => edge.import.StartsWith(module, StringComparison.Ordinal))
            .Select(edge => string.CompareOrdinal(edge.file, edge.import) < 0 ? edge : (edge.import, edge.file))
            .Distinct()
            .Count();

        var maxPairs = files.Count * (files.Count - 1) / 2.0;
        return PathUtils.ToPercent(maxPairs > 0 ? connected / maxPairs : 1);
    }
}
