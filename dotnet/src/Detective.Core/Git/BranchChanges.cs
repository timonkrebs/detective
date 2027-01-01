using Detective.Core.Infrastructure;

namespace Detective.Core.Git;

/// <summary>
/// What changed since the current branch split off from another one, such as the target of a
/// pull request. Changes that are not committed yet count as well.
/// </summary>
internal sealed class BranchChanges
{
    /// <summary>For commands that change a copy of the index: if it is split, Git writes a part of it into the repository.</summary>
    private static readonly string[] CompleteIndex = ["-c", "core.splitIndex=false"];

    private readonly string _repoPath;
    private readonly bool _isShallow;

    /// <param name="target">A branch, or any other name git has for a commit.</param>
    public BranchChanges(string repoPath, string target)
    {
        _repoPath = repoPath;
        _isShallow = GitLogProvider.IsShallow(repoPath);
        Base = FindBase(target);

        var status = new Dictionary<string, char>();
        foreach (var (letter, file, now) in ReadDiff()) (status[file], Files[file]) = (letter, now);
        FollowFolders(status);

        // Most new files are among them, but not those that Git could not add to the copy of its index.
        var others = Git("ls-files", "-z", "--others", "--exclude-standard").Split('\0', StringSplitOptions.RemoveEmptyEntries)
            .Select(file => file.TrimEnd('/')); // another repository in this one has a slash at the end
        foreach (var file in others.Except(Files.Values)) Files.TryAdd(file, file);
    }

    /// <summary>The last commit that both branches have in common.</summary>
    public string Base { get; }

    /// <summary>
    /// The changed files: the name each one had at the <see cref="Base"/>, and the current one. For new and deleted ones,
    /// both are the same. If the content of a file is in another one now, both of them have its name.
    /// </summary>
    public Dictionary<string, string> Files { get; } = new();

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
    /// <param name="status">What happened to each file, see <see cref="ReadDiff"/>.</param>
    private void FollowFolders(Dictionary<string, char> status)
    {
        var moved = Files.Where(file => file.Key != file.Value).Select(MovedFolder).GroupBy(folder => folder.From, folder => folder.To)
            .ToDictionary(folders => folders.Key, folders => folders.GroupBy(to => to).MaxBy(group => group.Count())!.Key);
        foreach (var file in status.Keys.Where(file => status[file] == 'D'))
        {
            var from = PathUtils.Dirname(file);
            while (from != "." && !moved.ContainsKey(from)) from = PathUtils.Dirname(from);
            if (!moved.TryGetValue(from, out var to)) continue;
            var now = PathUtils.Normalize(to + "/" + file[(from == "." ? 0 : from.Length)..]);
            if (status.GetValueOrDefault(now) is not ('A' or 'M')) continue; // another file that stayed the same, or none
            if (status[now] == 'A') Files.Remove(now); // it is the deleted one and not a new one
            Files[file] = now;
        }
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
    /// What happened to each file, as a letter: it was added, deleted, modified or renamed, or it became a link (type).
    /// Then the name it had before, and the current one.
    /// </summary>
    private IEnumerable<(char Status, string File, string Now)> ReadDiff()
    {
        using var fields = Diff().Split('\0').AsEnumerable().GetEnumerator();
        while (fields.MoveNext() && fields.Current.Length > 0)
        {
            var status = fields.Current[0];
            fields.MoveNext();
            var file = fields.Current;
            if (status == 'R') fields.MoveNext(); // only then, there are two names
            yield return (status, file, fields.Current);
        }
    }

    /// <summary>
    /// When the date of a file does not tell whether it changed, as in a copied repository, Git compares the contents.
    /// It notes the answer in its index and locks that for a moment, in which nobody could commit. Hence the copy.
    /// Without a place for one, Git can still do that, or it leaves it out if nobody can write there either.
    /// The copy also gets the new files, or Git would not recognize those that somebody moved without telling it.
    /// </summary>
    private string Diff()
    {
        string[] diff = ["diff", "-z", "--find-renames", "--name-status", Base, "--"];
        var index = GitPath("index");
        try
        {
            using var temp = new TempFolder();
            if (File.Exists(index)) File.Copy(index, temp.PathOf("index"));
            var copy = ("GIT_INDEX_FILE", temp.PathOf("index"));
            // This also writes an object without any content, which must not get into the repository, either. Some files
            // cannot be added, such as those in a folder that a sparse checkout leaves out.
            ProcessRunner.Run([.. CompleteIndex, "add", "--intent-to-add", "--ignore-errors", "."], _repoPath, copy,
                ("GIT_OBJECT_DIRECTORY", temp.PathOf("")), ("GIT_ALTERNATE_OBJECT_DIRECTORIES", GitPath("objects")));
            return ProcessRunner.Git(_repoPath, [.. CompleteIndex, .. diff], copy);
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

    private string GitPath(string name) => Path.Combine(_repoPath, Git("rev-parse", "--git-path", name).TrimEnd('\n'));

    private string Git(params string[] args) => ProcessRunner.Git(_repoPath, args);
}
