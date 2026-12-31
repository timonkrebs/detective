using Detective.Core.Git;
using Detective.Core.Infrastructure;
using Detective.Core.Model;

namespace Detective.Core.Analysis;

/// <summary>What else the commits changed that changed the files in question. New compared to the original.</summary>
internal sealed class RelatedChanges
{
    // Chosen by asking about changes in the histories of MemoizR, Kavita, Squidex and this repository: what would the
    // commits before them have told about the other files of the change? The limits are loose, because the lists only
    // say where to look. The README names most of them, too.
    private const int MaxFilesPerCommit = 200; // so does the description of the tool
    private const int MaxCommits = 3;
    private const int LatestCommits = 30;
    private const int MinTogether = 3;
    private const double MinStrength = 0.25;
    private const double GoodStrength = 0.4;
    private const int MaxCompanions = 10; // here as well
    private const int MaxWeakCompanions = 3; // a longer list needs good reasons

    private readonly Func<string, bool> _exists;
    private readonly Func<string, bool> _isCommitted;
    private readonly GlobMatcher _isCovered; // the other files are only known to whoever asks about them
    private readonly List<Commit> _commits = new(); // the latest first
    private readonly Dictionary<string, int> _added = new(); // the number of the commit that added a file

    /// <param name="filter">Only what it excludes counts: texts, templates or documents belong to a change like code.</param>
    /// <param name="exists">Tells whether a file is still there.</param>
    /// <param name="isCommitted">Tells whether the latest commit has a file.</param>
    public RelatedChanges(string log, Filter filter, Func<string, bool> exists, Func<string, bool> isCommitted)
    {
        _exists = exists;
        _isCommitted = isCommitted;
        _isCovered = new GlobMatcher(filter.Files.Where(glob => glob.StartsWith('!')));

        var replaced = new HashSet<string>();
        GitLogParser.Parse(log, entry =>
        {
            // Two branches can add the same file, for example if one of them was merged as a single new commit. Then the
            // first time counts. But what had the same name before the file was deleted was another one.
            foreach (var file in entry.Body)
                if (file.IsNew && !replaced.Contains(file.Path)) _added[file.Path] = _commits.Count;
                else if (file.IsDeleted && _added.ContainsKey(file.Path)) replaced.Add(file.Path);
            _commits.Add(new Commit(_commits.Count, entry, entry.Body.Count(file => _isCovered.IsMatch(file.Path))));
        }, new ParseOptions { Filter = new Filter { Files = ["**"], Logs = filter.Logs } });
    }

    /// <param name="number">Counted from the latest commit on.</param>
    /// <param name="size">The number of files without the excluded ones.</param>
    private sealed class Commit(int number, LogEntry entry, int size)
    {
        public int Number => number;
        public CommitInfo Info { get; } = new(entry.Header.Hash, entry.Header.Date, entry.Header.Message);
        public List<LogBodyEntry> Body => entry.Body;
        public HashSet<string> Files { get; } = entry.Body.Select(file => file.Path).ToHashSet();
        public IEnumerable<string> NewFiles => Body.Where(file => file.IsNew).Select(file => file.Path);
        public bool IsSmall => size <= MaxFilesPerCommit;
        /// <summary>The more files a commit changed, the less it says about any two of them.</summary>
        public double Weight => Math.Min(1, 20.0 / size);
    }

    /// <summary>How many commits changed a file, how many of them are too large to count below, and the date of the latest.</summary>
    public (int All, int Large, DateTimeOffset? Latest) CountCommits(string file)
    {
        var commits = CommitsTo(file);
        return (commits.Count, commits.Count(commit => !commit.IsSmall), commits.FirstOrDefault()?.Info.Date);
    }

    /// <summary>
    /// A file with the same name that was deleted by the commit that added this one. Then it may have been moved, and
    /// changed so much at the same time that Git takes it for a new file.
    /// </summary>
    public string? FindOldName(string file) =>
        (from commit in CommitsTo(file)
         let added = commit.Body.Find(other => other.IsNew && other.Path == file)
         where added != null
         let deleted = commit.Body.FindAll(other => other.IsDeleted && Path.GetFileName(other.PathThen) == Path.GetFileName(added.PathThen))
         where deleted.Count == 1
         select deleted[0].Path).FirstOrDefault();

    /// <summary>Other files that many of the latest commits to one of the files changed, too: those with the strongest signs first.</summary>
    public List<Companion> FindFiles(IReadOnlySet<string> files) =>
        files.SelectMany(file => FindFiles(file, files))
            .OrderByDescending(companion => companion.Strength).ThenBy(companion => companion.FileName, StringComparer.Ordinal)
            .DistinctBy(companion => companion.FileName) // the strongest reason is enough
            .Where((companion, i) => i < MaxWeakCompanions || companion.Strength >= GoodStrength)
            .Take(MaxCompanions).ToList();

