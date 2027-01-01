using Detective.Core.Git;
using Detective.Core.Infrastructure;
using Detective.Core.Model;

namespace Detective.Core.Analysis;

/// <summary>
/// Puts together what is worth knowing about files before changing them. That comes from the history and the
/// configuration: how the code depends on each other would take too long for a question asked again and again.
/// New compared to the original.
/// </summary>
internal sealed class FileInspector
{
    private readonly string _repoPath;
    private readonly Config _config;
    private readonly string _log;
    private readonly RelatedChanges _changes;
    private readonly IReadOnlySet<string> _files;
    private readonly Func<string, bool> _exists;
    private readonly Func<string, bool> _isCommitted;
    private readonly GlobMatcher _isAnalyzed;
    private readonly HashSet<string> _analyzedFiles;
    private readonly ModuleMap _modules;
    private readonly DependencyRules _rules;

    /// <param name="log">See <see cref="GitLogProvider.GetLog"/>.</param>
    /// <param name="files">All files of the repository, see <see cref="GitLogProvider.GetAllFiles"/>.</param>
    /// <param name="exists">Tells whether a file is still there.</param>
    /// <param name="isCommitted">Tells whether the latest commit has a file.</param>
    public FileInspector(
        string repoPath, Config config, string log, IReadOnlySet<string> files, Func<string, bool> exists, Func<string, bool> isCommitted)
    {
        _repoPath = repoPath;
        _config = config;
        _log = log;
        _files = files;
        _exists = exists;
        _isCommitted = isCommitted;
        _changes = new RelatedChanges(log, config.Filter, IsInGit, isCommitted);
        _isAnalyzed = new GlobMatcher(config.Filter.Files);
        _analyzedFiles = files.Where(_isAnalyzed.IsMatch).ToHashSet();
        _modules = new ModuleMap(config.Scopes);
        _rules = new DependencyRules(config.Forbidden);
    }

    /// <param name="paths">
    /// Relative to the root of the repository or absolute. The end of the path of a file is enough if only one has it;
    /// a folder stands for all files in it.
    /// </param>
    /// <param name="getTrends">Calculates the trends of some files.</param>
    public InspectionResult Inspect(IEnumerable<string> paths, int maxFiles, Func<IReadOnlySet<string>, TrendResult> getTrends)
    {
        var found = paths.Select(path => (Path: path, Files: Find(path).ToList())).ToList();
        var files = found.SelectMany(entry => entry.Files).DistinctBy(file => file.Name).ToList();
        if (files.Count > maxFiles)
        {
            var (path, most) = found.MaxBy(entry => entry.Files.Count);
            var reason = most.Count > 1 ? $", {most.Count} of them in '{path}'" : "";
            throw new ArgumentException($"These are {files.Count} files{reason}. Ask about {maxFiles} at most.");
        }

        var names = files.Where(file => file.IsKnown).Select(file => file.Name).ToHashSet();
        var fixes = names.Any(_isAnalyzed.IsMatch) ? BugfixHotspotAnalyzer.Count(_log, _config, Limits.None).Fixes : [];
        var analyzed = names.Where(_analyzedFiles.Contains).ToHashSet();
        var trends = analyzed.Count > 0 ? getTrends(analyzed) : null;
        return new InspectionResult
        {
            Files = files.ConvertAll(file => file.IsKnown ? Describe(file) : new FileReport { FileName = file.Name, Note = file.Note }),
            Note = names.All(_isAnalyzed.IsMatch) ? null
                : $"Complexity, trend, bug fixes and rules are only known for {string.Join(", ", _config.Filter.Files)}.",
            Companions = _changes.FindFiles(names),
            RelatedCommits = _changes.FindCommits(names),
            Trends = trends,
        };

        FileReport Describe(Found found)
        {
            var file = found.Name;
            var (commits, largeCommits, latest) = _changes.CountCommits(file);
            return new FileReport
            {
                FileName = file,
                Note = string.Join(' ', new[] { found.Note, Remark(file, commits) }.Where(note => note != null)) is { Length: > 0 } note ? note : null,
                Module = _modules.IndexOf(file) is >= 0 and var index ? _config.Scopes[index] : null,
                Commits = commits > 0 || IsInGit(file) ? commits : null,
                LargeCommits = largeCommits,
                LastChange = latest,
                Fixes = fixes.GetValueOrDefault(file, []),
                Complexity = analyzed.Contains(file) ? TryMeasure(file) : null,
                Trend = trends?.Files.Find(trend => trend.FileName == file),
                Rules = _isAnalyzed.IsMatch(file) ? _rules.AppliedTo(file, _analyzedFiles) : [],
            };
        }
    }

    /// <summary>Why something about a file is not known; null if everything is.</summary>
    private string? Remark(string file, int commits) =>
        SourceFiles.IsLink(FullPath(file)) ? "It is a link. Ask about what it leads to."
        : !Exists(file) ?
            IsInGit(file) ? "Git still has it, but it cannot be read here: this may be a sparse checkout."
            : commits > 0 || _isCommitted(file) ? "It does not exist any more."
            : "It does not exist (yet)." + (HasKnownExtension(file) ? "" : " If it is going to be a folder, name the files that you will add to it.")
        : !_files.Contains(file) && IsEmptyFolder(FullPath(file)) ? "It is an empty folder. Name the files that you will add to it."
        : !IsInGit(file) ? "It is not in git here: it is ignored, behind a link, part of a submodule, or a folder without files."
        : commits == 0 ? "No commits to it are known." + (_isCommitted(file) ? "" : " If it was renamed just now, ask for its old name, too.")
        : _changes.FindOldName(file) is { } oldName ? $"It may have been moved: the commit that added it deleted '{oldName}'. Ask for that, too."
        : null;

