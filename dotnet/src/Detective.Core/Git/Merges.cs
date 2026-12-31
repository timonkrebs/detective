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
    /// <param name="Files">Those the commit changed; none if it is a merge itself. Null if this is unknown.</param>
    private sealed record Commit(int Index, string[] Parents, string Author, string Subject, string Body, HashSet<string>? Files);

    private readonly Dictionary<string, Commit> _commits = new();
    private readonly Dictionary<string, List<Commit>> _merged = new(); // by the merge that brought them to the main line

    /// <param name="mainLine">The commits of the main line, the latest first.</param>
    /// <param name="isCutOff">See <see cref="GitLogProvider.IsCutOff"/>.</param>
    public Merges(string log, IReadOnlyList<string> mainLine, Func<string, bool> isCutOff)
    {
        foreach (var record in log.Split('\x1e'))
            if (record.Split('\x1f') is [var hash, var parents, var author, var subject, var body, var files])
                _commits[hash] = new Commit(
                    _commits.Count, parents.Split(' ', StringSplitOptions.RemoveEmptyEntries), author, subject, body,
                    files.Split(['\0', '\n'], StringSplitOptions.RemoveEmptyEntries).ToHashSet());

        var seen = mainLine.ToHashSet();
        foreach (var merge in mainLine.Reverse()) // later merges can lead to the same commits
        {
            var parents = new Stack<string>(ParentsOf(merge).Skip(1));
            var merged = new List<Commit>();
            while (parents.TryPop(out var hash))
            {
                if (!seen.Add(hash) || !_commits.TryGetValue(hash, out var commit)) continue;
                merged.Add(commit.Parents.Length == 0 && isCutOff(hash) ? commit with { Files = null } : commit);
                foreach (var parent in commit.Parents) parents.Push(parent);
            }
            if (merged.Count > 0) _merged[merge] = merged.OrderBy(commit => commit.Index).ToList();
        }
    }

    private string[] ParentsOf(string hash) => _commits.TryGetValue(hash, out var commit) ? commit.Parents : [];

    /// <summary>Who changed a file and why. Null if the commit is not a merge.</summary>
    /// <param name="formerNames">Of the file on the main line: the branch may not know yet that it was renamed.</param>
    public (string Author, string Message)? Explain(string hash, FileChange change, IEnumerable<string> formerNames)
    {
        if (ParentsOf(hash).Length < 2) return null;
        var (merge, merged) = (_commits[hash], _merged.GetValueOrDefault(hash, []));
        var title = TitleOf(merge);

        var commits = CommitsOf(new[] { change.Path, change.OldPath }.OfType<string>());
        if (commits.Count == 0) commits = CommitsOf(formerNames);
        if (commits.Count > 0)
            return (Join(", ", commits.Select(commit => commit.Author)), title ?? Join("; ", commits.Select(commit => commit.Subject)));

        // Either whoever merged had to change the file, such as after a conflict, or a shallow clone does not know
        // the beginning of the branch, but still who worked on it.
        return ((merged.Find(commit => commit.Files == null) ?? merge).Author, title ?? merge.Subject);

        List<Commit> CommitsOf(IEnumerable<string> names) => merged.FindAll(commit => commit.Files?.Overlaps(names) == true);
    }

    /// <summary>
    /// What a merge is about in the words of its author: GitHub, GitLab and Bitbucket put the title of a pull
    /// request into the first line after the subject, Gitea and Forgejo into the subject. Null if there is none.
    /// </summary>
    private static string? TitleOf(Commit merge)
    {
        if (!merge.Subject.StartsWith("Merge ") && !merge.Subject.StartsWith("Merged in ")) return merge.Subject;
        if (TitleInSubject().Match(merge.Subject) is { Success: true } match) return match.Groups[1].Value;
        var line = merge.Body.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
        return line == null || WrittenByTools().IsMatch(line) ? null : line;
    }

    [GeneratedRegex(@"^Merge pull request '(.+)' \([#!]\d+\) from ")]
    private static partial Regex TitleInSubject();

    /// <summary>A list of conflicts or of the merged commits, or a trailer such as <c>Signed-off-by:</c>.</summary>
    [GeneratedRegex(
        @"^(#(?!\d)|\* .+:( \(\d+ commits\))?$|Conflicts:|([\w-]+-by|Reviewed-on|Change-Id):)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex WrittenByTools();

    private static string Join(string separator, IEnumerable<string> texts)
    {
        var all = texts.Distinct().ToList();
        return all.Count <= 3 ? string.Join(separator, all) : $"{string.Join(separator, all.Take(3))} and {all.Count - 3} more";
    }
}
