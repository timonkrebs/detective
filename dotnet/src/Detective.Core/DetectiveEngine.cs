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
    private (string Files, int Stamp, Dictionary<string, List<string>> Map)? _deps;
    private readonly object _beforeLock = new();
    private (string Key, List<ForbiddenDependency> Violations)? _before;
    private volatile bool _codeMayHaveChanged;

    public DetectiveEngine(AnalysisOptions options)
    {
        _options = options;
        RepoPath = GitLogProvider.FindRoot(options.ResolvedPath)
                   ?? throw new InvalidOperationException($"'{options.ResolvedPath}' is not a git repository.");
        _git = new GitLogProvider(RepoPath, options.ReadOnly);
        _trends = new TrendAnalyzer(RepoPath, _git, options.DemoMode);
    }

    /// <summary>
    /// Leaves neither Git commands nor temporary files behind when somebody stops the program, and ends all analyses. A web
    /// server does not need this, because it answers the running requests before it ends.
    /// </summary>
    public static void StopAll()
    {
        ProcessRunner.StopAll();
        TempFolder.DeleteAll();
    }

    /// <summary>Root of the analyzed repository; the configured path may be any folder in it.</summary>
    public string RepoPath { get; }

    /// <summary>Read from disk on every access, so that a change applies to the next analysis.</summary>
    public Config Config => ConfigService.Load(RepoPath, ConfigPath, create: !_options.ReadOnly);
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
    public List<HiddenCoupling> HiddenCoupling(
        int minTogether = HiddenCouplingAnalyzer.DefaultMinTogether, Limits? limits = null, string module = "")
    {
        var config = Config;
        var exists = WhatExists();
        return HiddenCouplingAnalyzer.Calc(GetLog(), Deps(config), config, minTogether, limits ?? Limits.None, module)
            .FindAll(pair => exists(pair.FileA) && exists(pair.FileB));
    }

    public TeamAlignmentResult TeamAlignment(bool byUser = false, Limits? limits = null) =>
        TeamAlignmentAnalyzer.Calc(GetLog(), Config, limits ?? Limits.None, byUser, _options.DemoMode);

    public HotspotResult Hotspots(HotspotCriteria criteria, Limits? limits = null) =>
        new HotspotAnalyzer(RepoPath, WhatExists()).FindHotspotFiles(GetLog(), Config, criteria, limits ?? Limits.None);

    public AggregatedHotspotsResult AggregatedHotspots(HotspotCriteria criteria, Limits? limits = null) =>
        new HotspotAnalyzer(RepoPath, WhatExists()).AggregateHotspots(GetLog(), Config, criteria, limits ?? Limits.None);

    /// <summary>The files where the largest share of the changes fixed a bug come first.</summary>
    public List<BugfixHotspot> BugfixHotspots(
        int minFixes = BugfixHotspotAnalyzer.DefaultMinFixes, string module = "", Limits? limits = null) =>
        BugfixHotspotAnalyzer.Calc(GetLog(), Config, minFixes, module, limits ?? Limits.None, WhatExists());

    /// <summary>How the changed files developed; those whose complexity rose the most come first.</summary>
    public TrendResult Trends(string module = "", Limits? limits = null)
    {
        var config = Config;
        return _trends.Calc(config, limits ?? Limits.None, HotspotAnalyzer.ModuleFilter(module, config.Scopes));
    }

    /// <summary>The same for all files, also for those that did not change or are in no module.</summary>
    /// <param name="progress">Is told from any thread how many versions of files were measured, and how many there are.</param>
    public TrendResult TrendsOfAllFiles(Limits? limits = null, Action<int, int>? progress = null, CancellationToken cancel = default) =>
        _trends.Calc(Config, limits ?? Limits.None, _ => true, withUnchanged: true, progress, cancel);

    /// <summary>
    /// The module or folder somebody means, for the analyses of files. They include everything in it, because whoever asks
    /// about a folder does not know which others in it are modules, too. The end of its path is enough if only one module
    /// has it. Unlike the analyses, this does not accept a name that stands for nothing.
    /// </summary>
    /// <param name="name">Empty for all modules, which gives an empty result.</param>
    public string FindFolder(string? name)
    {
        var folder = PathUtils.NormalizeFolder(FindName(name));
        if (!HasCode(folder))
            throw new ArgumentException(
                $"There is nothing to analyze {(folder == "" ? "here" : $"in '{folder.TrimEnd('/')}'")}: 'filter.files' in the configuration " +
                $"only covers {string.Join(", ", Config.Filter.Files)}.");
        return folder.Length > 0 ? folder + "**" : folder;
    }

    /// <summary>The same for the analyses of modules: all that are in there, as these analyses name them.</summary>
    public HashSet<string> FindModules(string? name)
    {
        var folder = FindFolder(name).TrimEnd('*');
        var scopes = Config.Scopes;
        var modules = scopes.Where(scope => PathUtils.NormalizeFolder(scope).StartsWith(folder, StringComparison.Ordinal)).ToHashSet();
        return modules.Count > 0 ? modules : throw new ArgumentException($"There is no module in '{name}'. The modules are: {string.Join(", ", scopes)}");
    }

    private string FindName(string? name)
    {
        var scopes = Config.Scopes;
        if (scopes.Count == 0)
            throw new InvalidOperationException(
                "There are no modules here. Detective finds C# projects and Angular code by itself; for other code, " +
                $"{_options.ConfigPath} has to name the folders in 'scopes' and the files in 'filter.files'. Then it knows how often " +
                "they change and who changes them, but neither how complex they are nor what they use.");
        if (string.IsNullOrWhiteSpace(name)) return string.Empty;
        var folder = PathUtils.ToRepoPath(RepoPath, name);
        if (scopes.Find(scope => PathUtils.NormalizeFolder(scope) == PathUtils.NormalizeFolder(folder)) is { } module) return module;
        if (folder == ".") return string.Empty;

        // Git and the analyses distinguish upper and lower case letters, on every system.
        var folders = _git.GetAllFiles()
            .Where(file => file.StartsWith(folder + "/", StringComparison.OrdinalIgnoreCase))
            .Select(file => file[..folder.Length]).Distinct().ToList();
        if (folders.Contains(folder)) return folder;

        var similar = scopes.FindAll(scope => ("/" + PathUtils.NormalizeFolder(scope)).EndsWith($"/{folder}/", StringComparison.OrdinalIgnoreCase));
        if (similar.Count == 0) similar = folders;
        return similar.Count == 1 ? similar[0] : throw new ArgumentException(
            $"There is no {(similar.Count > 1 ? "single " : "")}module or folder '{name}'. The modules are: {string.Join(", ", scopes)}");
    }

    /// <summary>What is worth knowing about files before changing them: their history and the rules for them.</summary>
    /// <param name="paths">
    /// Relative to the root of the repository or absolute. The end of the path of a file is enough if only one has it;
    /// a folder stands for all files in it.
    /// </param>
    /// <param name="maxFiles">More are refused.</param>
    public InspectionResult Inspect(IEnumerable<string> paths, int maxFiles)
    {
        var config = Config;
        return new FileInspector(RepoPath, config, GetLog(), _git.GetAllFiles(), WhatExists(), _git.GetCommittedFiles().Contains).Inspect(
            paths, maxFiles, files => _trends.Calc(config, Limits.None, files.Contains));
    }

    /// <summary>
    /// Says that a shallow clone lacks earlier changes; null for one with the whole history. Whoever does not know this
    /// takes the numbers for those of all changes. Some older ones can be there: each branch ends somewhere else.
    /// </summary>
    public string? NoteOnHistory() => _git.GetDateOfCutOff() is not { } date ? null
        : $"This clone is shallow: it lacks changes up to {TrendResult.ToDay(date)}. 'git fetch --unshallow' gets them.";

    /// <summary>For those who ask about files: a bare repository only has a history.</summary>
    public void EnsureWorkTree()
    {
        if (!_git.HasWorkTree())
            throw new InvalidOperationException(
                $"To Git, '{RepoPath}' is a bare repository without any files. Start Detective in one of its worktrees, which 'git worktree list' shows.");
    }

    /// <summary>False if the configuration covers no file: then most analyses have nothing to say, which is no good news.</summary>
    /// <param name="folder">With a slash at the end; empty for the whole repository.</param>
    public bool HasCode(string folder = "") => CoveredFiles().Any(file => file.StartsWith(folder, StringComparison.Ordinal));

    /// <summary>Whether the configuration covers files in other languages: what they use and how complex they are is not known.</summary>
    public bool HasUnknownCode() => CoveredFiles().Any(file => !Complexity.IsKnownFor(file));

    private IEnumerable<string> CoveredFiles() => _git.GetAllFiles().Where(new GlobMatcher(Config.Filter.Files).IsMatch);

    /// <summary>The branch that changes are usually meant for, e.g. <c>refs/remotes/origin/main</c>; null if none has a common name.</summary>
    public string? FindMainBranch() => _git.FindMainBranch();

    /// <summary>
    /// Compares the working tree with the commit where it split off from a branch: which files may
    /// have been forgotten, and which new dependencies does <see cref="Model.Config.Forbidden"/> not allow?
    /// </summary>
    /// <param name="branch">The one the changes are meant for, e.g. <c>origin/main</c>.</param>
    /// <param name="limits">How much of the history shows which files change together.</param>
    public CheckResult Check(string branch, Limits? limits = null)
    {
        EnsureWorkTree();
        var config = Config;
        var changes = new BranchChanges(RepoPath, branch);
        changes.Files.Remove(GitLogProvider.CacheFile); // the other analyses leave it there, and nobody is going to commit it
        var leftOut = config.Forbidden.Count > 0 ? FindCodeLeftOut(config) : [];
        var violations = FindViolations(config, changes, leftOut);
        var changedFiles = changes.Files.Values;
        return new CheckResult
        {
            Base = changes.Base,
            ChangedFiles = changedFiles.Count,
            UncheckedFiles = changedFiles.Count - changedFiles.Count(new GlobMatcher(config.Filter.Files).IsMatch),
            IsHistoryIncomplete = _git.GetDateOfCutOff() != null,
            IsCodeIncomplete = leftOut.Count > 0,
            MissingFiles = MissingFilesAnalyzer.Calc(
                _git.GetMainLine(changes.Base), changes.Files, config, limits ?? Limits.None, WhatExists()),
            Rules = config.Forbidden.Count,
            NewViolations = violations[true].ToList(),
            OldViolations = violations[false].ToList(),
        };
    }

    /// <summary>
    /// Tells whether Git still has a file, also if a sparse checkout leaves it out of the working tree. One that is ignored
    /// by now or part of a submodule may be there, but it is none of this repository.
    /// </summary>
    private Func<string, bool> WhatExists()
    {
        if (!_git.HasWorkTree()) return file => SourceFiles.Exists(RepoPath, file); // Git cannot tell what is in this folder
        var files = _git.GetAllFiles();
        files.ExceptWith(_git.GetDeletedFiles());
        return file =>
        {
            var path = Path.Combine(RepoPath, file);
            return files.Contains(file) && (!Directory.Exists(path) || SourceFiles.IsLink(path)); // Git also lists submodules
        };
    }

    /// <summary>The code that a sparse checkout leaves out. Some files only have the mark for that, but are there.</summary>
    private List<string> FindCodeLeftOut(Config config)
    {
        var filter = new GlobMatcher(config.Filter.Files);
        return _git.GetFilesLeftOut().Where(file => filter.IsMatch(file) && !SourceFiles.Exists(RepoPath, file)).ToList();
    }

    /// <summary>
    /// The violations that are new, and those that are not: a new rule must not hold up everyone
    /// until the older code obeys it.
    /// </summary>
    /// <param name="leftOut">What a sparse checkout leaves out. That does not make a rule about it wrong.</param>
    private ILookup<bool, ForbiddenDependency> FindViolations(Config config, BranchChanges changes, List<string> leftOut)
    {
        var violations = new List<ForbiddenDependency>();
        if (config.Forbidden.Count > 0)
        {
            var deps = Deps(config);
            var rules = new DependencyRules(config.Forbidden);
            rules.EnsureTheyApplyTo([.. deps.Keys, .. leftOut], _options.ConfigPath);
            // Generated files that are not in git would be missing in the older state and seem new.
            var files = _git.GetAllFiles();
            violations = rules.FindViolations(deps).FindAll(v => files.Contains(v.File) && files.Contains(v.UsedFile));
        }
        var before = violations.Count > 0 ? ViolationsBefore(config, changes) : new HashSet<(string, string)>();
        return violations.ToLookup(v => !before.Contains((v.File, v.UsedFile)));
    }

    /// <summary>The files and what they used although it was forbidden, under the names they have now.</summary>
    private HashSet<(string File, string UsedFile)> ViolationsBefore(Config config, BranchChanges changes)
    {
        string Now(string file) => changes.Files.GetValueOrDefault(file, file);

        // A commit does not change any more. Whoever checks again and again waits only once.
        var key = string.Join('\n', config.Forbidden.Select(rule => rule.ToString()).Prepend(changes.Base));
        lock (_beforeLock)
        {
            if (_before?.Key != key) _before = (key, FindViolationsAtBase(config, changes));
            return _before.Value.Violations.Select(v => (Now(v.File), Now(v.UsedFile))).ToHashSet();
        }
    }

    private List<ForbiddenDependency> FindViolationsAtBase(Config config, BranchChanges changes)
    {
        using var temp = new TempFolder();
        var folder = temp.PathOf("base");
        changes.ExportBase(folder);

        // Whoever renames a folder also has to change its rules. The old ones know the old name.
        var oldRules = ConfigService.TryRead(Path.Combine(folder, _options.ConfigPath))?.Forbidden;
        var rules = new DependencyRules(config.Forbidden.Concat(oldRules ?? new List<DependencyRule>()));

        // All files, because the filter may have changed, too. What was there before is not new.
        var violations = rules.FindViolations(BuildDeps(folder, new[] { "**/*.cs", "**/*.ts" }));
        changes.EnsureBaseIsComplete(folder); // or older violations would seem new
        return violations;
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

    /// <summary>
    /// Expensive, therefore kept until the file filter changes. Whoever keeps the engine while others work on the
    /// code calls <see cref="Refresh"/>.
    /// </summary>
    private Dictionary<string, List<string>> Deps(Config config)
    {
        var files = string.Join('\n', config.Filter.Files);
        lock (_depsLock)
        {
            if (_codeMayHaveChanged)
            {
                _codeMayHaveChanged = false;
                if (_deps?.Stamp != SourceFiles.Stamp(RepoPath)) _deps = null;
            }
            if (_deps?.Files != files) _deps = (files, SourceFiles.Stamp(RepoPath), BuildDeps(RepoPath, config.Filter.Files));
            return _deps.Value.Map;
        }
    }

    /// <summary>
    /// The next analysis that needs the dependencies looks whether the code has changed since the last one.
    /// Everything else is always up to date.
    /// </summary>
    public void Refresh() => _codeMayHaveChanged = true;

    /// <summary>The languages know nothing of each other: an API and the code that calls it have no dependency.</summary>
    private static Dictionary<string, List<string>> BuildDeps(string repoPath, IReadOnlyCollection<string> files)
    {
        var deps = RoslynDependencyAnalyzer.BuildDeps(repoPath, files)
            .Concat(TypeScriptDependencyAnalyzer.BuildDeps(repoPath, files))
            .ToDictionary(StringComparer.Ordinal);
        // The compiler leaves hundreds of MB behind. A server that then waits for the next question would keep them.
        GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);
        return deps;
    }
}
