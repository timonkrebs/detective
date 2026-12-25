using Detective.Core.Infrastructure;
using Detective.Core.Model;

namespace Detective.Core.Analysis;

/// <summary>
/// Static (dependency based) coupling between modules, plus per-module cohesion.
/// Port of <c>coupling.ts</c> + <c>module-info.ts</c>, fed by the engine's
/// own dependency map instead of Sheriff.
/// </summary>
public static class CouplingAnalyzer
{
    public static CouplingResult Calc(Dictionary<string, List<string>> deps, Config config)
    {
        var scopes = config.Scopes;
        var modules = new ModuleMap(scopes);
        var files = deps.Keys.ToLookup(modules.IndexOf);

        var matrix = Matrix.Empty(scopes.Count);
        for (var row = 0; row < scopes.Count; row++)
            foreach (var col in files[row].SelectMany(file => deps[file]).Select(modules.IndexOf))
                if (col >= 0) matrix[row][col]++;

        return new CouplingResult
        {
            Groups = config.Groups,
            Dimensions = scopes,
            FileCount = CalcFileCount(deps, scopes),
            Cohesion = scopes.Select((_, module) => CalcCohesion(deps, files[module].ToHashSet(StringComparer.Ordinal))).ToList(),
            Matrix = matrix,
        };
    }

    /// <summary>Number of analyzed files per scope.</summary>
    public static List<int> CalcFileCount(Dictionary<string, List<string>> deps, List<string> scopes)
    {
        var files = deps.Keys.ToLookup(new ModuleMap(scopes).IndexOf);
        return scopes.Select((_, module) => files[module].Count()).ToList();
    }

    /// <summary>
    /// Share of the module's file pairs that are connected. Pairs, not imports: C# files
    /// often use each other mutually, which would count twice and exceed 100 %.
    /// </summary>
    private static int CalcCohesion(Dictionary<string, List<string>> deps, HashSet<string> files)
    {
        var connected = files
            .SelectMany(file => deps[file], (file, import) => (file, import))
            .Where(edge => files.Contains(edge.import))
            .Select(edge => string.CompareOrdinal(edge.file, edge.import) < 0 ? edge : (edge.import, edge.file))
            .Distinct()
            .Count();

        var maxPairs = files.Count * (files.Count - 1) / 2.0;
        return PathUtils.ToPercent(maxPairs > 0 ? connected / maxPairs : 1);
    }
}
