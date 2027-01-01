using System.ComponentModel;
using Detective.Core;
using Detective.Core.Analysis;
using Detective.Core.Model;
using ModelContextProtocol.Server;

namespace Detective.Mcp;

/// <summary>
/// The analyses as tools for AI assistants. The first two are about the files an assistant works on; the others give
/// an overview of the repository.
/// </summary>
/// <param name="findEngine">The engine for the repository of the current request.</param>
internal sealed class DetectiveTools(Func<DetectiveEngine> findEngine)
{
    private const int MaxFiles = 20;
    private const int MaxMessageLength = 150;

    private const string ModuleHelp = "Only this module or folder, with everything in it. Without it: all modules.";
    private const string TopHelp = "The maximum length of the list.";
    private const string CommitsHelp = "Only consider the latest commits, this many. Without it: all.";
    private const string MonthsHelp = "Only consider the commits of the last months, this many. Without it: all.";
    private const string Slow = " In a large repository, the first call and the first one after changes to the code can take a minute.";

    [McpServerTool(Name = "inspect_files", Title = "Inspect files before changing them",
        ReadOnly = true, Idempotent = true, OpenWorld = false, UseStructuredContent = true)]
    [Description("What the code of files does not show. Call this before you change them, with all of them at once, also with those " +
        "that you are about to add. 'earlierChanges' are the commits that changed most of these files, or else the latest; for a " +
        "new file, those count that added a similar one near it. Look at them with 'git show --stat' and then at what matters, " +
        "because they tell how something similar was done and what else belonged to it. " +
        "'changedAlong' names other files, not only code, that changed in many of the latest commits to the file after 'with', " +
        "10 at most: find out whether they have to change this time. Commits of more than 200 files count for neither, a file's " +
        "'largeCommits' says how many there are. For each file, 'bugfixes' are the commits whose message says that they fixed a " +
        "bug, 'trend' tells how much more complex it became lately and through which changes ('git show -m --first-parent' shows " +
        "them, because they can be merges), and 'rules' what it must not use. What is missing left no clear trace in the " +
        "history: that is no proof that there is nothing.")]
    public InspectedFiles InspectFiles(
        [Description("Paths relative to the root of the repository, also of files that you are about to add. A folder stands for " +
            "the files in it. 20 files at most.")] string[] files)
    {
        if (files.Length == 0) throw new ArgumentException("Name the files that you want to change.");
        var engine = Engine();
        var result = engine.Inspect(files, MaxFiles);
        var reports = result.Files.ConvertAll(ToInspectedFile);
        return new InspectedFiles(
            result.RelatedCommits.ConvertAll(ToEarlierChange),
            result.Companions.ConvertAll(file => new ChangedAlong(
                file.FileName, file.With, $"{file.Together} of {file.Commits} commits", ToChange(file.Latest, maxLength: 80))),
            reports,
            reports.Exists(file => file.Trend != null) ? result.Trends!.DescribePeriod() : null,
            Join(result.Note, engine.NoteOnHistory()));
    }

