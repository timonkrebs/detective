using Detective.Core.Analysis;
using Detective.Core.Git;
using Detective.Core.Infrastructure;
using Detective.Core.Model;
using Detective.Core.Roslyn;

namespace Detective.Core;

/// <summary>
/// High-level facade over the analysis engine. Owns the config file, the git log
/// cache and the (lazily built) Roslyn dependency map, and exposes one method
/// per analysis. This is what both the CLI and the WPF view models call.
/// </summary>
public sealed class DetectiveEngine
{
    private readonly AnalysisOptions _options;
    private readonly GitLogProvider _git;
    private readonly object _depsLock = new();
    private (string Files, Dictionary<string, List<string>> Map)? _deps;

    public DetectiveEngine(AnalysisOptions options)
    {
        _options = options;
        RepoPath = GitLogProvider.FindRoot(options.ResolvedPath)
                   ?? throw new InvalidOperationException($"'{options.ResolvedPath}' is not a git repository.");
        _git = new GitLogProvider(RepoPath);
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

    /// <summary>The folders that hold analyzed files, as a tree to pick scopes from.</summary>
    public List<Folder> Folders() => FolderTree.Build(Deps(Config).Keys);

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

    /// <summary>Roslyn x-ray over every analyzed C# file in the working tree.</summary>
    public List<CodeMetrics> CodeMetrics()
    {
        var filter = new GlobMatcher(AnalyzedFiles(Config));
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
        var globs = AnalyzedFiles(config);
        var files = string.Join('\n', globs);
        lock (_depsLock)
        {
            if (_deps?.Files != files) _deps = (files, RoslynDependencyAnalyzer.BuildDeps(RepoPath, globs));
            return _deps.Value.Map;
        }
    }

    private static List<string> AnalyzedFiles(Config config) =>
        config.Filter.Files is { Count: > 0 } files ? files : new List<string> { "**/*.cs" };
}
