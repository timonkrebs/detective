using System.Collections.Concurrent;
using System.Runtime.ExceptionServices;
using Detective.Core.Git;
using Detective.Core.Infrastructure;
using Detective.Core.Model;
using Detective.Core.Roslyn;

namespace Detective.Core.Analysis;

/// <summary>
/// Follows the complexity and the size of files through the history. Only the main line counts, where a
/// merged pull request is a single change: in the log of all commits, parallel branches take turns, and
/// the values would jump back and forth between them. Port of <c>trend-analyzer.ts</c>.
/// </summary>
public sealed class TrendAnalyzer
{
    // Whoever changes this: the README, the help of the CLI, the description of the MCP tool and the WPF app name it, too.

    /// <summary>How many commits count when nothing else is asked for: the question is what happened lately.</summary>
    public const int DefaultCommits = 100;

    private readonly string _repoPath;
    private readonly GitLogProvider _git;
    private readonly bool _demoMode;

    // By content and language: what a file was like in the past does not change any more.
    private readonly ConcurrentDictionary<(string Blob, string Language), FileState> _states = new();

    public TrendAnalyzer(string repoPath, GitLogProvider git, bool demoMode = false) => (_repoPath, _git, _demoMode) = (repoPath, git, demoMode);

    /// <param name="limits">With 0 commits, the whole history counts.</param>
    /// <param name="inScope">Which files are of interest.</param>
    /// <param name="withUnchanged">Whether to include files that did not change at all.</param>
    /// <param name="progress">Is told from any thread how many versions of files were measured, and how many there are.</param>
    public TrendResult Calc(
        Config config, Limits limits, Func<string, bool> inScope, bool withUnchanged = false,
        Action<int, int>? progress = null, CancellationToken cancel = default)
    {
        if (limits.LimitCommits == null && limits.LimitMonths is not > 0) limits = new Limits { LimitCommits = DefaultCommits };

        var commits = _git.GetMainLineCommits();
        var count = limits.LimitCommits is int limit and > 0 ? Math.Min(limit, commits.Count) : commits.Count;
        while (count > 0 && commits[count - 1].Date < limits.Since) count--;
        // The first commit of a shallow clone is no change: it contains everything that was there before.
        var isIncomplete = count == commits.Count && _git.IsCutOff(commits[^1].Hash);
        if (isIncomplete) count--;
        var startCommit = count < commits.Count ? commits[count].Hash : null;

        // The log filters do not apply: the values would change for no apparent reason.
        var log = _git.GetMainLine(commits[0].Hash, "--no-abbrev", $"--max-count={count}");
        var merges = new Merges(
            _git.GetCommits(commits[0].Hash, after: startCommit), commits.Take(count).Select(commit => commit.Hash).ToList(), _git);

        var filter = new GlobMatcher(config.Filter.Files);
        var files = _git.GetFiles(commits[0].Hash).Where(file => filter.IsMatch(file.Key) && inScope(file.Key)).ToList();
        var changes = FindChanges(files.Select(file => file.Key), GitLogParser.ReadCommits(log));
        if (!withUnchanged) files.RemoveAll(file => changes[file.Key].Count == 0);

        Measure(files.SelectMany(file => changes[file.Key].SelectMany(BlobsOf).Append(file.Value).Select(blob => (blob, LanguageOf(file.Key)))), progress, cancel);

        return new TrendResult
        {
            Commits = count,
            StartCommit = startCommit,
            Start = commits[Math.Min(count, commits.Count - 1)].Date,
            IsHistoryIncomplete = isIncomplete,
            Files = files.Select(file => ToTrend(file.Key, file.Value, changes[file.Key])).OfType<FileTrend>()
                .OrderByDescending(file => file.Rise).ThenByDescending(file => file.Now.Complexity).ToList(),
        };

        FileTrend? ToTrend(string file, string blob, List<Change> changesOfFile)
        {
            if (StateOf(file, blob) is not { } now) return null;
            if (changesOfFile.Count == 0) return new FileTrend(file, null, now, now, []);

            var formerNames = changesOfFile.Select(change => change.File.OldPath).OfType<string>().ToList();
            var first = changesOfFile[0];
            var start = StateOf(file, first.File.Blobs.Before);
            var state = start;
            var versions = new List<FileVersion>();
            foreach (var (index, header, change) in changesOfFile)
            {
                if (StateOf(file, change.Blobs.After) is not { } after) continue; // it was deleted for a while
                state ??= after;
                var (author, message) = merges.Explain(commits[index].Hash, change, formerNames) ?? (header.UserName, header.Message);
                versions.Add(new FileVersion(
                    count - index, commits[index].Hash, commits[index].Date, _demoMode ? DemoUsers.Of(index) : author, message,
                    change.Added, change.Removed, after, after.Complexity - state.Complexity));
                state = after;
            }
            // At the beginning of the history, there are no new files yet.
            var isNew = first.File.Blobs.Before == null && first.Index < commits.Count - 1;
            return new FileTrend(file, isNew ? commits[first.Index].Date : null, start ?? versions[0].State, now, versions);
        }
    }

