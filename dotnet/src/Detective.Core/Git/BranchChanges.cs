using Detective.Core.Infrastructure;

namespace Detective.Core.Git;

/// <summary>
/// What changed since the current branch split off from another one, such as the target of a
/// pull request. Changes that are not committed yet count as well.
/// </summary>
internal sealed class BranchChanges
{
    private readonly string _repoPath;
    private readonly bool _isShallow;

    /// <param name="target">A branch, or any other name git has for a commit.</param>
    public BranchChanges(string repoPath, string target)
    {
        _repoPath = repoPath;
        _isShallow = GitLogProvider.IsShallow(repoPath);
        Base = FindBase(target);
        foreach (var file in GitLogParser.ParseDiff(Diff()))
            Files[file.OldPath ?? file.Path] = file.Path;
        FollowFolders();
        NewFiles = Git("ls-files", "-z", "--others", "--exclude-standard").Split('\0', StringSplitOptions.RemoveEmptyEntries);
    }

    /// <summary>The last commit that both branches have in common.</summary>
    public string Base { get; }

    /// <summary>The changed files: the name each one had at the <see cref="Base"/>, and the current one.</summary>
    public Dictionary<string, string> Files { get; } = new();

    /// <summary>Those that Git does not track yet.</summary>
    public string[] NewFiles { get; }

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

        bool Exists(string file) => File.Exists(Path.Combine(_repoPath, file)) && !SourceFiles.IsBehindLink(_repoPath, file);
    }

    /// <summary>For <c>libs/orders/src/order.ts</c> that is now <c>libs/sales/src/sale.ts</c>, the folder <c>libs/orders</c> has moved.</summary>
    private static (string From, string To) MovedFolder(KeyValuePair<string, string> file)
    {
        var (from, to) = (PathUtils.Dirname(file.Key), PathUtils.Dirname(file.Value));
        while (from != "." && Path.GetFileName(from) == Path.GetFileName(to))
            (from, to) = (PathUtils.Dirname(from), PathUtils.Dirname(to));
        return (from, to);
    }

    /// <summary>
    /// When the date of a file does not tell whether it changed, as in a copied repository, Git compares the contents.
    /// It notes the answer in its index and locks that for a moment, in which nobody could commit. Hence the copy.
    /// Without a place for one, Git can still do that, or it leaves it out if nobody can write there either.
    /// </summary>
    private string Diff()
    {
        string[] diff = ["diff", "-z", "--find-renames", "--numstat", Base];
        var index = Path.Combine(_repoPath, Git("rev-parse", "--git-path", "index").TrimEnd('\n'));
        try
        {
            using var temp = new TempFolder();
            if (File.Exists(index)) File.Copy(index, temp.PathOf("index"));
            return ProcessRunner.Git(_repoPath, diff, ("GIT_INDEX_FILE", temp.PathOf("index")));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return Git(diff);
        }
    }

    private string FindBase(string target)
    {
        var (code, commit, error) = ProcessRunner.Run(new[] { "merge-base", "--", target, "HEAD" }, _repoPath);
        if (code == 0) return commit.Trim();
        throw new InvalidOperationException(
            (error.Length > 0 ? $"'{target}' cannot be compared: {error.Trim()}." : $"'{target}' and the current branch have no commit in common.")
            + (_isShallow ? " This clone is shallow: fetch the whole history, with actions/checkout by 'fetch-depth: 0'." : ""));
    }

    private string Git(params string[] args) => ProcessRunner.Git(_repoPath, args);
}
