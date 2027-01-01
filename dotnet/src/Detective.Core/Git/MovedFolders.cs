using Detective.Core.Infrastructure;

namespace Detective.Core.Git;

/// <summary>
/// Git recognizes a renamed file by its content. The single line of an <c>index.ts</c> is not enough for that when it
/// changes as well, but the file moves along with others in its folder. And if the one of another folder has the same
/// content, Git takes either of them.
/// </summary>
internal sealed class MovedFolders
{
    private readonly HashSet<string> _newFiles;
    private readonly Dictionary<string, string> _files;
    private readonly Dictionary<string, char> _status;
    private readonly Func<string, string, bool> _haveSameContent;

    private readonly List<DiffEntry> _lost;
    private readonly HashSet<string> _renamed;
    private readonly ILookup<string, string> _byName;
    private readonly ILookup<string, string> _byContent;
    private readonly HashSet<string> _common;
    private readonly HashSet<string> _copies;
    private Dictionary<string, List<string>> _places;

    /// <param name="changes">What Git says.</param>
    /// <param name="newFiles">Those that Git does not know yet.</param>
    /// <param name="files">The current name of each changed file, which this class corrects.</param>
    /// <param name="status">What happened to each of them, see <see cref="DiffEntry"/>.</param>
    /// <param name="common">Contents that several files had before, such as a license.</param>
    public MovedFolders(
        List<DiffEntry> changes, HashSet<string> newFiles, Dictionary<string, string> files, Dictionary<string, char> status,
        HashSet<string> common, Func<string, string, bool> haveSameContent)
    {
        (_newFiles, _files, _status, _common, _haveSameContent) = (newFiles, files, status, common, haveSameContent);
        _lost = changes.Where(change => change.Status is 'D' or 'R').ToList();
        _renamed = _lost.Where(old => old.Status == 'R').Select(old => old.Now).ToHashSet();
        _byName = files.Values.ToLookup(name => Path.GetFileName(name));
        _byContent = changes.Where(change => change.Status is 'A' or 'R').ToLookup(change => change.NewContent, change => change.Now);
        _copies = changes.Where(change => change.Status == 'C').Select(change => change.Now).ToHashSet();
        _places = PlacesOf(_lost);
    }

    /// <summary>
    /// Most files of a folder can be in one place now, and some in another. This place comes first, and if two places have
    /// as many of them, the one where they are more similar to the old ones. Common ones do not count.
    /// </summary>
    private Dictionary<string, List<string>> PlacesOf(IEnumerable<DiffEntry> files) => files
        .SelectMany(old => FoldersOf(old).Select(folder => (folder.From, folder.To, Similarity: IsCommon(old) ? 0 : old.Similarity)))
        .GroupBy(folder => folder.From)
        .ToDictionary(folders => folders.Key, folders => folders.GroupBy(folder => folder.To)
            .OrderByDescending(to => to.Count(folder => folder.Similarity > 0)).ThenByDescending(to => to.Sum(folder => folder.Similarity))
            .Select(to => to.Key).ToList());

    public void Follow()
    {
        ReplaceCopies();
        var holders = _lost.ToLookup(old => _files[old.File]);
        foreach (var old in _lost)
            if (NamesOf(old, _places).TakeWhile(name => name != _files[old.File]).FirstOrDefault(name => IsBetter(name, old, holders[name])) is { } now)
                Take(now, old);
    }

    /// <summary>
    /// Somebody moved these files without Git, or kept a copy of them. It is a copy if their folder went somewhere else for
    /// sure, and either all of them can be there, or one is in both places.
    /// </summary>
    private void ReplaceCopies()
    {
        var inGit = _lost.Where(old => old.Status == 'R' && !_newFiles.Contains(old.Now) && IsSure(old)).ToList();
        var places = PlacesOf(inGit);
        var copies = new HashSet<(string From, string To)>();
        foreach (var files in _lost.Where(old => _newFiles.Contains(old.Now)).GroupBy(OutermostFolder))
        {
            var known = files.Where(old => old.Similarity == 100)
                .Select(old => (Old: old, Name: NamesOf(old, places).FirstOrDefault(IsFree)))
                .Where(file => file.Name != null).ToList();
            if (known.Count < files.Count() && !inGit.Any(old => HasCopy(files.Key.From, files.Key.To, old))) continue;

            foreach (var (old, name) in known) Take(name!, old);
            copies.Add(files.Key);
        }
        if (copies.Count > 0) _places = PlacesOf(_lost.Where(old => !copies.Contains(OutermostFolder(old))));
    }