    [McpServerTool(Name = "check_changes", Title = "Check changes before committing them",
        ReadOnly = true, Idempotent = true, OpenWorld = false, UseStructuredContent = true)]
    [Description("Checks the code in 'workingTree' that changed since the current branch left another one, also what is not " +
        "committed yet: call this before you commit or open a pull request. 'possiblyForgotten' names files that changed nearly " +
        "every time along with one of the changed files, but not now. 'newForbiddenDependencies' break a rule of the project; " +
        "without rules, it is missing. With rules, the first call and each one after changes to the code can take a minute or two " +
        "in a large repository.")]
    public CheckedChanges CheckChanges(
        [Description("The branch the changes are meant for, such as origin/main, and not the one to check: that has to be checked " +
            "out. HEAD checks only what is not committed yet. Without it: the main branch of the repository.")] string? branch = null)
    {
        var engine = Engine();
        if (string.IsNullOrWhiteSpace(branch)) branch = engine.FindMainBranch() ?? throw new ArgumentException(
            "No branch has one of the common names, such as main. Name the one the changes are meant for, or HEAD to check only what is not committed yet.");
        var result = engine.Check(branch);
        if (branch.Split('/', 3) is ["refs", _, var name]) branch = name;
        return new CheckedChanges(
            engine.RepoPath,
            $"{ShortHash(result.Base)} on {branch}",
            result.ChangedFiles,
            result.MissingFiles.ConvertAll(file => new PossiblyForgotten(
                file.File, file.ChangedFile, $"{file.Together} of {file.Changes} commits")),
            result.Rules == 0 ? null
                : result.NewViolations.ConvertAll(violation => new Forbidden(violation.File, violation.UsedFile, Describe(violation.Rule))),
            result.Rules == 0 ? null : result.OldViolations.Count,
            Join(NoteOnCheck(engine, result, branch), result.NoteOnCode(), engine.NoteOnHistory()));
    }

    /// <summary>Otherwise, empty lists would look like good news.</summary>
    private static string? NoteOnCheck(DetectiveEngine engine, CheckResult result, string branch) =>
        !engine.HasCode() ? "Nothing was checked: 'filter.files' in the configuration of Detective covers no file of this repository."
        : result.ChangedFiles == 0 ? $"Nothing is different from {branch}. To check another branch, check it out first."
        : result.UncheckedFiles == 0 ? null
        : $"{result.UncheckedFiles} of {result.ChangedFiles} changed files were not checked: 'filter.files' in the configuration only covers " +
          $"{string.Join(", ", engine.Config.Filter.Files)}.";

    [McpServerTool(Name = "hotspots", Title = "Hotspots",
        ReadOnly = true, Idempotent = true, OpenWorld = false, UseStructuredContent = true)]
    [Description("All files, those that are complex and change often first: the best candidates for a refactoring, more tests or " +
        "a careful review. The score is the number of commits times the cyclomatic complexity.")]
    public Hotspots Hotspots(
        [Description(ModuleHelp)] string? module = null, [Description(TopHelp)] int top = 20,
        [Description(CommitsHelp)] int? limitCommits = null, [Description(MonthsHelp)] int? limitMonths = null)
    {
        var engine = Engine();
        var criteria = new HotspotCriteria { Module = engine.FindFolder(module) };
        var files = engine.Hotspots(criteria, LimitsFrom(limitCommits, limitMonths)).Hotspots;
        return new Hotspots(
            files.Count, files.Take(top).Select(file => new Hotspot(file.FileName, file.Score, file.Commits, file.Complexity)).ToList(),
            Join(NoteOnLanguages(engine), engine.NoteOnHistory()));
    }

    [McpServerTool(Name = "bugfix_hotspots", Title = "Bugfix hotspots",
        ReadOnly = true, Idempotent = true, OpenWorld = false, UseStructuredContent = true)]
    [Description("Files where several commits fixed a bug, the largest share of such commits first: the next one may already be in " +
        "there. Only words such as 'fix' in the commit messages tell what fixed a bug, so have a look at them. Commits of more " +
        "than 30 files do not count as a fix.")]
    public BugfixHotspots BugfixHotspots(
        [Description(ModuleHelp)] string? module = null, [Description(TopHelp)] int top = 20,
        [Description("Only files with at least this many fixes.")] int minFixes = BugfixHotspotAnalyzer.DefaultMinFixes,
        [Description(CommitsHelp)] int? limitCommits = null, [Description(MonthsHelp)] int? limitMonths = null)
    {
        var engine = Engine();
        var files = engine.BugfixHotspots(minFixes, engine.FindFolder(module), LimitsFrom(limitCommits, limitMonths));
        return new BugfixHotspots(files.Count, files.Take(top)
            .Select(file => new BugfixHotspot(file.FileName, file.Commits, ToBugfixes(file.Fixes, file.Commits))).ToList(),
            Join(NoteOnLimit(files.Count, minFixes, nameof(minFixes)), engine.NoteOnHistory()));
    }