    /// <param name="Index">Position of the commit on the main line.</param>
    private sealed record Change(int Index, LogHeader Header, FileChange File);

    private static IEnumerable<string> BlobsOf(Change change) => new[] { change.File.Blobs.Before, change.File.Blobs.After }.OfType<string>();

    /// <summary>The commits that changed a file, the first one first. The files have the names of today.</summary>
    private static Dictionary<string, List<Change>> FindChanges(IEnumerable<string> files, IEnumerable<(string Header, List<FileChange> Files)> log)
    {
        var changes = files.ToDictionary(file => file, _ => new List<Change>());
        var names = changes.Keys.ToDictionary(file => file); // from the name at the time of the commit
        foreach (var (index, commit) in log.Index())
        {
            var header = GitLogParser.ParseHeader(commit.Header);
            var renamed = new List<(string OldName, string? File)>();
            foreach (var change in commit.Files)
            {
                if (names.TryGetValue(change.Path, out var file)) changes[file].Add(new Change(index, header, change));
                if (change.OldPath == null) continue;
                names.Remove(change.Path);
                renamed.Add((change.OldPath, file));
            }
            // At the end: a new file may have taken over the name in the same commit. Before it, the name
            // belonged to the renamed file, even if that one does not exist any more.
            foreach (var (oldName, file) in renamed)
                if (file != null) names[oldName] = file;
                else names.Remove(oldName);
        }
        foreach (var changesOfFile in changes.Values) changesOfFile.Reverse();
        return changes;
    }

    private static string LanguageOf(string file) => Path.GetExtension(file);

    /// <summary>Null if there was no file, or none that can be analyzed.</summary>
    private FileState? StateOf(string file, string? blob) =>
        blob == null ? null : _states.GetValueOrDefault((blob, LanguageOf(file)));

    private void Measure(IEnumerable<(string Blob, string Language)> versions, Action<int, int>? progress, CancellationToken cancel)
    {
        var languages = versions.Distinct().Where(version => !_states.ContainsKey(version)).ToLookup(version => version.Blob, version => version.Language);
        var measured = 0;
        try
        {
            Parallel.ForEach(
                Partitioner.Create(BlobReader.Read(_repoPath, languages.Select(blob => blob.Key).ToList()), EnumerablePartitionerOptions.NoBuffering),
                new ParallelOptions
                {
                    CancellationToken = cancel,
                    // Whoever shows the progress needs a thread as well.
                    MaxDegreeOfParallelism = progress == null ? -1 : Math.Max(1, Environment.ProcessorCount - 1),
                },
                version =>
                {
                    using var reader = new StreamReader(new MemoryStream(version.Content));
                    var sourceCode = reader.ReadToEnd();
                    foreach (var language in languages[version.Blob])
                        if (Measure(language, sourceCode) is { } state) _states[(version.Blob, language)] = state;
                    progress?.Invoke(Interlocked.Increment(ref measured), languages.Count);
                });
        }
        catch (AggregateException e)
        {
            ExceptionDispatchInfo.Throw(e.InnerExceptions[0]);
        }
    }

    private static FileState? Measure(string language, string sourceCode)
    {
        try
        {
            return new FileState(Complexity.Of(language, sourceCode), CSharpComplexityAnalyzer.CountLines(sourceCode));
        }
        catch
        {
            return null; // The hotspots leave out files that cannot be analyzed, too.
        }
    }
}
