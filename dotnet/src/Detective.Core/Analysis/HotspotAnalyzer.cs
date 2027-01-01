using Detective.Core.Git;
using Detective.Core.Infrastructure;
using Detective.Core.Model;
using Detective.Core.Roslyn;

namespace Detective.Core.Analysis;

/// <summary>
/// Hotspots = change frequency × complexity. A complex file changed often is a
/// higher risk for bugs. Port of <c>hotspot.ts</c>; complexity is known for C#
/// and TypeScript.
/// </summary>
public sealed class HotspotAnalyzer
{
    private readonly string _repoPath;
    private readonly Func<string, bool> _exists;

    /// <param name="exists">Tells whether a file is still there.</param>
    public HotspotAnalyzer(string repoPath, Func<string, bool> exists)
    {
        _repoPath = repoPath;
        _exists = exists;
    }

    private sealed class Hotspot
    {
        public int Commits;
        public int ChangedLines;
        public int Complexity;
        public int Score;
    }

    public HotspotResult FindHotspotFiles(string log, Config config, HotspotCriteria criteria, Limits limits)
    {
        var hotspots = AnalyzeLogs(log, config, criteria, limits);

        var filtered = new List<FlatHotspot>();
        foreach (var (fileName, h) in hotspots)
        {
            h.Score = h.Complexity == -1 ? -1 : h.Complexity * h.Commits;
            if (h.Score >= criteria.MinScore)
                filtered.Add(new FlatHotspot
                {
                    FileName = fileName,
                    Commits = h.Commits,
                    ChangedLines = h.ChangedLines,
                    Complexity = h.Complexity,
                    Score = h.Score,
                });
        }

        filtered.Sort((a, b) => b.Score.CompareTo(a.Score));
        return new HotspotResult { Hotspots = filtered };
    }

    public AggregatedHotspotsResult AggregateHotspots(string log, Config config, HotspotCriteria criteria, Limits limits)
    {
        var phase1 = new HotspotCriteria { Module = criteria.Module, Metric = criteria.Metric, MinScore = 0 };
        var hotspots = FindHotspotFiles(log, config, phase1, limits).Hotspots;

        var modules = new ModuleMap(config.Scopes);
        var scores = hotspots.ToLookup(h => modules.IndexOf(h.FileName), h => h.Score);
        var allScores = scores.Where(module => module.Key >= 0).SelectMany(module => module).ToList();
        double maxScore = allScores.Append(0).Max();
        var minScore = allScores.Count > 0 ? allScores.Min() : double.MaxValue;

        var warningBoundary = maxScore * (criteria.MinScore / 100.0);
        var hotspotBoundary = warningBoundary + (maxScore - warningBoundary) / 2;

        var aggregated = new List<AggregatedHotspot>();
        for (var i = 0; i < config.Scopes.Count; i++)
        {
            int countWarning = 0, countHotspot = 0, countOk = 0;
            foreach (var s in scores[i])
            {
                if (s >= hotspotBoundary) countHotspot++;
                else if (s >= warningBoundary) countWarning++;
                else countOk++;
            }

            var display = PathUtils.ToDisplayFolder(config.Scopes[i]);
            aggregated.Add(new AggregatedHotspot
            {
                Parent = PathUtils.Dirname(display),
                Module = display,
                // Total scored files in the module — a distinct aggregate (not a
                // duplicate of CountOk), so the sort below reflects module size.
                Count = countOk + countWarning + countHotspot,
                CountOk = countOk,
                CountWarning = countWarning,
                CountHotspot = countHotspot,
            });
        }

        aggregated.Sort((a, b) => b.Count.CompareTo(a.Count));

        return new AggregatedHotspotsResult
        {
            Aggregated = aggregated,
            MaxScore = maxScore,
            MinScore = minScore,
            HotspotBoundary = hotspotBoundary,
            WarningBoundary = warningBoundary,
        };
    }

    private Dictionary<string, Hotspot> AnalyzeLogs(string log, Config config, HotspotCriteria criteria, Limits limits)
    {
        var hotspots = new Dictionary<string, Hotspot>();
        // Without a module, the files outside of all modules count here as well.
        var inModule = string.IsNullOrEmpty(criteria.Module) ? _ => true : ModuleFilter(criteria.Module, config.Scopes);
        var parseOptions = new ParseOptions { Limits = limits, Filter = config.Filter };

        GitLogParser.Parse(log, entry =>
        {
            // Two files of a commit are the same one if the second took over the name of the first later on.
            foreach (var changes in entry.Body.Where(change => inModule(change.Path)).GroupBy(change => change.Path))
            {
                if (!hotspots.TryGetValue(changes.Key, out var hotspot))
                {
                    hotspot = new Hotspot { Complexity = CalcComplexity(changes.Key, criteria) };
                    hotspots[changes.Key] = hotspot;
                }

                hotspot.Commits++;
                hotspot.ChangedLines += changes.Sum(change => change.LinesAdded + change.LinesRemoved);
            }
        }, parseOptions);

        return hotspots;
    }

    /// <summary>
    /// Selects the files of a module, or without one those of all modules. Any other folder can be given as well: then
    /// all files in it count, whatever module they are in. For the folder of a module, <c>/**</c> at the end does this.
    /// </summary>
    internal static Func<string, bool> ModuleFilter(string module, List<string> scopes)
    {
        var modules = new ModuleMap(scopes);
        if (string.IsNullOrEmpty(module)) return file => modules.IndexOf(file) >= 0;

        module = PathUtils.ToPosix(module);
        var withModulesInside = module.EndsWith("/**", StringComparison.Ordinal);
        var folder = PathUtils.NormalizeFolder(withModulesInside ? module[..^3] : module);
        var index = withModulesInside ? -1 : scopes.FindIndex(scope => PathUtils.NormalizeFolder(scope) == folder);
        return index < 0 ? file => file.StartsWith(folder, StringComparison.Ordinal) : file => modules.IndexOf(file) == index;
    }

    private int CalcComplexity(string file, HotspotCriteria criteria)
    {
        // Not in the working tree (e.g. since-deleted file), unreadable or locked -> complexity unknown.
        if (!_exists(file) || SourceFiles.TryRead(_repoPath, file) is not { } sourceCode) return -1;
        try
        {
            return criteria.Metric == ComplexityMetric.Length
                ? CSharpComplexityAnalyzer.CountLines(sourceCode)
                : Complexity.Of(file, sourceCode);
        }
        catch
        {
            // A parse failure must not abort the whole analysis.
            // The -1 sentinel yields score -1 in FindHotspotFiles, so it is excluded
            // from any positive-threshold hotspot list rather than scored misleadingly.
            return -1;
        }
    }
}
