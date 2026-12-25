using Detective.Core.Git;
using Detective.Core.Model;

namespace Detective.Core.Analysis;

/// <summary>
/// Finds files that a change may have forgotten, because in the past they nearly always changed
/// along with one that it does change: a copy of the same logic, for example, or its tests.
/// </summary>
public static class MissingFilesAnalyzer
{
    // Strict, because hints nobody needs make people ignore the others, too. In the history of
    // MemoizR these limits would have given a hint for every 14th change; 80 % for every fourth.
    private const int MinChanges = 5;
    private const int MinPercent = 90;

    /// <param name="log">The history before the change, see <see cref="GitLogProvider.GetMainLine"/>.</param>
    /// <param name="changed">The changed files, see <see cref="BranchChanges.Files"/>.</param>
    /// <param name="exists">Tells whether a file is still there.</param>
    public static List<MissingFile> Calc(
        string log, Dictionary<string, string> changed, Config config, Limits limits, Func<string, bool> exists)
    {
        var changedNow = changed.Values.ToHashSet();
        var commits = new Dictionary<string, int>();
        var together = new Dictionary<(string Changed, string Other), int>();
        GitLogParser.Parse(log, entry =>
        {
            if (entry.Body.Count > HiddenCouplingAnalyzer.MaxFilesPerCommit) return;
            var files = entry.Body.Select(file => file.Path).ToHashSet();
            foreach (var file in files.Where(changedNow.Contains))
            {
                commits[file] = commits.GetValueOrDefault(file) + 1;
                foreach (var other in files.Where(other => !changedNow.Contains(other)))
                    together[(file, other)] = together.GetValueOrDefault((file, other)) + 1;
            }
        }, new ParseOptions { Limits = limits, Filter = config.Filter, NewNames = changed });

        return (from pair in together
                let hint = new MissingFile(pair.Key.Other, pair.Key.Changed, pair.Value, commits[pair.Key.Changed])
                where hint.Changes >= MinChanges && hint.Percent >= MinPercent
                orderby hint.Percent descending, hint.Together descending
                select hint)
            .DistinctBy(hint => hint.File) // the strongest reason is enough
            .Where(hint => exists(hint.File))
            .ToList();
    }
}
