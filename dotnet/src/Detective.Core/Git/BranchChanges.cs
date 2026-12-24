using Detective.Core.Infrastructure;

namespace Detective.Core.Git;

/// <summary>
/// What changed since the current branch split off from another one, such as the target of a
/// pull request. Changes that are not committed yet count as well.
/// </summary>
internal sealed class BranchChanges
{
    private readonly string _repoPath;

    /// <param name="target">A branch, or any other name git has for a commit.</param>
    public BranchChanges(string repoPath, string target)
    {
        _repoPath = repoPath;
        IsShallow = Git("rev-parse", "--is-shallow-repository").Trim() == "true";
        Base = FindBase(target);
        foreach (var file in GitLogParser.ParseDiff(Git("diff", "-z", "--find-renames", "--numstat", Base)))
            Files[file.OldPath ?? file.Path] = file.Path;
    }

    /// <summary>True when the clone does not hold the whole history.</summary>
    public bool IsShallow { get; }

    /// <summary>The last commit that both branches have in common.</summary>
    public string Base { get; }

    /// <summary>The changed files: the name each one had at the <see cref="Base"/>, and the current one.</summary>
    public Dictionary<string, string> Files { get; } = new();

    /// <summary>All files of the repository: without ignored ones and submodules, but with new files.</summary>
    public HashSet<string> AllFiles() =>
        Git("ls-files", "-z", "--cached", "--others", "--exclude-standard")
            .Split('\0', StringSplitOptions.RemoveEmptyEntries).ToHashSet(StringComparer.Ordinal);

    /// <summary>Writes all files as they were at the <see cref="Base"/> into a new folder.</summary>
    public void ExportBase(string folder)
    {
        // With an index of its own, this neither touches the repository nor runs any hooks.
        var index = ("GIT_INDEX_FILE", folder + ".index");
        var noLargeFiles = ("GIT_LFS_SKIP_SMUDGE", "1");
        ProcessRunner.Git(_repoPath, new[] { "read-tree", Base }, index);
        ProcessRunner.Git(_repoPath, new[] { "checkout-index", "--all", $"--prefix={PathUtils.ToPosix(folder)}/" }, index, noLargeFiles);
    }

    private string FindBase(string target)
    {
        var (code, commit, error) = ProcessRunner.Run("git", new[] { "merge-base", "--", target, "HEAD" }, _repoPath);
        if (code == 0) return commit.Trim();
        throw new InvalidOperationException(
            IsShallow ? $"'{target}' cannot be compared in a shallow clone. Fetch the whole history, with actions/checkout by 'fetch-depth: 0'."
            : error.Length > 0 ? $"'{target}' cannot be compared: {error.Trim()}"
            : $"'{target}' and the current branch have no commit in common.");
    }

    private string Git(params string[] args) => ProcessRunner.Git(_repoPath, args);
}
