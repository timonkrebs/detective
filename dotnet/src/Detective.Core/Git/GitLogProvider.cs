using System.Collections.Concurrent;
using System.Security.Cryptography;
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
    internal const string CacheFile = ".detective/dotnet/log";

    // With -z, Git prints file names as they are, and the old and the new one of renamed files.
    // Otherwise it escapes umlauts and joins both names in a way that cannot always be undone.
    // The numbers of lines (--numstat) do not say whether a file was added, but the raw format does.
    // The ISO-8601 author date (%aI) keeps date parsing culture-invariant on .NET.
    // The options in the first line override settings of the user.
    private static readonly string[] LogCommand =
    {
        "log", "--no-show-signature", "--encoding=UTF-8",
        "-z", "--find-renames", "--raw", "--numstat", "--pretty=format:\"%an <%ae>,%aI%x09%s\"%H",
    };

    // One per repository, shared by all engines: whoever comes first fills the cache.
    private static readonly ConcurrentDictionary<string, object> Locks = new();

    private readonly string _repoPath;
    private readonly string _cachePath;
    private readonly bool _readOnly;
    private (string Key, string Log)? _latest; // instead of the cache file, if that must not be written

    public GitLogProvider(string repoPath, bool readOnly = false)
    {
        _repoPath = repoPath;
        _cachePath = Path.Combine(repoPath, CacheFile);
        _readOnly = readOnly;
    }

    /// <summary>The root of the repository the folder belongs to, or null outside of git.</summary>
    public static string? FindRoot(string folder)
    {
        for (var current = new DirectoryInfo(folder); current is { Exists: true }; current = current.Parent)
            if (Path.Exists(Path.Combine(current.FullName, ".git"))) // a file in worktrees and submodules
                return current.FullName;
        return null;
    }

    /// <summary>True when the clone does not hold the whole history of all branches, see also <see cref="GetDateOfCutOff"/>.</summary>
    public static bool IsShallow(string repoPath) =>
        ProcessRunner.Git(repoPath, ["rev-parse", "--is-shallow-repository"]).Trim() == "true";

    public string CommitCount() => Git("rev-list", "--count", "HEAD", "--").Trim();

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
            if (!forceRefresh && _latest?.Key == key) return _latest.Value.Log;
            using (var cache = forceRefresh ? null : OpenCache(key))
                if (cache != null) return cache.ReadToEnd();

            var log = ReadLog(["HEAD"]);
            if (_readOnly) _latest = (key, log);
            else WriteCache(key, log);
            return log;
        }
    }

    /// <summary>
    /// The log up to a commit, with everything a merged branch brought along as one change. The
    /// commits of the branch itself are left out. Not cached.
    /// </summary>
    public string GetMainLine(string commit, params string[] options) => ReadLog(["--first-parent", commit], ["-m", .. options]);

    /// <summary>
    /// The first commit adds all of its files. In a shallow clone, Git would say the same about each commit whose
    /// predecessors are missing, and its author would seem to have written everything that was there before. So these
    /// come without files. There can be commits of both kinds: some branches are short, or began in another repository.
    /// </summary>
    private string ReadLog(string[] commits, params string[] options)
    {
        var first = File.Exists(ShallowFile()) ? GetFirstCommits(commits) : null;
        if (first == null || !first.Contains(true)) return Read(commits, withFirst: true);

        var log = Read(commits, withFirst: false);
        foreach (var commit in first[false])
        {
            var complete = Read(["--no-walk", commit], withFirst: true);
            log = log.Replace('\0' + complete.Split('\n', 2)[0], '\0' + complete); // a NUL is before all but the latest commit
        }
        return log;

        string Read(string[] commits, bool withFirst) => Git(
            ["-c", "log.showRoot=" + (withFirst ? "true" : "false"), "-c", "log.diffMerges=separate", // what -m shows is a setting, too
            .. LogCommand, .. options, .. commits, "--"]); // a file can be called HEAD as well
    }

    /// <summary>The commits without known predecessors, by whether they had some that this shallow clone lacks.</summary>
    private ILookup<bool, string> GetFirstCommits(string[] commits) =>
        Git(["rev-list", "--encoding=none", "--max-parents=0", "--header", .. commits, "--"]) // shows them as they are stored, see IsCutOff
            .Split('\0', StringSplitOptions.RemoveEmptyEntries)
            .ToLookup(NamesParents, commit => commit.Split('\n', 2)[0]);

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
    /// When the latest commit of the current branch was made whose predecessors a shallow clone lacks. Null if there is
    /// none: only another branch was fetched with <c>--depth</c>, or that was enough to reach the very first commit.
    /// </summary>
    public DateTimeOffset? GetDateOfCutOff()
    {
        if (!File.Exists(ShallowFile())) return null;
        return Git("log", "--no-show-signature", "--encoding=UTF-8", "--max-parents=0", "--format=%H %cI")
            .Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(line => line.Split(' '))
            .Select(commit => (Hash: commit[0], Date: (DateTimeOffset?)GitLogParser.ToDate(commit[1])))
            .OrderByDescending(commit => commit.Date)
            .FirstOrDefault(commit => IsCutOff(commit.Hash)).Date;
    }

    /// <summary>Where Git notes at which commits a shallow clone ends. In a complete one, there is no such file.</summary>
    private string ShallowFile() => Path.Combine(_repoPath, Git("rev-parse", "--git-path", "shallow").TrimEnd('\n'));

    /// <summary>
    /// Whether a commit without known predecessors had some that this shallow clone lacks. To Git, such a
    /// commit adds all files; only the commit itself still names its parents.
    /// </summary>
    public bool IsCutOff(string commit) => NamesParents(Git("cat-file", "commit", commit));

    private static bool NamesParents(string commit) => commit.Split("\n\n", 2)[0].Contains("\nparent "); // the message comes after that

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

    /// <summary>False for a bare repository. Next to several worktrees of one, there can be a <c>.git</c> that leads to it.</summary>
    public bool HasWorkTree() => Git("rev-parse", "--is-inside-work-tree").Trim() == "true";

    /// <summary>All files of the repository: without ignored ones and submodules, but with new files.</summary>
    public HashSet<string> GetAllFiles() =>
        Git("ls-files", "-z", "--cached", "--others", "--exclude-standard")
            .Split('\0', StringSplitOptions.RemoveEmptyEntries).ToHashSet(StringComparer.Ordinal);

    /// <summary>
    /// The files that are gone although nobody told Git. Those of a folder that was replaced by a link are, too: Git does
    /// not look behind it. Those that a sparse checkout leaves out are not.
    /// </summary>
    public HashSet<string> GetDeletedFiles() =>
        Git("diff-files", "-z", "--name-only", "--diff-filter=D", "--ignore-submodules=dirty") // does not look for changes in them
            .Split('\0', StringSplitOptions.RemoveEmptyEntries).ToHashSet(StringComparer.Ordinal);

    /// <summary>All files of the latest commit, wherever they are now.</summary>
    public HashSet<string> GetCommittedFiles() =>
        Git("ls-tree", "-r", "-z", "--name-only", "HEAD").Split('\0', StringSplitOptions.RemoveEmptyEntries).ToHashSet(StringComparer.Ordinal);

    /// <summary>The files that a sparse checkout leaves out of the working tree, although they are still there.</summary>
    public HashSet<string> GetFilesLeftOut() =>
        Git("ls-files", "-z", "-t").Split('\0').Where(entry => entry.StartsWith("S ")) // for "skip-worktree"
            .Select(entry => entry[2..]).ToHashSet(StringComparer.Ordinal);

    /// <summary>
    /// The branch that changes are usually meant for, under one of the common names; null if there is none. With the
    /// full name, such as <c>refs/remotes/origin/main</c>: a tag or another branch can be called <c>origin/main</c>, too.
    /// </summary>
    public string? FindMainBranch()
    {
        var names = new[] { "remotes/origin/HEAD", "remotes/origin/main", "remotes/origin/master", "heads/main", "heads/master" };
        var branches = Git(["for-each-ref", "--format=%(refname) %(symref)", .. names.Select(name => "refs/" + name)])
            .Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(line => line.Split(' '))
            .ToDictionary(branch => branch[0], branch => branch[1] == "" ? branch[0] : branch[1]); // HEAD stands for another one
        return names.Select(name => branches.GetValueOrDefault("refs/" + name)).FirstOrDefault(branch => branch != null);
    }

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
    private string CacheKey()
    {
        var head = Git("log", "--no-show-signature", "-1", "--format=%H").Trim();
        var edge = ShallowFile(); // whoever fetches older commits does not move HEAD
        var end = File.Exists(edge) ? "until " + Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(edge))) : "complete";
        return string.Join(' ', [head, end, .. LogCommand]);
    }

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
