using System.Text.RegularExpressions;
using Detective.Core.Git;
using Detective.Core.Model;

namespace Detective.Core.Analysis;

/// <summary>
/// Finds files where a large share of the changes fixed a bug: the next one may already be in there.
/// The mere number of fixes would often show the files that change the most, as the hotspots do.
/// New compared to the original.
/// </summary>
public static partial class BugfixHotspotAnalyzer
{
    // Whoever changes this: the README, the help of the CLI and the Angular app (start value of the slider) name it, too.

    /// <summary>With fewer, the share says little: one fix is enough for 100% of a file's only change.</summary>
    public const int DefaultMinFixes = 3;

    /// <param name="module">Only the files of this module or folder; if empty, those of all modules.</param>
    /// <param name="exists">Tells whether a file is still there.</param>
    public static List<BugfixHotspot> Calc(
        string log, Config config, int minFixes, string module, Limits limits, Func<string, bool> exists)
    {
        var inModule = HotspotAnalyzer.ModuleFilter(module, config.Scopes);
        var (commits, fixes) = Count(log, config, limits);

        return (from file in fixes
                where file.Value.Count >= minFixes && inModule(file.Key) && exists(file.Key)
                let hotspot = new BugfixHotspot(file.Key, commits[file.Key], file.Value)
                orderby hotspot.Percent descending, hotspot.Fixes.Count descending
                select hotspot).ToList();
    }

    /// <summary>For each file, how many commits changed it, and those of them that fixed a bug.</summary>
    internal static (Dictionary<string, int> Commits, Dictionary<string, List<Bugfix>> Fixes) Count(string log, Config config, Limits limits)
    {
        var commits = new Dictionary<string, int>();
        var fixes = new Dictionary<string, List<Bugfix>>();
        GitLogParser.Parse(log, entry =>
        {
            // A commit that changes more files, such as a new code style, hardly fixed a bug in each of them.
            var fix = entry.Body.Count <= HiddenCouplingAnalyzer.MaxFilesPerCommit && IsFix(entry.Header.Message)
                ? new Bugfix(entry.Header.Date, entry.Header.Hash, entry.Header.Message)
                : null;
            foreach (var file in entry.Body.Select(change => change.Path).Distinct())
            {
                commits[file] = commits.GetValueOrDefault(file) + 1;
                if (fix == null) continue;
                if (!fixes.TryGetValue(file, out var ofFile)) fixes[file] = ofFile = new List<Bugfix>();
                ofFile.Add(fix);
            }
        }, new ParseOptions { Limits = limits, Filter = config.Filter });
        return (commits, fixes);
    }

    private static bool IsFix(string message) =>
        FixWords().IsMatch(message) && !OtherPurpose().IsMatch(message) && !TestsOrBuild().IsMatch(message);

    [GeneratedRegex(@"\b((bug|hot)?fix(e[sd]|ing)?|bugs?)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex FixWords();

    /// <summary>
    /// Conventional Commits begin with their type: "test: fix …" does not fix a bug. And who reverts a fix brings the bug back.
    /// Azure DevOps writes "Merged PR 12: " in front of a squashed pull request.
    /// </summary>
    [GeneratedRegex(@"^(Merged PR \d+: )?" +
        @"(Revert ""|(feat|feature|docs?|tests?|chore|build|ci|style|refactor|perf|revert)(\([^)]*\))?!?:)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex OtherPurpose();

    /// <summary>"Fix the tests" or "Build fix" and nothing else: what the types "test" and "build" say in Conventional Commits.</summary>
    [GeneratedRegex(@"^(Merged PR \d+: )?(fix(e[sd]|ing)? )?((the|all|some|another|small|unit|failing|broken|flaky) )*" +
        @"(tests?|builds?|compile errors?)( fix(e[sd])?)?\W*(\(#\d+\))?$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex TestsOrBuild();
}
