using Detective.Core.Infrastructure;

namespace Detective.Core.Analysis;

/// <summary>
/// Tells which module a file belongs to: the scope of the closest folder around it.
/// The scope <c>.</c>, the repository root, gets the files no other scope covers.
/// </summary>
public sealed class ModuleMap
{
    private readonly List<(string Folder, int Index)> _closestFirst;

    public ModuleMap(IEnumerable<string> scopes) => _closestFirst = scopes
        .Select((scope, index) => (Folder: PathUtils.NormalizeFolder(scope), Index: index))
        .OrderByDescending(scope => scope.Folder.Length)
        .ToList();

    /// <summary>Position of the file's module in the list of scopes; -1 when it is in none of them.</summary>
    public int IndexOf(string file)
    {
        foreach (var (folder, index) in _closestFirst)
            if (file.StartsWith(folder, StringComparison.Ordinal)) return index;
        return -1;
    }
}
