using System.Collections.Concurrent;
using Detective.Core.Infrastructure;

namespace Detective.Core.Git;

/// <summary>
/// Produces and caches the <c>git log</c> of a repository for <see cref="GitLogParser"/>.
/// It is always the full log, renewed when <c>HEAD</c> moves; the parser applies the
/// commit and date limits.
/// </summary>
public sealed class GitLogProvider
{
    // Not in .detective itself: the TypeScript version keeps a log in its own format there.
    private const string CacheFile = ".detective/dotnet/log";

    // With -z, Git prints file names as they are, and the old and the new one of renamed files.
    // Otherwise it escapes umlauts and joins both names in a way that cannot always be undone.
    // The ISO-8601 author date (%aI) keeps date parsing culture-invariant on .NET.
    // The options in the first line override settings of the user, such as log.showRoot.
    private static readonly string[] LogCommand =
    {
        "log", "--no-show-signature", "--encoding=UTF-8", "--root",
        "-z", "--find-renames", "--numstat", "--pretty=format:\"%an <%ae>,%aI%x09%s\"",
    };

    // One per repository, shared by all engines: whoever comes first fills the cache.
    private static readonly ConcurrentDictionary<string, object> Locks = new();

    private readonly string _repoPath;
    private readonly string _cachePath;

    public GitLogProvider(string repoPath)
    {
        _repoPath = repoPath;
        _cachePath = Path.Combine(repoPath, CacheFile);
    }

    /// <summary>The root of the repository the folder belongs to, or null outside of git.</summary>
    public static string? FindRoot(string folder)
    {
        for (var current = new DirectoryInfo(folder); current is { Exists: true }; current = current.Parent)
            if (Path.Exists(Path.Combine(current.FullName, ".git"))) // a file in worktrees and submodules
                return current.FullName;
        return null;
    }

    public string CommitCount() => Git("rev-list", "--count", "HEAD").Trim();

    /// <summary>True when there is no cached log or commits were added since it was written.</summary>
    public bool IsStale()
    {
        using var cache = OpenCache(CacheKey());
        return cache is null;
    }

    /// <summary>Returns the git log, from the cache as long as <c>HEAD</c> has not moved.</summary>
    public string GetLog(bool forceRefresh = false)
    {
        lock (Locks.GetOrAdd(_repoPath, _ => new object()))
        {
            var key = CacheKey();
            using (var cache = forceRefresh ? null : OpenCache(key))
                if (cache != null) return cache.ReadToEnd();

            var log = Git(LogCommand);
            WriteCache(key, log);
            return log;
        }
    }

    /// <summary>
    /// The log up to a commit, with everything a merged branch brought along as one change. The
    /// commits of the branch itself are left out. Not cached.
    /// </summary>
    public string GetMainLine(string commit, params string[] options) =>
        Git(["-c", "log.diffMerges=separate", .. LogCommand, "--first-parent", "-m", .. options, commit]); // what -m shows is a setting, too

    /// <summary>
    /// Only the commits of <see cref="GetMainLine"/>, the latest first. The dates are not those of the authors but of
    /// the committers, so they are in order on the main line, too, when branches are rebased instead of merged.
    /// </summary>
    public List<(string Hash, DateTimeOffset Date)> GetMainLineCommits() =>
        Git("log", "--no-show-signature", "--encoding=UTF-8", "--first-parent", "--format=%H %cI")
            .Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(line => line.Split(' '))
            .Select(parts => (parts[0], GitLogParser.ToDate(parts[1])))
            .ToList();

    /// <summary>
    /// Whether a commit without known predecessors had some that this shallow clone lacks. To Git, such a
    /// commit adds all files; only the commit itself still names its parents.
    /// </summary>
    public bool IsCutOff(string commit) => Git("cat-file", "commit", commit).Split("\n\n", 2)[0].Contains("\nparent ");

    /// <summary>
    /// All commits after another one, also those of merged branches, for <see cref="Merges"/>. Those without known
    /// predecessors come without their files: in a shallow clone, there can be many, and each has all files.
    /// </summary>
    /// <param name="after">Null for the whole history.</param>
    public string GetCommits(string commit, string? after) =>
        Git(["-c", "log.showRoot=false", "log", "--no-show-signature", "--encoding=UTF-8", "--date-order", "-z", "--no-renames", "--name-only",
            "--pretty=format:" + Merges.LogFormat, commit, .. after == null ? Array.Empty<string>() : ["^" + after]]);

    /// <summary>The files that a commit has in another version than another one, or that only the first one has.</summary>
    public string[] GetDifferentFiles(string commit, string other) =>
        Git("diff-tree", "-r", "-z", "--no-renames", "--name-only", "--diff-filter=a", commit, other)
            .Split('\0', StringSplitOptions.RemoveEmptyEntries);

    /// <summary>The files of a commit and what Git calls their contents, without links and submodules.</summary>
    public Dictionary<string, string> GetFiles(string commit) =>
        Git("ls-tree", "-r", "-z", commit)
            .Split('\0', StringSplitOptions.RemoveEmptyEntries)
            .Where(entry => entry.StartsWith("100")) // <mode> blob <id>, a tab and the name
            .Select(entry => entry.Split('\t', 2))
            .ToLookup(parts => parts[1], parts => parts[0].Split(' ')[2])
            .Where(files => files.Count() == 1) // names that are no valid UTF-8 can look the same
            .ToDictionary(files => files.Key, files => files.Single());

    /// <summary>Force a cache fill (used by the CLI <c>--fill-cache</c> switch).</summary>
    public void FillCache() => GetLog(forceRefresh: true);

    /// <summary>What the cached log depends on. Stored as the first line of the cache file.</summary>
    private string CacheKey() => Git("log", "--no-show-signature", "-1", "--format=%H").Trim() + " " + string.Join(' ', LogCommand);

    /// <summary>The cached log, or null when it is missing or was written for another key.</summary>
    private StreamReader? OpenCache(string key)
    {
        if (!File.Exists(_cachePath)) return null;
        var reader = new StreamReader(_cachePath);
        if (reader.ReadLine() == key) return reader;
        reader.Dispose();
        return null;
    }

    private void WriteCache(string key, string log)
    {
        try { AtomicFile.Write(_cachePath, key + "\n" + log); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // The cache only saves time. Windows, for one, refuses to replace a file another process has open.
        }
    }

    private string Git(params string[] args) => ProcessRunner.Git(_repoPath, args);
}