    [McpServerTool(Name = "trend_analysis", Title = "Trend analysis",
        ReadOnly = true, Idempotent = true, OpenWorld = false, UseStructuredContent = true)]
    [Description("Files that became more complex lately, the largest rise first, each with the change that contributed most. A " +
        "merged pull request is a single change, which 'git show -m --first-parent' shows. 'added' is the day when a file came to " +
        "the main branch in this period; then 'complexityBefore' is that of its first version.")]
    public Trends TrendAnalysis(
        [Description(ModuleHelp)] string? module = null, [Description(TopHelp)] int top = 20,
        [Description("Only consider the latest commits, this many. 0: all. Without any limit: 100.")] int? limitCommits = null,
        [Description("Only consider the commits of the last months, this many.")] int? limitMonths = null)
    {
        var engine = Engine();
        var result = engine.Trends(engine.FindFolder(module), LimitsFrom(limitCommits, limitMonths));
        var rising = result.Files.FindAll(file => file.Rise > 0);
        return new Trends(result.DescribePeriod(), rising.Count, rising.Take(top).Select(file => new RisingFile(
            file.FileName, file.Rise, file.Start.Complexity, file.Now.Complexity, file.Changes.Count,
            ToStep(file.Changes.MaxBy(change => change.Rise)!), Day(file.Added))).ToList(), Join(NoteOnLanguages(engine), engine.NoteOnHistory()));
    }

    [McpServerTool(Name = "hidden_coupling", Title = "Hidden coupling",
        ReadOnly = true, Idempotent = true, OpenWorld = false, UseStructuredContent = true)]
    [Description("Pairs of files that often changed in the same commits although neither uses the other, for example because they " +
        "repeat the same logic, or because one calls the other over the network. No compiler reminds anyone who changes only one " +
        "of them. 'percent' is the share of the commits to one or the other that changed both. Pairs below 20 percent are left " +
        "out, and commits of more than 30 files do not count." + Slow)]
    public HiddenCouplings HiddenCoupling(
        [Description("Only pairs with a file in this module or folder. Without it: all modules. Files that are in no module only " +
            "count if this folder has them.")] string? module = null,
        [Description(TopHelp)] int top = 20,
        [Description("Only pairs that changed together in at least this many commits.")] int minTogether = HiddenCouplingAnalyzer.DefaultMinTogether,
        [Description(CommitsHelp)] int? limitCommits = null, [Description(MonthsHelp)] int? limitMonths = null)
    {
        var engine = Engine();
        var pairs = engine.HiddenCoupling(minTogether, LimitsFrom(limitCommits, limitMonths), engine.FindFolder(module));
        return new HiddenCouplings(pairs.Count, pairs.Take(top)
            .Select(pair => new HiddenCoupling(pair.FileA, pair.FileB, pair.Percent, pair.Together)).ToList(),
            Join(NoteOnLimit(pairs.Count, minTogether, nameof(minTogether)), NoteOnLanguages(engine), engine.NoteOnHistory()));
    }

