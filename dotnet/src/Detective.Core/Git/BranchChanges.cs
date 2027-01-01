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

        var newFiles = ListFiles("--others", "--exclude-standard");
        var status = new Dictionary<string, char>();
        foreach (var (letter, file, now) in FindChanges(newFiles)) (status[file], Files[file]) = (letter, now);
        // Git writes a folder as it has known it from the start, even if it is "app" and not "App" by now. To Linux, these are two.
        foreach (var file in newFiles.Except(Files.Values, OperatingSystem.IsLinux() ? StringComparer.Ordinal : StringComparer.OrdinalIgnoreCase))
            if (Files.TryAdd(file, file)) status[file] = 'A';
        FollowFolders(status);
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
    /// <param name="status">What happened to each file, see <see cref="Change"/>.</param>
    private void FollowFolders(Dictionary<string, char> status)
    {
        var moved = Files.SelectMany(file => MovedFolders(file.Key, file.Value)).GroupBy(folder => folder.From, folder => folder.To)
            .ToDictionary(folders => folders.Key, folders => folders.GroupBy(to => to).MaxBy(group => group.Count())!.Key);
        foreach (var file in status.Keys.Where(file => status[file] == 'D'))
        {
            var now = FoldersAround(file).Where(moved.ContainsKey)
                .Select(from => PathUtils.Normalize(moved[from] + "/" + file[(from == "." ? 0 : from.Length)..]))
                .FirstOrDefault(name => status.GetValueOrDefault(name) is 'A' or 'M'); // and not another file that stayed the same
            if (now == null) continue;
            if (status[now] == 'A') Files.Remove(now); // it is the deleted one and not a new one
            Files[file] = now;
        }
    }

    private static IEnumerable<string> FoldersAround(string file)
    {
        var folder = PathUtils.Dirname(file);
        for (; folder != "."; folder = PathUtils.Dirname(folder)) yield return folder;
        yield return folder;
    }

    /// <summary>
    /// For <c>libs/orders/src/order.ts</c> that is now <c>libs/sales/src/sale.ts</c>, the folders <c>libs/orders/src</c> and
    /// <c>libs/orders</c> have moved.
    /// </summary>
    private static IEnumerable<(string From, string To)> MovedFolders(string file, string now)
    {
        var (from, to) = (PathUtils.Dirname(file), PathUtils.Dirname(now));
        while (from != to)
        {
            yield return (from, to);
            if (Path.GetFileName(from) != Path.GetFileName(to)) break;
            (from, to) = (PathUtils.Dirname(from), PathUtils.Dirname(to));
        }
    }

    /// <summary>
    /// When the date of a file does not tell whether it changed, as in a copied repository, Git compares the contents.
    /// It notes the answer in its index and locks that for a moment, in which nobody could commit. Hence the copy.
    /// Without a place for one, Git can still do that, or it leaves it out if nobody can write there either.
    /// </summary>
    private List<Change> FindChanges(List<string> newFiles)
    {
        try
        {
            using var temp = new TempFolder();
            lock (temp)
            {
                var index = GitPath("index");
                if (File.Exists(index)) File.Copy(index, temp.PathOf("index"));
                var changes = ReadDiff(ProcessRunner.Git(_repoPath, [.. CompleteIndex, .. DiffToBase], ("GIT_INDEX_FILE", temp.PathOf("index"))));
                return FindMovedFiles(changes, newFiles, temp);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return ReadDiff(Git(DiffToBase));
        }
    }

    /// <summary>
    /// If somebody moves a file without telling Git, it says that the file was deleted. For such files, it looks once more,
    /// and this time it also sees the new ones. Only those with the same ending: the others can be large, or have a filter
    /// that stores them somewhere, such as that of Git LFS.
    /// </summary>
    private List<Change> FindMovedFiles(List<Change> changes, List<string> newFiles, TempFolder temp)
    {
        // If Git still has the old name of a renamed file, nobody told it. It took another new file that is similar for the new one.
        var inGit = ListFiles("--cached").ToHashSet();
        var lost = changes.Where(change => change.Status == 'D' || change.Status == 'R' && inGit.Contains(change.File))
            .Select(change => change.File).ToHashSet();
        var patterns = lost.Select(file => Path.GetExtension(file)).Intersect(newFiles.Select(file => Path.GetExtension(file)))
            .Where(ending => ending.Length > 1 && ending[1..].All(char.IsLetterOrDigit)).Select(ending => "*" + ending).ToList();
        if (patterns.Count == 0) return changes;

        // This writes an object without any content, which must not get into the repository, either. Git looks for it later on, in a
        // partial clone also in the remote one. Some files cannot be added, such as those in a folder that a sparse checkout leaves out.
        var index = ("GIT_INDEX_FILE", temp.PathOf("index"));
        ProcessRunner.Run([.. CompleteIndex, "add", "--intent-to-add", "--ignore-errors", "--", .. patterns, ":(exclude,glob)**/.*/**"], _repoPath,
            index, ("GIT_OBJECT_DIRECTORY", temp.PathOf("")), ("GIT_ALTERNATE_OBJECT_DIRECTORIES", GitPath("objects")));
        var (code, diff, _) = ProcessRunner.Run([.. CompleteIndex, .. DiffToBase], _repoPath, index, ("GIT_ALTERNATE_OBJECT_DIRECTORIES", temp.PathOf("")));
        if (code != 0) return changes;

        // What Git knew before stays as it is. A copy of the old file can be more similar than the new one.
        var known = changes.Where(change => change.Status == 'R' && !lost.Contains(change.File)).ToList();
        var (from, to) = (known.Select(change => change.File).ToHashSet(), known.Select(change => change.Now).ToHashSet());
        var found = ReadDiff(diff).FindAll(change => !from.Contains(change.File) && !to.Contains(change.Now));
        return [.. known, .. found, .. lost.Except(found.Select(change => change.File)).Select(file => new Change('D', file, file))];
    }

    /// <summary>Nobody needs the numbers of lines, but for them, Git gets the contents all at once if it has to fetch them first.</summary>
    private string[] DiffToBase => ["diff", "-z", "--find-renames", "--raw", "--numstat", "--ignore-submodules=dirty", Base, "--"];

    /// <summary>
    /// What happened to a file, as a letter: it was added, deleted, modified or renamed, or it became a link (type).
    /// Then the name it had before, and the current one.
    /// </summary>
    private readonly record struct Change(char Status, string File, string Now);

    private static List<Change> ReadDiff(string diff)
    {
        var changes = new List<Change>();
        using var fields = diff.Split('\0').AsEnumerable().GetEnumerator();
        while (fields.MoveNext() && fields.Current.StartsWith(':')) // the numbers of lines come last
        {
            var status = fields.Current[fields.Current.LastIndexOf(' ') + 1];
            fields.MoveNext();
            var file = fields.Current;
            if (status == 'R') fields.MoveNext(); // only then, there are two names
            changes.Add(new(status, file, fields.Current));
        }
        return changes;
    }

    /// <summary>With a slash at the end, another repository in this one is meant.</summary>
    private List<string> ListFiles(params string[] options) =>
        Git(["ls-files", "-z", .. options]).Split('\0', StringSplitOptions.RemoveEmptyEntries).Select(file => file.TrimEnd('/')).ToList();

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
