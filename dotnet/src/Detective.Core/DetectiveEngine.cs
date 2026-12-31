using Detective.Core.Analysis;
using Detective.Core.Git;
using Detective.Core.Infrastructure;
using Detective.Core.Model;
using Detective.Core.Roslyn;
using Detective.Core.TypeScript;

namespace Detective.Core;

/// <summary>
/// High-level facade over the analysis engine. Owns the config file, the git log
/// cache and the (lazily built) dependency map, and exposes one method
/// per analysis. This is what both the CLI and the WPF view models call.
/// </summary>
public sealed class DetectiveEngine
{
    private readonly AnalysisOptions _options;
    private readonly GitLogProvider _git;
    private readonly TrendAnalyzer _trends;
    private readonly object _depsLock = new();
    private (string Files, Dictionary<string, List<string>> Map)? _deps;

    public DetectiveEngine(AnalysisOptions options)
    {
        _options = options;
        RepoPath = GitLogProvider.FindRoot(options.ResolvedPath)
                   ?? throw new InvalidOperationException($"'{options.ResolvedPath}' is not a git repository.");
        _git = new GitLogProvider(RepoPath);
        _trends = new TrendAnalyzer(RepoPath, _git, options.DemoMode);
    }

    /// <summary>Root of the analyzed repository; the configured path may be any folder in it.</summary>
    public string RepoPath { get; }

    /// <summary>Read from disk on every access, so that a change applies to the next analysis.</summary>
    public Config Config => ConfigService.LoadOrCreate(RepoPath, ConfigPath);
    public void SaveConfig(Config config) => ConfigService.Save(config, ConfigPath);
    private string ConfigPath => Path.Combine(RepoPath, _options.ConfigPath);

    public string GetLog(bool forceRefresh = false) => _git.GetLog(forceRefresh);
    public void FillCache() => _git.FillCache();

    public string CommitCount() => _git.CommitCount();
    public bool IsStale() => _git.IsStale();

    /// <summary>File count per scope — the .NET equivalent of <c>calcModuleInfo</c>.</summary>
    public ModuleInfo ModuleInfo()
    {
        var config = Config;
        return new ModuleInfo { FileCount = CouplingAnalyzer.CalcFileCount(Deps(config), config.Scopes) };
    }

    /// <summary>
    /// The folders that hold analyzed files, as a tree to pick scopes from. A detected module stays in it
    /// when it is switched off, so that it can be switched on again.
    /// </summary>
    public List<Folder> Folders()
    {
        var config = Config;
        return FolderTree.Build(Deps(config).Keys, [.. config.Scopes, .. ConfigService.DetectScopes(RepoPath)]);
    }

    public CouplingResult Coupling()
    {
        var config = Config;
        return CouplingAnalyzer.Calc(Deps(config), config);
    }

    public ChangeCouplingResult ChangeCoupling(Limits? limits = null) =>
        ChangeCouplingAnalyzer.Calc(GetLog(), Config, limits ?? Limits.None);

    /// <summary>The pairs with the largest share of common commits come first.</summary>
    public List<HiddenCoupling> HiddenCoupling(int minTogether = HiddenCouplingAnalyzer.DefaultMinTogether, Limits? limits = null)
    {
        var config = Config;
        return HiddenCouplingAnalyzer.Calc(GetLog(), Deps(config), config, minTogether, limits ?? Limits.None);
    }

    public TeamAlignmentResult TeamAlignment(bool byUser = false, Limits? limits = null) =>
        TeamAlignmentAnalyzer.Calc(GetLog(), Config, limits ?? Limits.None, byUser, _options.DemoMode);

    public HotspotResult Hotspots(HotspotCriteria criteria, Limits? limits = null) =>
        new HotspotAnalyzer(RepoPath).FindHotspotFiles(GetLog(), Config, criteria, limits ?? Limits.None);

    public AggregatedHotspotsResult AggregatedHotspots(HotspotCriteria criteria, Limits? limits = null) =>
        new HotspotAnalyzer(RepoPath).AggregateHotspots(GetLog(), Config, criteria, limits ?? Limits.None);

    /// <summary>The files where the largest share of the changes fixed a bug come first.</summary>
    public List<BugfixHotspot> BugfixHotspots(
        int minFixes = BugfixHotspotAnalyzer.DefaultMinFixes, string module = "", Limits? limits = null) =>
        BugfixHotspotAnalyzer.Calc(GetLog(), Config, minFixes, module, limits ?? Limits.None, Exists);

    /// <summary>How the changed files developed; those whose complexity rose the most come first.</summary>
    public TrendResult Trends(string module = "", Limits? limits = null)
    {
        var config = Config;
        var modules = new ModuleMap(config.Scopes);
        var inModule = HotspotAnalyzer.ModuleFilter(module, config.Scopes);
        return _trends.Calc(config, limits ?? Limits.None, file => modules.IndexOf(file) >= 0 && inModule(file));
    }