    private bool HasCopy(string from, string to, DiffEntry old)
    {
        if (from != "." && !old.File.StartsWith(from + "/", StringComparison.Ordinal)) return false;
        var copy = NameIn(to, NameOutside(from, old.File));
        return _copies.Contains(copy) || _newFiles.Contains(copy) && _haveSameContent(copy, old.Now);
    }

    /// <summary>Git cannot tell which file went where if several ones had the same content, or if several ones have it now.</summary>
    private bool IsCommon(DiffEntry old) => _common.Contains(old.OldContent) || _byContent[old.OldContent].Count() > 1;

    /// <summary>Short files are similar if they have the same license, whatever else is in them.</summary>
    private bool IsSure(DiffEntry old) => old.Similarity >= 60 && !_common.Contains(old.OldContent);

    /// <summary>Whether a file rather has this name now than the one that Git found.</summary>
    /// <param name="holders">The old files that became the one with this name, as far as Git knows.</param>
    private bool IsBetter(string name, DiffEntry old, IEnumerable<DiffEntry> holders)
    {
        if (!IsFree(name) && !_renamed.Contains(name)) return false; // another file that stayed the same, or none
        if (old.Status == 'D' || !IsSure(old) && IsFree(name)) return true;
        if (holders.Any(other => IsInPlace(other, name))) return false;
        return holders.Any(other => other.OldContent == old.OldContent) || _haveSameContent(name, _files[old.File]); // Git took either of them
    }

    /// <summary>A new file, or one of the same name that was there before and has changed.</summary>
    private bool IsFree(string name) => _status.GetValueOrDefault(name) is 'A' or 'M';

    private bool IsInPlace(DiffEntry old, string name) =>
        _places.TryGetValue(PathUtils.Dirname(old.File), out var places) && NameIn(places[0], Path.GetFileName(old.File)) == name;

    private void Take(string name, DiffEntry old)
    {
        var found = _files[old.File];
        if (_status.GetValueOrDefault(name) == 'A') _files.Remove(name); // it is the old one and not a new one
        _files[old.File] = name;
        if (old.Status == 'R' && !_files.ContainsValue(found)) (_files[found], _status[found]) = (found, 'A');
    }

    /// <summary>A file at each place of the folders around it. Those where most files of a folder are come first.</summary>
    private List<string> NamesOf(DiffEntry old, Dictionary<string, List<string>> folders)
    {
        if (_byName[Path.GetFileName(old.File)].All(name => name == _files[old.File])) return []; // no other file has its name

        var names = new List<(int Place, string Name)>();
        for (var from = old.File; from != ".";)
        {
            from = PathUtils.Dirname(from);
            if (folders.TryGetValue(from, out var places)) names.AddRange(places.Select((to, place) => (place, NameIn(to, NameOutside(from, old.File)))));
        }
        return names.OrderBy(name => name.Place).Select(name => name.Name).ToList();
    }

    private static string NameIn(string folder, string file) => folder == "." ? file : folder + "/" + file;
    private static string NameOutside(string folder, string file) => folder == "." ? file : file[(folder.Length + 1)..];

    /// <summary>
    /// For <c>libs/orders/src/order.ts</c> that is now <c>libs/sales/src/sale.ts</c>, the folders <c>libs/orders/src</c> and
    /// <c>libs/orders</c> have moved.
    /// </summary>
    private static IEnumerable<(string From, string To)> FoldersOf(DiffEntry old)
    {
        var (from, to) = (PathUtils.Dirname(old.File), PathUtils.Dirname(old.Now));
        while (from != to)
        {
            yield return (from, to);
            if (Path.GetFileName(from) != Path.GetFileName(to)) break;
            (from, to) = (PathUtils.Dirname(from), PathUtils.Dirname(to));
        }
    }

    private static (string From, string To) OutermostFolder(DiffEntry old) =>
        FoldersOf(old).LastOrDefault((PathUtils.Dirname(old.File), PathUtils.Dirname(old.Now)));
}
