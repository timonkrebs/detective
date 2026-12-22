using System.Collections.Concurrent;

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
    private static readonly string[] LogCommand =
    {
        "log", "-z", "--find-renames", "--numstat", "--pretty=format:\"%an <%ae>,%aI%x09%s\"",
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

    /// <summary>The root of the repository the folder belongs to, or the folder itself outside of git.</summary>
    public static string FindRoot(string folder)
    {
        for (var current = new DirectoryInfo(folder); current is { Exists: true }; current = current.Parent)
            if (Path.Exists(Path.Combine(current.FullName, ".git"))) // a file in worktrees and submodules
                return current.FullName;
        return folder;
    }

    public bool IsRepo()
    {
        if (!Directory.Exists(_repoPath)) return false;
        var (code, _, _) = ProcessRunner.Run("git", new[] { "rev-parse", "--is-inside-work-tree" }, _repoPath);
        return code == 0;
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

    /// <summary>Force a cache fill (used by the CLI <c>--fill-cache</c> switch).</summary>
    public void FillCache() => GetLog(forceRefresh: true);

    /// <summary>What the cached log depends on. Stored as the first line of the cache file.</summary>
    private string CacheKey() => Git("log", "-1", "--format=%H").Trim() + " " + string.Join(' ', LogCommand);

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
        // Replaced in one step, so that no other process ever reads a half-written log.
        var temp = $"{_cachePath}.{Environment.ProcessId}.tmp";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_cachePath)!);
            try
            {
                File.WriteAllText(temp, key + "\n" + log);
                File.Move(temp, _cachePath, overwrite: true);
            }
            finally { File.Delete(temp); }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // The cache only saves time. Windows, for one, refuses to replace a file another process has open.
        }
    }

    private string Git(params string[] args)
    {
        var (code, output, error) = ProcessRunner.Run("git", args, _repoPath);
        if (code != 0) throw new InvalidOperationException($"git {args[0]} failed: {error.Trim()}");
        return output;
    }
}