    [McpServerTool(Name = "module_coupling", Title = "Coupling of the modules",
        ReadOnly = true, Idempotent = true, OpenWorld = false, UseStructuredContent = true)]
    [Description("How the modules of the repository are coupled, to judge the architecture and its boundaries. 'uses' has the " +
        "modules with files that use files of another one and counts these pairs of files, 'changedTogether' the modules that " +
        "changed in the same commits. 'cohesion' is the share of the pairs of files in a module where one uses the other, in " +
        "percent. Modules are projects or folders; '.' has the files that are in no other one." + Slow)]
    public ModuleCoupling ModuleCoupling(
        [Description("Only this module or folder, with everything in it, and what that is coupled with. Without it: all modules.")] string? module = null,
        [Description("The maximum length of each list.")] int top = 30,
        [Description(CommitsHelp)] int? limitCommits = null, [Description(MonthsHelp)] int? limitMonths = null)
    {
        var engine = Engine();
        var wanted = engine.FindModules(module);
        bool IsWanted(params string[] names) => names.Any(wanted.Contains);

        var coupling = engine.Coupling();
        var modules = coupling.Dimensions
            .Select((name, i) => new Module(name, coupling.FileCount[i], coupling.FileCount[i] > 1 ? coupling.Cohesion[i] : null))
            .Where(m => IsWanted(m.Name)).OrderByDescending(m => m.Files).ToList();
        var uses = coupling.Pairs().FindAll(pair => IsWanted(pair.ModuleA, pair.ModuleB));
        var together = engine.ChangeCoupling(LimitsFrom(limitCommits, limitMonths)).Pairs().FindAll(pair => IsWanted(pair.ModuleA, pair.ModuleB));
        var cutOff = new[] { modules.Count, uses.Count, together.Count }.Max() <= top ? null
            : $"The lists are cut off. There are {modules.Count} modules, {uses.Count} pairs where one uses the other and {together.Count} that changed together.";
        return new ModuleCoupling(
            modules.Take(top).ToList(),
            uses.Take(top).Select(pair => new ModuleUse(pair.ModuleA, pair.ModuleB, pair.Count)).ToList(),
            together.Take(top).Select(pair => new ModulePair(pair.ModuleA, pair.ModuleB, pair.Count)).ToList(),
            Join(cutOff, NoteOnLanguages(engine), engine.NoteOnHistory()));
    }

    [McpServerTool(Name = "team_alignment", Title = "Team alignment",
        ReadOnly = true, Idempotent = true, OpenWorld = false, UseStructuredContent = true)]
    [Description("Who changed how many lines of each module, the five largest shares of it: shows whom to ask, and whether the " +
        "boundaries of teams and modules match. The configuration says who is in which team, 'unknown' stands for those who are in " +
        "none; as long as it does not, the result is about persons.")]
    public TeamAlignment TeamAlignment(
        [Description(ModuleHelp)] string? module = null, [Description(TopHelp)] int top = 30,
        [Description("Persons, even if there are teams.")] bool byPerson = false,
        [Description(CommitsHelp)] int? limitCommits = null, [Description(MonthsHelp)] int? limitMonths = null)
    {
        var engine = Engine();
        var wanted = engine.FindModules(module);
        var limits = LimitsFrom(limitCommits, limitMonths);
        var result = engine.TeamAlignment(byPerson, limits);
        if (!byPerson && result.Teams.All(team => team == "unknown")) result = engine.TeamAlignment(byPerson = true, limits);

        var modules = (from entry in result.Modules
                       let lines = entry.Value.Changes.Values.Sum()
                       where lines > 0 && wanted.Contains(entry.Key)
                       orderby lines descending
                       let shares = from change in entry.Value.Changes
                                    orderby change.Value descending
                                    select new Share(change.Key, (int)Math.Round(100.0 * change.Value / lines))
                       select new ModuleTeams(entry.Key, lines, shares.Take(5).ToList())).ToList();
        return new TeamAlignment(byPerson, modules.Count, modules.Take(top).ToList(), engine.NoteOnHistory());
    }

    /// <summary>The code can have changed since the last request, usually because of the assistant itself.</summary>
    private DetectiveEngine Engine()
    {
        var engine = findEngine();
        engine.EnsureWorkTree();
        engine.Refresh();
        return engine;
    }

    /// <summary>Otherwise nobody knows whether everything is fine or the limit was too strict.</summary>
    private static string? NoteOnLimit(int count, int limit, string argument) =>
        count > 0 || limit <= 1 ? null : $"Nothing reaches the limits. With a smaller '{argument}', there may be weaker signs.";

