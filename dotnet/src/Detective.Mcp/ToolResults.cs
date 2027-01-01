namespace Detective.Mcp;

// What the tools return, for readers who pay for every word: lists are short, days are enough for dates, and what
// is null gets left out. Claude Code, for example, shows its model only the description and the arguments of a tool.
// So the names have to speak for themselves here, or the description of the tool has to explain them.

internal sealed record InspectedFiles(
    List<EarlierChange> EarlierChanges, List<ChangedAlong> ChangedAlong, List<InspectedFile> Files, string? TrendPeriod = null,
    string? Note = null);

internal sealed record InspectedFile(
    string File, string? Note = null, string? Module = null, int? Complexity = null, int? Commits = null, int? LargeCommits = null,
    string? LastChange = null, Bugfixes? Bugfixes = null, Trend? Trend = null, List<string>? Rules = null);

internal sealed record ChangedAlong(string File, string With, string Together, Change Latest);

internal sealed record EarlierChange(
    string Commit, string Date, string Message, int OfTheseFiles, List<string>? AlsoChanged = null, List<string>? AlsoAdded = null,
    int? MoreFiles = null);

internal sealed record Change(string Commit, string Date, string Message);

internal sealed record Bugfixes(int Percent, int Commits, List<Change> Latest);

internal sealed record Trend(int ComplexityBefore, int ComplexityAfter, List<Step> BiggestSteps);

internal sealed record Step(string Commit, string Date, int Rise, string Message);

internal sealed record CheckedChanges(
    string WorkingTree, string ComparedWith, int ChangedFiles, List<PossiblyForgotten> PossiblyForgotten,
    List<Forbidden>? NewForbiddenDependencies = null, int? OlderForbiddenDependencies = null, string? Note = null);

internal sealed record PossiblyForgotten(string File, string ChangedAlongWith, string Together);

internal sealed record Forbidden(string File, string UsedFile, string Rule);

internal sealed record Hotspots(int Total, List<Hotspot> Files, string? Note = null);

internal sealed record Hotspot(string File, int Score, int Commits, int Complexity);

internal sealed record BugfixHotspots(int Total, List<BugfixHotspot> Files, string? Note = null);

internal sealed record BugfixHotspot(string File, int Commits, Bugfixes Bugfixes);

internal sealed record Trends(string Period, int Total, List<RisingFile> Files, string? Note = null);

internal sealed record RisingFile(
    string File, int Rise, int ComplexityBefore, int ComplexityAfter, int Commits, Step BiggestStep, string? Added = null);

internal sealed record HiddenCouplings(int Total, List<HiddenCoupling> Pairs, string? Note = null);

internal sealed record HiddenCoupling(string FileA, string FileB, int Percent, int Together);

internal sealed record ModuleCoupling(
    List<Module> Modules, List<ModuleUse> Uses, List<ModulePair> ChangedTogether, string? Note = null);

internal sealed record Module(string Name, int Files, int? Cohesion = null); // without a pair of files, there is none

internal sealed record ModuleUse(string Module, string UsedModule, int Count);

internal sealed record ModulePair(string ModuleA, string ModuleB, int Commits);

internal sealed record TeamAlignment(bool ByPerson, int Total, List<ModuleTeams> Modules, string? Note = null);

internal sealed record ModuleTeams(string Module, int ChangedLines, List<Share> Shares);

internal sealed record Share(string Name, int Percent);