    private IEnumerable<Companion> FindFiles(string file, IReadOnlySet<string> files)
    {
        var latest = CommitsTo(file).Where(commit => commit.IsSmall).Take(LatestCommits).ToList();
        return from other in latest.SelectMany(commit => commit.Files).CountBy(other => other)
               where other.Value >= MinTogether && !files.Contains(other.Key) && IsWorthNaming(other.Key) // most are out already here
               // The commits from before the other file was added could not change it.
               let commits = latest.FindAll(commit => commit.Number <= _added.GetValueOrDefault(other.Key, int.MaxValue))
               let together = commits.FindAll(commit => commit.Files.Contains(other.Key))
               let strength = together.Sum(commit => commit.Weight) / (commits.Sum(commit => commit.Weight) + 1)
               where together.Count >= MinTogether && strength >= MinStrength
               select new Companion(other.Key, file, together.Count, commits.Count, together[0].Info, strength);
    }

    /// <summary>
    /// The commits that changed most of the files; of those that changed equally many, the latest. For a new file, those
    /// that added a similar one count.
    /// </summary>
    public List<RelatedCommit> FindCommits(IReadOnlySet<string> files)
    {
        var similar = new Dictionary<string, int>();
        var common = files.SelectMany(file => CommitsTo(file) is { Count: > 0 } commits ? commits
                : _isCommitted(file) ? [] // its commits are excluded, or a shallow clone lacks them
                : CommitsThatAddedSimilar(file, similar))
            .Where(commit => commit.IsSmall).CountBy(commit => commit.Number)
            .Select(entry => (Commit: _commits[entry.Key], Count: entry.Value)).ToList();
        // What changed along more often, and with more of the files, more likely has to do with them.
        var weights = new Dictionary<string, int>();
        foreach (var (commit, count) in common)
            foreach (var file in commit.Files) weights[file] = weights.GetValueOrDefault(file) + count;

        var commits = from entry in common
                      orderby entry.Count descending, entry.Commit.Number
                      let others = entry.Commit.Body.Where(file => !files.Contains(file.Path) && IsWorthNaming(file.Path)).DistinctBy(file => file.Path)
                          .OrderByDescending(file => similar.GetValueOrDefault(file.Path)).ThenByDescending(file => weights[file.Path])
                          .ThenBy(file => file.Path, StringComparer.Ordinal)
                          .ToLookup(file => file.IsNew, file => file.Path)
                      select new RelatedCommit(entry.Commit.Info, entry.Count, others[true].ToList(), others[false].ToList());
        // Those that changed nothing but one of the files tell the least, so they only fill the gaps.
        return commits.Where(commit => !IsAlone(commit)).Concat(commits.Where(IsAlone)).Take(MaxCommits).ToList();

        static bool IsAlone(RelatedCommit commit) => commit is { Common: 1, AlsoAdded: [], AlsoChanged: [] };
    }

    /// <summary>
    /// What somebody did who added a file of the same kind next to this one tells what a new file needs. If there is none
    /// in the same folder, the nearest one above it counts, with everything in it.
    /// </summary>
    /// <param name="similar">Receives these other files, and how many characters at the end of their paths are the same.</param>
    private List<Commit> CommitsThatAddedSimilar(string file, Dictionary<string, int> similar)
    {
        var folder = file[..(file.LastIndexOf('/') + 1)];
        var commits = Find(other => other.LastIndexOf('/') < folder.Length);
        while (commits.Count == 0 && folder != "")
        {
            folder = folder[..(folder.TrimEnd('/').LastIndexOf('/') + 1)];
            commits = Find(_ => true);
        }
        return commits;

        List<Commit> Find(Func<string, bool> isWanted)
        {
            var found = (from commit in _commits
                         where commit.IsSmall
                         from other in commit.NewFiles
                         where other.StartsWith(folder, StringComparison.Ordinal) && Kind(other) == Kind(file) && isWanted(other)
                               && (_isCovered.IsMatch(other) || !_isCovered.IsMatch(file))
                         select (Commit: commit, File: other)).ToList();
            foreach (var (_, other) in found) similar[other] = Math.Max(similar.GetValueOrDefault(other), CommonEnd(file, other));
            return found.Select(other => other.Commit).Distinct().ToList();
        }

        // Its extension, or its name if there is none, as for a Dockerfile.
        static string Kind(string path) => Path.GetExtension(path) is { Length: > 1 } extension ? extension : Path.GetFileName(path);

        static int CommonEnd(string a, string b) => a.Reverse().Zip(b.Reverse()).TakeWhile(pair => pair.First == pair.Second).Count();
    }

    private bool IsWorthNaming(string file) => _isCovered.IsMatch(file) && _exists(file);

    private List<Commit> CommitsTo(string file) => _commits.FindAll(commit => commit.Files.Contains(file));
}