    /// <summary>The configuration can name files in any language, but then some of the analyses have nothing to say about them.</summary>
    private static string? NoteOnLanguages(DetectiveEngine engine) => !engine.HasUnknownCode() ? null
        : "Detective only understands C# and TypeScript. For the other files that the configuration covers, it does not know what they use, " +
          "and their complexity counts as 1.";

    private static string? Join(params string?[] notes) =>
        string.Join(' ', notes.Where(note => note != null)) is { Length: > 0 } text ? text : null;

    private static Limits LimitsFrom(int? commits, int? months) => new() { LimitCommits = commits, LimitMonths = months };

    private static InspectedFile ToInspectedFile(FileReport file) => new(
        file.FileName, file.Note, file.Module, file.Complexity, file.Commits,
        file.LargeCommits > 0 ? file.LargeCommits : null, Day(file.LastChange),
        file.Fixes.Count > 0 ? ToBugfixes(file.Fixes, file.Commits!.Value) : null,
        file.Trend is { Rise: > 0 } trend ? ToTrend(trend) : null,
        NullIfEmpty(file.Rules.ConvertAll(rule => Describe(rule) + Explain(rule, file.FileName))));

    private static EarlierChange ToEarlierChange(RelatedCommit change)
    {
        var (commit, date, message) = ToChange(change.Commit);
        var changed = change.AlsoChanged.Take(10).ToList();
        var added = change.AlsoAdded.Take(5).ToList();
        var others = change.AlsoChanged.Count + change.AlsoAdded.Count - changed.Count - added.Count;
        return new EarlierChange(
            commit, date, message, change.Common, NullIfEmpty(changed), NullIfEmpty(added), others > 0 ? others : null);
    }

    private static List<T>? NullIfEmpty<T>(List<T> list) => list.Count > 0 ? list : null;

    private static Bugfixes ToBugfixes(List<Bugfix> fixes, int commits) => new(
        (int)Math.Round(100.0 * fixes.Count / commits), fixes.Count,
        fixes.Take(3).Select(fix => ToChange(new CommitInfo(fix.Commit, fix.Date, fix.Message))).ToList());

    private static Change ToChange(CommitInfo commit, int maxLength = MaxMessageLength) =>
        new(ShortHash(commit.Hash), TrendResult.ToDay(commit.Date), Shorten(commit.Message, maxLength));

    private static Trend ToTrend(FileTrend file) => new(
        file.Start.Complexity, file.Now.Complexity,
        file.Changes.Where(change => change.Rise > 0).OrderByDescending(change => change.Rise).Take(3).Select(ToStep).ToList());

    private static Step ToStep(FileVersion change) =>
        new(ShortHash(change.Commit), TrendResult.ToDay(change.Date), change.Rise, Shorten(change.Message));

    private static string ShortHash(string commit) => commit[..7];

    private static string? Day(DateTimeOffset? date) => date == null ? null : TrendResult.ToDay(date.Value);

    private static string Describe(DependencyRule rule) => $"{rule.From} must not use {rule.To}";

    /// <summary>
    /// Otherwise "plugins/* must not use plugins/*" would say that a file must not use the others next to it, and so would
    /// "Core/Model must not use Core".
    /// </summary>
    private static string Explain(DependencyRule rule, string file)
    {
        const string same = "what is in the same folder may use each other";
        return (rule.From + rule.To).AsSpan().ContainsAny("*!") ? $" (* stands for any folder, ! for everything outside of one; {same})"
            : DependencyRules.IsAboutOwnFolder(rule, file) ? $" ({same})"
            : "";
    }

    private static string Shorten(string message, int max = MaxMessageLength)
    {
        if (message.Length <= max) return message;
        return message[..(char.IsHighSurrogate(message[max - 1]) ? max - 1 : max)] + "…"; // no half of an emoji
    }
}
