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
    private static readonly EnumerationOptions Options = new()
    {
        RecurseSubdirectories = true,
        IgnoreInaccessible = true,
        AttributesToSkip = FileAttributes.ReparsePoint, // links could form cycles
    };

    // What the analyses of the dependencies read: code, projects with their imports, tsconfig.json and templates.
    private static readonly string[] Code =
        { ".cs", ".csproj", ".props", ".targets", ".projitems", ".proj", ".ts", ".json", ".html", ".htm", ".svg" };

    /// <summary>Repo-relative, forward-slash paths of all files with one of these extensions, sorted.</summary>
    public static List<string> Find(string repoPath, params string[] extensions) =>
        Walk(repoPath, extensions, (ref FileSystemEntry e) => e.ToFullPath())
            .Select(full => Path.GetRelativePath(repoPath, full).Replace(Path.DirectorySeparatorChar, '/')) // on Linux, a name can hold a '\'
            .Order(StringComparer.Ordinal)
            .ToList();

    /// <summary>Becomes another number when a file changes that the dependencies are read from. Takes milliseconds.</summary>
    public static int Stamp(string repoPath) =>
        Walk(repoPath, Code, (ref FileSystemEntry e) => (e.ToFullPath(), e.Length, e.LastWriteTimeUtc))
            .Aggregate(0, (stamp, file) => stamp ^ file.GetHashCode()); // they come in any order

    private static FileSystemEnumerable<T> Walk<T>(string repoPath, string[] extensions, FileSystemEnumerable<T>.FindTransform read) =>
        new(repoPath, read, Options)
        {
            ShouldIncludePredicate = (ref FileSystemEntry e) =>
                !e.IsDirectory && extensions.Contains(Path.GetExtension(e.FileName).ToString(), StringComparer.OrdinalIgnoreCase),
            ShouldRecursePredicate = (ref FileSystemEntry e) => !IsIgnored(e.FileName),
        };

    public static bool IsLink(string path) => new FileInfo(path).LinkTarget != null;

    /// <summary>Whether a file is really there. What a link leads to can be outside of the repository, or no file at all.</summary>
    public static bool Exists(string repoPath, string file)
    {
        for (var end = file.IndexOf('/'); end >= 0; end = file.IndexOf('/', end + 1))
            if (IsLink(Path.Combine(repoPath, file[..end]))) return false;
        var path = Path.Combine(repoPath, file);
        return File.Exists(path) && !IsLink(path);
    }

    /// <summary>The content of a file, or null if it is not there or nobody may read it.</summary>
    public static string? TryRead(string repoPath, string file)
    {
        try { return Exists(repoPath, file) ? File.ReadAllText(Path.Combine(repoPath, file)) : null; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>True for folders that never hold source code of the repository itself.</summary>
    public static bool IsIgnored(ReadOnlySpan<char> folderName) =>
        folderName.StartsWith(".") || folderName is "bin" or "obj" or "node_modules";
}