    /// <summary>The same for all files, also for those that did not change or are in no module.</summary>
    /// <param name="progress">Is told from any thread how many versions of files were measured, and how many there are.</param>
    public TrendResult TrendsOfAllFiles(Limits? limits = null, Action<int, int>? progress = null, CancellationToken cancel = default) =>
        _trends.Calc(Config, limits ?? Limits.None, _ => true, withUnchanged: true, progress, cancel);

    /// <summary>
    /// Compares the working tree with the commit where it split off from a branch: which files may
    /// have been forgotten, and which new dependencies does <see cref="Model.Config.Forbidden"/> not allow?
    /// </summary>
    /// <param name="branch">The one the changes are meant for, e.g. <c>origin/main</c>.</param>
    /// <param name="limits">How much of the history shows which files change together.</param>
    public CheckResult Check(string branch, Limits? limits = null)
    {
        var config = Config;
        var changes = new BranchChanges(RepoPath, branch);
        var violations = FindViolations(config, changes);
        return new CheckResult
        {
            Base = changes.Base,
            IsHistoryIncomplete = changes.IsShallow,
            MissingFiles = MissingFilesAnalyzer.Calc(
                _git.GetMainLine(changes.Base), changes.Files, config, limits ?? Limits.None, Exists),
            Rules = config.Forbidden.Count,
            NewViolations = violations[true].ToList(),
            OldViolations = violations[false].ToList(),
        };
    }

    private bool Exists(string file) => File.Exists(Path.Combine(RepoPath, file));

    /// <summary>
    /// The violations that are new, and those that are not: a new rule must not hold up everyone
    /// until the older code obeys it.
    /// </summary>
    private ILookup<bool, ForbiddenDependency> FindViolations(Config config, BranchChanges changes)
    {
        var violations = new List<ForbiddenDependency>();
        if (config.Forbidden.Count > 0)
        {
            var deps = Deps(config);
            var rules = new DependencyRules(config.Forbidden);
            rules.EnsureTheyApplyTo(deps.Keys);
            // Generated files that are not in git would be missing in the older state and seem new.
            var files = changes.AllFiles();
            violations = rules.FindViolations(deps).FindAll(v => files.Contains(v.File) && files.Contains(v.UsedFile));
        }
        var before = violations.Count > 0 ? ViolationsBefore(config, changes) : new HashSet<(string, string)>();
        return violations.ToLookup(v => !before.Contains((v.File, v.UsedFile)));
    }

    /// <summary>The files and what they used although it was forbidden, under the names they have now.</summary>
    private HashSet<(string File, string UsedFile)> ViolationsBefore(Config config, BranchChanges changes)
    {
        var temp = Directory.CreateTempSubdirectory("detective-");
        try
        {
            var folder = Path.Combine(temp.FullName, "base");
            changes.ExportBase(folder);

            // Whoever renames a folder also has to change its rules. The old ones know the old name.
            var oldRules = ConfigService.TryRead(Path.Combine(folder, _options.ConfigPath))?.Forbidden;
            var rules = new DependencyRules(config.Forbidden.Concat(oldRules ?? new List<DependencyRule>()));
            string Now(string file) => changes.Files.GetValueOrDefault(file, file);

            // All files, because the filter may have changed, too. What was there before is not new.
            return rules.FindViolations(BuildDeps(folder, new[] { "**/*.cs", "**/*.ts" }))
                .Select(v => (Now(v.File), Now(v.UsedFile)))
                .ToHashSet();
        }
        finally
        {
            try { temp.Delete(recursive: true); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* the system clears the folder */ }
        }
    }

    /// <summary>Roslyn x-ray over every analyzed C# file in the working tree.</summary>
    public List<CodeMetrics> CodeMetrics()
    {
        var filter = new GlobMatcher(Config.Filter.Files);
        var metrics = new List<CodeMetrics>();
        foreach (var file in SourceFiles.Find(RepoPath, ".cs").Where(filter.IsMatch))
        {
            try { metrics.Add(CSharpComplexityAnalyzer.FileMetrics(File.ReadAllText(Path.Combine(RepoPath, file)), file)); }
            catch { /* skip unreadable/unparsable files */ }
        }
        metrics.Sort((a, b) => b.CyclomaticComplexity.CompareTo(a.CyclomaticComplexity));
        return metrics;
    }

    /// <summary>Expensive, therefore kept until the file filter changes.</summary>
    private Dictionary<string, List<string>> Deps(Config config)
    {
        var files = string.Join('\n', config.Filter.Files);
        lock (_depsLock)
        {
            if (_deps?.Files != files) _deps = (files, BuildDeps(RepoPath, config.Filter.Files));
            return _deps.Value.Map;
        }
    }

    /// <summary>The languages know nothing of each other: an API and the code that calls it have no dependency.</summary>
    private static Dictionary<string, List<string>> BuildDeps(string repoPath, IReadOnlyCollection<string> files) =>
        RoslynDependencyAnalyzer.BuildDeps(repoPath, files)
            .Concat(TypeScriptDependencyAnalyzer.BuildDeps(repoPath, files))
            .ToDictionary(StringComparer.Ordinal);
}
