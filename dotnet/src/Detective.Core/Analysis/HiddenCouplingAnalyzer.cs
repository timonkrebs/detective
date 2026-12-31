using Detective.Core.Git;
using Detective.Core.Model;

namespace Detective.Core.Analysis;

/// <summary>
/// Finds files that keep changing together although neither uses the other, for example
/// because they repeat the same logic. Whoever changes only one of them gets no hint from
/// the compiler. New compared to the original: it combines the two kinds of coupling.
/// </summary>
public static class HiddenCouplingAnalyzer
{
    // Whoever changes one of these limits: the README, the help of the CLI, the descriptions of the MCP tools and the
    // Angular app (help texts, start value of the slider) name them, too.

    /// <summary>By chance, files change together once or twice, but hardly this often.</summary>
    public const int DefaultMinTogether = 5;

    /// <summary>With a smaller share, a file that changes all the time would be coupled to everything.</summary>
    private const int MinPercent = 20;

    /// <summary>Commits that change more files, such as a new code style, say nothing about any two of them.</summary>
    internal const int MaxFilesPerCommit = 30;

    /// <param name="deps">The files each analyzed file uses.</param>
    /// <param name="module">Only pairs with a file in this module or folder; if empty, those of all modules.</param>
    public static List<HiddenCoupling> Calc(
        string log, Dictionary<string, List<string>> deps, Config config, int minTogether, Limits limits, string module = "")
    {
        var inModule = HotspotAnalyzer.ModuleFilter(module, config.Scopes);
        var inAnyModule = HotspotAnalyzer.ModuleFilter("", config.Scopes);
        var commits = new Dictionary<string, int>();
        var together = new Dictionary<(string A, string B), int>();

        GitLogParser.Parse(log, entry =>
        {
            if (entry.Body.Count > MaxFilesPerCommit) return;
            // Leaves out deleted files, and those in languages without analysis: nothing is known about what they use.
            var files = entry.Body.Select(change => change.Path)
                .Where(file => deps.ContainsKey(file) && (inAnyModule(file) || inModule(file)))
                .Distinct().Order(StringComparer.Ordinal).ToList();

            for (var i = 0; i < files.Count; i++)
            {
                commits[files[i]] = commits.GetValueOrDefault(files[i]) + 1;
                foreach (var other in files.Skip(i + 1))
                    together[(files[i], other)] = together.GetValueOrDefault((files[i], other)) + 1;
            }
        }, new ParseOptions { Limits = limits, Filter = config.Filter });

        return (from pair in together
                let files = pair.Key
                where pair.Value >= minTogether && !deps[files.A].Contains(files.B) && !deps[files.B].Contains(files.A)
                      && (inModule(files.A) || inModule(files.B))
                let result = new HiddenCoupling(files.A, files.B, pair.Value, commits[files.A] + commits[files.B] - pair.Value)
                where result.Percent >= MinPercent
                orderby result.Percent descending, result.Together descending
                select result).ToList();
    }
}
