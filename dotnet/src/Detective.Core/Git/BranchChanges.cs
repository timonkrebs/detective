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
        FollowFolders();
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

    /// <summary>
    /// Git recognizes a renamed file by its content. The single line of an <c>index.ts</c> is not enough
    /// for that when it changes as well, but the file moves along with the others in its folder.
    /// </summary>
    private void FollowFolders()
    {
        var moved = Files.Where(file => file.Key != file.Value).Select(MovedFolder).GroupBy(folder => folder.From, folder => folder.To)
            .ToDictionary(folders => folders.Key, folders => folders.GroupBy(to => to).MaxBy(group => group.Count())!.Key);
        foreach (var file in Files.Keys.Where(file => !Exists(file)).ToList())
        {
            var from = PathUtils.Dirname(file);
            while (from != "." && !moved.ContainsKey(from)) from = PathUtils.Dirname(from);
            if (!moved.TryGetValue(from, out var to) || Files[file].StartsWith(to + "/", StringComparison.Ordinal)) continue;
            if (PathUtils.Normalize(to + "/" + file[(from == "." ? 0 : from.Length)..]) is var now && Exists(now)) Files[file] = now;
        }

        bool Exists(string file) => File.Exists(Path.Combine(_repoPath, file));
    }

    /// <summary>For <c>libs/orders/src/order.ts</c> that is now <c>libs/sales/src/sale.ts</c>, the folder <c>libs/orders</c> has moved.</summary>
    private static (string From, string To) MovedFolder(KeyValuePair<string, string> file)
    {
        var (from, to) = (PathUtils.Dirname(file.Key), PathUtils.Dirname(file.Value));
        while (from != "." && Path.GetFileName(from) == Path.GetFileName(to))
            (from, to) = (PathUtils.Dirname(from), PathUtils.Dirname(to));
        return (from, to);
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
