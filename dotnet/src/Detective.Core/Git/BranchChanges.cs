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
        foreach (var (letter, file, now, _) in FindChanges(newFiles)) (status[file], Files[file]) = (letter, now);
        // Git writes a folder as it has known it from the start, even if it is "app" and not "App" by now. To Linux, these are two.
        foreach (var file in newFiles.Except(Files.Values, OperatingSystem.IsLinux() ? StringComparer.Ordinal : StringComparer.OrdinalIgnoreCase))
            if (Files.TryAdd(file, file)) status[file] = 'A';
        FollowFolders(status, newFiles);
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
        var index = ("GIT_INDEX_FILE", IndexOf(folder));
        var noLargeFiles = ("GIT_LFS_SKIP_SMUDGE", "1");
        ProcessRunner.Git(_repoPath, new[] { "read-tree", Base }, index);
        ProcessRunner.Git(_repoPath, new[] { "checkout-index", "--all", $"--prefix={PathUtils.ToPosix(folder)}/" }, index, noLargeFiles);
    }

    /// <summary>Whoever has read the files of <see cref="ExportBase"/> may have missed those that somebody deleted meanwhile.</summary>
    public void EnsureBaseIsComplete(string folder)
    {
        var index = IndexOf(folder); // without it, Git would not miss any file
        if (!File.Exists(index) || ProcessRunner.Git(_repoPath, ["--work-tree", folder, "ls-files", "--deleted"], ("GIT_INDEX_FILE", index)) != "")
            throw new InvalidOperationException($"Somebody, or a virus scanner, deleted files in {folder} during the check.");
    }

    private static string IndexOf(string folder) => folder + ".index";

    /// <summary>
    /// Git recognizes a renamed file by its content. The single line of an <c>index.ts</c> is not enough
    /// for that when it changes as well, but the file moves along with others in its folder. And if the one
    /// of another folder has the same content, Git takes either of them.
    /// </summary>
    /// <param name="status">What happened to each file, see <see cref="Change"/>.</param>
    /// <param name="newFiles">Those that Git does not know yet.</param>
    private void FollowFolders(Dictionary<string, char> status, HashSet<string> newFiles)
    {
        // Most files of a folder can be in one place now, and some in another.
        var moved = Files.SelectMany(file => MovedFolders(file.Key, file.Value)).GroupBy(folder => folder.From, folder => folder.To)
            .ToDictionary(folders => folders.Key, folders => folders.GroupBy(to => to).OrderByDescending(to => to.Count()).Select(to => to.Key).ToList());
        var renamed = status.Where(file => file.Value == 'R').Select(file => Files[file.Key]).ToHashSet();
        foreach (var (file, letter) in status.Where(file => file.Value is 'D' or 'R').ToList())
        {
            var found = Files[file];
            var now = FoldersAround(file).Where(moved.ContainsKey)
                .SelectMany(from => moved[from].Select((to, place) => (Place: place, Name: PathUtils.Normalize(to + "/" + file[(from == "." ? 0 : from.Length)..]))))
                .OrderBy(to => to.Place).Select(to => to.Name) // first where most files of each folder are
                .TakeWhile(name => name != found).FirstOrDefault(IsBetter);
            if (now == null) continue;
            if (status.GetValueOrDefault(now) == 'A') Files.Remove(now); // it is the old one and not a new one
            Files[file] = now;
            if (letter == 'R' && !Files.ContainsValue(found)) (Files[found], status[found]) = (found, 'A');

            bool IsBetter(string name)
            {
                var hasNoOldName = status.GetValueOrDefault(name) is 'A' or 'M';
                if (!hasNoOldName && !renamed.Contains(name)) return false; // another file that stayed the same, or none
                return letter == 'D' || HaveSameContent(name, found)
                    || hasNoOldName && newFiles.Contains(found) && !newFiles.Contains(name); // somebody kept a copy of the old one
            }
        }
    }

    private bool HaveSameContent(string file, string other)
    {
        try
        {
            var (one, two) = (new FileInfo(Path.Combine(_repoPath, file)), new FileInfo(Path.Combine(_repoPath, other)));
            if (one.LinkTarget is { } target) return target == two.LinkTarget; // and not the files they lead to
            return one.Length == two.Length && File.ReadAllBytes(one.FullName).AsSpan().SequenceEqual(File.ReadAllBytes(two.FullName));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;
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
    private List<Change> FindChanges(HashSet<string> newFiles)
    {
        try
        {
            using var temp = new TempFolder();
            var index = GitPath("index");
            if (File.Exists(index)) File.Copy(index, temp.PathOf("index"));
            var changes = ReadDiff(ProcessRunner.Git(_repoPath, [.. CompleteIndex, .. DiffToBase], ("GIT_INDEX_FILE", temp.PathOf("index"))));
            changes = FindMovedFiles(changes, newFiles, temp);
            temp.EnsureItStillExists(); // without the copy of the index, all files would seem to be deleted
            return changes;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return ReadDiff(Git(DiffToBase));
        }
    }

    /// <summary>
    /// If somebody moves a file without telling Git, it says that the file was deleted, or that it became another new one that
    /// is similar. For such files, it looks once more, and this time it also sees the new ones. Only those with the same
    /// ending: the others can be large, or have a filter that stores them somewhere, such as that of Git LFS.
    /// </summary>
    private List<Change> FindMovedFiles(List<Change> changes, HashSet<string> newFiles, TempFolder temp)
    {
        // Git adds nothing at all if one of the patterns fits no file, and folders such as .github are left out here.
        var endings = newFiles.Where(file => !file.Split('/')[..^1].Any(folder => folder.StartsWith('.'))).Select(file => Path.GetExtension(file));
        var patterns = changes.Where(change => change.Status == 'D' || change.Status == 'R' && change.Similarity < 100)
            .Select(change => Path.GetExtension(change.File)).Intersect(endings)
            .Where(ending => ending.Length > 1 && ending[1..].All(char.IsLetterOrDigit)).Select(ending => "*" + ending).ToList();
        if (patterns.Count == 0) return changes;

        // This writes an object without any content, which must not get into the repository, either. Git looks for it later on, in a
        // partial clone also in the remote one. Some files cannot be added, such as those in a folder that a sparse checkout leaves out.
        var index = ("GIT_INDEX_FILE", temp.PathOf("index"));
        ProcessRunner.Run([.. CompleteIndex, "add", "--intent-to-add", "--ignore-errors", "--", .. patterns, ":(exclude,glob)**/.*/**"], _repoPath,
            index, ("GIT_OBJECT_DIRECTORY", temp.PathOf("")), ("GIT_ALTERNATE_OBJECT_DIRECTORIES", GitPath("objects")));
        var (code, diff, _) = ProcessRunner.Run([.. CompleteIndex, .. DiffToBase], _repoPath, index, ("GIT_ALTERNATE_OBJECT_DIRECTORIES", temp.PathOf("")));
        if (code != 0) return changes;

        // Two files of the last commit are not the same one, no matter how similar they are.
        var committed = Git("ls-tree", "-r", "-z", "--name-only", "HEAD").Split('\0').ToHashSet();
        var known = changes.Where(change => change.Status == 'R' && !(committed.Contains(change.File) && committed.Contains(change.Now)));
        return WithoutCopies(ReadDiff(diff), known.ToDictionary(change => change.File), newFiles);
    }

    /// <summary>
    /// Git now also sees the files that it does not know. Somebody may have kept one of them as a copy of the old or the new
    /// file. Then the old file seems to have become that copy, the new one seems to have been another old file, and so on.
    /// For all of these, the first answer was right.
    /// </summary>
    /// <param name="known">The renamed files of the first answer.</param>
    private static List<Change> WithoutCopies(List<Change> changes, Dictionary<string, Change> known, HashSet<string> newFiles)
    {
        var renamed = changes.Where(change => change.Status == 'R').ToDictionary(change => change.Now);
        foreach (var file in newFiles)
        {
            if (!renamed.TryGetValue(file, out var change) || !known.TryGetValue(change.File, out var before)) continue;
            if (change.Similarity != 100 && change.Similarity != before.Similarity) continue; // not a copy, but where the file went
            do renamed.Remove(change.Now);
            while (known.TryGetValue(change.File, out before) && renamed.TryGetValue(before.Now, out change));
        }

        // This also keeps what Git only found before: if there are too many new files, it looks for those with the same content only.
        var old = renamed.Values.Select(change => change.File).ToHashSet();
        foreach (var change in known.Values)
            if (!old.Contains(change.File) && renamed.TryAdd(change.Now, change)) old.Add(change.File);
        return [.. renamed.Values, .. changes.Select(change => change.Status == 'R' ? new('D', change.File, change.File) : change)
            .Where(change => !old.Contains(change.File) && !renamed.ContainsKey(change.File))];
    }

    /// <summary>
    /// Nobody needs the numbers of lines, but for them, Git gets the contents all at once if it has to fetch them first.
    /// A file that only has a new date is no change, whatever the settings of Git say.
    /// </summary>
    private string[] DiffToBase =>
        ["-c", "diff.autoRefreshIndex=true", "diff", "-z", "--find-renames", "--raw", "--numstat", "--ignore-submodules=dirty", Base, "--"];

    /// <summary>
    /// What happened to a file, as a letter: it was added, deleted, modified or renamed, or it became a link (type).
    /// Then the name it had before, the current one, and for a renamed file how much of it stayed the same, in percent.
    /// </summary>
    private readonly record struct Change(char Status, string File, string Now, int Similarity = 0);

    private static List<Change> ReadDiff(string diff)
    {
        var changes = new List<Change>();
        using var fields = diff.Split('\0').AsEnumerable().GetEnumerator();
        while (fields.MoveNext() && fields.Current.StartsWith(':')) // the numbers of lines come last
        {
            var status = fields.Current[(fields.Current.LastIndexOf(' ') + 1)..]; // such as R087
            fields.MoveNext();
            var file = fields.Current;
            if (status[0] == 'R') fields.MoveNext(); // only then, there are two names
            changes.Add(new(status[0], file, fields.Current, status[0] == 'R' ? int.Parse(status.AsSpan(1)) : 0));
        }
        return changes;
    }

    /// <summary>With a slash at the end, another repository in this one is meant.</summary>
    private HashSet<string> ListFiles(params string[] options) =>
        Git(["ls-files", "-z", .. options]).Split('\0', StringSplitOptions.RemoveEmptyEntries).Select(file => file.TrimEnd('/')).ToHashSet();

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
