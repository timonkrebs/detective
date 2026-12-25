using Detective.Core.Model;

namespace Detective.Core.Analysis;

/// <summary>Turns the analyzed files into a folder tree. Port of <c>folders.ts</c>.</summary>
public static class FolderTree
{
    /// <param name="modules">These are always in the tree: nobody could switch off one that is missing there.</param>
    public static List<Folder> Build(IEnumerable<string> files, params IReadOnlyCollection<string> modules)
    {
        var paths = files.Select(file => file.Split('/')).ToList();
        var folders = Children(paths, depth: 0);
        if (modules.Contains(".") || paths.Exists(parts => parts.Length == 1))
            folders.Insert(0, new Folder { Name = ".", Path = "." });
        // Start where the tree branches: a chain of single folders offers no choice.
        while (folders is [{ Folders: [_] children } folder] && !modules.Contains(folder.Path)) folders = children;
        return folders;
    }

    private static List<Folder> Children(IEnumerable<string[]> files, int depth) => files
        .Where(parts => parts.Length > depth + 1) // the last part is the file name
        .GroupBy(parts => parts[depth])
        .OrderBy(group => group.Key, StringComparer.Ordinal)
        .Select(group => new Folder
        {
            Name = group.Key,
            Path = string.Join('/', group.First().Take(depth + 1)),
            Folders = Children(group, depth + 1),
        })
        .ToList();
}
