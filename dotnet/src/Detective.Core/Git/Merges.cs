using System.Text.RegularExpressions;

namespace Detective.Core.Git;

/// <summary>
/// Knows why the merges on the main line changed a file. "Merge pull request #4 from ..." does not tell,
/// nor does the name of whoever clicked on the button.
/// </summary>
internal sealed partial class Merges
{
    /// <summary>For <see cref="GitLogProvider.GetCommits"/>: no user types these separators.</summary>
    public const string LogFormat = "%x1e%H%x1f%P%x1f%an%x1f%s%x1f%b%x1f";

    /// <param name="Index">The latest commit has the lowest one.</param>
    /// <param name="Files">Those the commit changed; none if it is a merge itself.</param>
    /// <param name="IsCutOff">Then nobody knows what it changed. The files are all that the branch may have changed until then.</param>
    private sealed record Commit(int Index, string[] Parents, string Author, string Subject, string Body, string[] Files, bool IsCutOff = false);

    private readonly Dictionary<string, Commit> _commits = new();
    private readonly Dictionary<string, ILookup<string, Commit>> _merged = new(); // by the merge on the main line and by file

    /// <param name="mainLine">The commits of the main line, the latest first.</param>
    public Merges(string log, IReadOnlyList<string> mainLine, GitLogProvider git)
    {
        foreach (var record in log.Split('\x1e'))
            if (record.Split('\x1f') is [var hash, var parents, var author, var subject, var body, var files])
                _commits[hash] = new Commit(
                    _commits.Count, parents.Split(' ', StringSplitOptions.RemoveEmptyEntries), author, subject, body,
                    files.Split(['\0', '\n'], StringSplitOptions.RemoveEmptyEntries));

        var seen = mainLine.ToHashSet();
        foreach (var merge in mainLine.Reverse()) // later merges can lead to the same commits
        {
            var parents = new Stack<string>(ParentsOf(merge).Skip(1));
            var merged = new List<Commit>();
            while (parents.TryPop(out var hash))
            {
                if (!seen.Add(hash) || !_commits.TryGetValue(hash, out var commit)) continue;
                merged.Add(
                    commit.Parents.Length > 0 ? commit
                    : git.IsCutOff(hash) ? commit with { Files = git.GetDifferentFiles(hash, ParentsOf(merge)[0]), IsCutOff = true }
                    : commit with { Files = [.. git.GetFiles(hash).Keys] });
                foreach (var parent in commit.Parents) parents.Push(parent);
            }
            _merged[merge] = merged.SelectMany(commit => commit.Files, (commit, file) => (commit, file))
                .ToLookup(change => change.file, change => change.commit);
        }
    }

    private string[] ParentsOf(string hash) => _commits.TryGetValue(hash, out var commit) ? commit.Parents : [];

    /// <summary>Who changed a file and why. Null if the commit is not a merge.</summary>
    /// <param name="formerNames">Of the file on the main line: the branch may not know yet that it was renamed.</param>
    public (string Author, string Message)? Explain(string hash, FileChange change, IEnumerable<string> formerNames)
    {
        if (ParentsOf(hash).Length < 2) return null;
        var merge = _commits[hash];
        var title = TitleOf(merge);

        var names = new[] { change.Path, change.OldPath }.OfType<string>();
        var commits = CommitsOf(names);
        if (commits.Count == 0) commits = CommitsOf(formerNames);
        if (commits.Count > 0)
            return (Join(", ", commits.Select(commit => commit.Author)), title ?? Join("; ", commits.Select(commit => commit.Subject)));

        // Either whoever merged had to change the file, such as after a conflict, or a shallow clone does not know
        // the beginning of the branch, but still who worked on it.
        return ((CommitsOf(names.Concat(formerNames), cutOff: true).FirstOrDefault() ?? merge).Author, title ?? merge.Subject);

        List<Commit> CommitsOf(IEnumerable<string> names, bool cutOff = false) =>
            names.SelectMany(name => _merged[hash][name]).Where(commit => commit.IsCutOff == cutOff).OrderBy(commit => commit.Index).ToList();
    }

    /// <summary>
    /// What a merge is about in the words of its author: GitHub, GitLab and Bitbucket put the title of a pull
    /// request into the first line after the subject, Gitea, Forgejo and, if asked to, GitHub into the subject.
    /// Null if there is none.
    /// </summary>
    private static string? TitleOf(Commit merge)
    {
        if (!merge.Subject.StartsWith("Merge ") && !merge.Subject.StartsWith("Merged in ")) return merge.Subject;
        if (TitleInSubject().Match(merge.Subject) is { Success: true } match) return match.Groups["title"].Value;
        var line = merge.Body.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
        return line == null || WrittenByTools().IsMatch(line) ? null : line;
    }

    [GeneratedRegex(@"^Merge pull request '(?<title>.+)' \([#!]\d+\) from |^(?<title>.+ \(#\d+\))$")]
    private static partial Regex TitleInSubject();

    /// <summary>A list of conflicts or of the merged commits, or a trailer such as <c>Signed-off-by:</c>.</summary>
    [GeneratedRegex(
        @"^(#+ |\* .+:( \(\d+ commits\))?$|Conflicts:|([\w-]+-by|Reviewed-on|Change-Id):)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex WrittenByTools();

    private static string Join(string separator, IEnumerable<string> texts)
    {
        var all = texts.Distinct().ToList();
        return all.Count <= 3 ? string.Join(separator, all) : $"{string.Join(separator, all.Take(3))} and {all.Count - 3} more";
    }
}