    /// <param name="Name">As Git names the file, or as somebody else does if nobody knows which one is meant.</param>
    /// <param name="Note">Why nobody knows that, or which file was asked for instead.</param>
    private readonly record struct Found(string Name, string? Note = null, bool IsKnown = true);

    /// <summary>The files somebody means.</summary>
    private IEnumerable<Found> Find(string path)
    {
        var file = ToRepoPath(path);
        if (file == ".." || file.StartsWith("../") || Path.IsPathRooted(file))
            return [new(path, $"It is not in the repository {_repoPath}. Use a path relative to that folder.", IsKnown: false)];
        file = AsGitWritesIt(file);
        var inFolder = FilesIn(file).Where(IsInGit).Order(StringComparer.Ordinal).ToList();
        if (inFolder.Count > 0) return inFolder.Select(other => new Found(other));
        if (_files.Contains(file)) return [new(file)]; // comes second: to Git, a file is still there if a folder just took its place

        // Somebody can also ask for the old name of a file that was moved, and the new one may end like that.
        var isOldName = _changes.CountCommits(file).All > 0;
        Found[] old = isOldName ? [new(file)] : [];

        // With other upper and lower case letters, on a Mac or Windows
        if (_files.FirstOrDefault(other => string.Equals(other, file, StringComparison.OrdinalIgnoreCase)) is { } same) return [.. old, new(same)];

        // Only the name, or relative to another folder. In a folder that exists, it is a new file, whatever others are called.
        var isComplete = PathUtils.Dirname(file) is not "." and var folder && FilesIn(folder).Any();
        var similar = isComplete ? [] : _files.Where(other => other.EndsWith("/" + file, StringComparison.OrdinalIgnoreCase)).Order(StringComparer.Ordinal).ToList();
        if (similar.Count == 0) return [new(file)];
        if (similar.Count == 1) return [.. old, new(similar[0], $"There is no '{file}', but the path of this file ends like that.")];
        var more = similar.Count > 10 ? $" and {similar.Count - 10} more" : "";
        return [new(isOldName ? file : path, $"It could be one of these: {string.Join(", ", similar.Take(10))}{more}.", IsKnown: isOldName)];
    }

    /// <summary>On Linux, a name can hold a <c>\</c>. Otherwise, somebody writes the path as on Windows.</summary>
    private string ToRepoPath(string path)
    {
        var usual = PathUtils.ToRepoPath(_repoPath, path);
        if (Path.DirectorySeparatorChar != '/') return usual;
        var exact = Path.TrimEndingDirectorySeparator(Path.GetRelativePath(_repoPath, Path.GetFullPath(path, _repoPath)));
        return Path.Exists(FullPath(exact)) || _changes.CountCommits(exact).All > 0 && !Path.Exists(FullPath(usual)) ? exact : usual;
    }

    /// <summary>
    /// On a Mac or Windows, a folder can also be written with other upper and lower case letters. Git and the
    /// configuration do not know it by that name. Elsewhere, that is another folder, which lacks files that Git knows.
    /// </summary>
    private string AsGitWritesIt(string path)
    {
        if (_changes.CountCommits(path).All > 0) return path; // the folder may have had that name before
        for (var folder = path; folder != "." && !FilesIn(folder).Any(); folder = PathUtils.Dirname(folder))
        {
            var known = _files.Where(file => file.StartsWith(folder + "/", StringComparison.OrdinalIgnoreCase) && File.Exists(FullPath(file))).ToList();
            if (known.Count > 0 && known.TrueForAll(file => File.Exists(FullPath(folder + file[folder.Length..]))))
                return known[0][..folder.Length] + path[folder.Length..];
        }
        return path;
    }

    /// <summary>A Mac and Windows also find a file by the name it had before only upper and lower case letters changed.</summary>
    private bool Exists(string file) => Path.Exists(FullPath(file)) &&
        (_files.Contains(file) || !_files.Any(other => string.Equals(other, file, StringComparison.OrdinalIgnoreCase)));

    /// <summary>Null as well if the file cannot be read: that is no reason to say nothing about the other ones.</summary>
    private int? TryMeasure(string file) =>
        Complexity.IsKnownFor(file) && SourceFiles.TryRead(_repoPath, file) is { } code ? Complexity.Of(file, code) : null;

    private IEnumerable<string> FilesIn(string folder) =>
        folder == "." ? _files : _files.Where(file => file.StartsWith(folder + "/", StringComparison.Ordinal));

    private static bool IsEmptyFolder(string path)
    {
        try { return Directory.Exists(path) && !Directory.EnumerateFileSystemEntries(path).Any(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; } // nobody can tell
    }

    /// <summary>Folders can have a dot in their name, too, as those of .NET projects do: "Shop.Orders".</summary>
    private bool HasKnownExtension(string path) =>
        Path.GetExtension(path) is { Length: > 0 } extension && _files.Any(file => Path.GetExtension(file) == extension);

    private bool IsInGit(string file) => _exists(file);

    private string FullPath(string file) => Path.Combine(_repoPath, file);
}
