using System.IO.Enumeration;

namespace Detective.Core.Infrastructure;

/// <summary>
/// Finds files in the working tree of the analyzed repository. Build output,
/// npm packages and dot folders are pruned while walking: they are not the
/// repository's own code, and in a repo that also holds an Angular app
/// <c>node_modules</c> alone outweighs everything else.
/// </summary>
public static class SourceFiles
{
    private static readonly EnumerationOptions Walk = new()
    {
        RecurseSubdirectories = true,
        IgnoreInaccessible = true,
        AttributesToSkip = FileAttributes.ReparsePoint, // links could form cycles
    };

    /// <summary>Repo-relative, forward-slash paths of all files with one of these extensions, sorted.</summary>
    public static List<string> Find(string repoPath, params string[] extensions)
    {
        var files = new FileSystemEnumerable<string>(repoPath, (ref FileSystemEntry e) => e.ToFullPath(), Walk)
        {
            ShouldIncludePredicate = (ref FileSystemEntry e) =>
                !e.IsDirectory && extensions.Contains(Path.GetExtension(e.FileName).ToString(), StringComparer.OrdinalIgnoreCase),
            ShouldRecursePredicate = (ref FileSystemEntry e) => !IsIgnored(e.FileName),
        };
        return files
            .Select(full => PathUtils.ToPosix(Path.GetRelativePath(repoPath, full)))
            .Order(StringComparer.Ordinal)
            .ToList();
    }

    /// <summary>True for folders that never hold source code of the repository itself.</summary>
    public static bool IsIgnored(ReadOnlySpan<char> folderName) =>
        folderName.StartsWith(".") || folderName is "bin" or "obj" or "node_modules";
}
