namespace Detective.Core.Infrastructure;

public static class PathUtils
{
    /// <summary>
    /// The folder as the prefix of all paths in it. The slash at the end keeps matches from bleeding
    /// into <c>src/Lib.Tests</c>. Empty for the root (<c>.</c>); <c>./Lib</c> is the same as <c>Lib</c>.
    /// </summary>
    public static string NormalizeFolder(string folder) =>
        string.Concat(folder.Split('/').Where(part => part is not ("" or ".")).Select(part => part + "/"));

    /// <summary>Strips a single trailing slash for display.</summary>
    public static string ToDisplayFolder(string folder) =>
        !string.IsNullOrEmpty(folder) && folder.EndsWith('/')
            ? folder[..^1]
            : folder;

    public static int ToPercent(double factor) => (int)Math.Round(factor * 100);

    /// <summary>Always-forward-slash path normalization, matching git log output.</summary>
    public static string ToPosix(string path) => path.Replace('\\', '/');

    /// <summary>
    /// A path as Git names it, relative to the root of the repository. What is outside of it keeps its leading <c>..</c>,
    /// or its drive on Windows.
    /// </summary>
    /// <param name="path">Relative to the root as well, or absolute.</param>
    public static string ToRepoPath(string repoPath, string path) =>
        ToPosix(Path.TrimEndingDirectorySeparator(Path.GetRelativePath(repoPath, Path.GetFullPath(ToPosix(path), repoPath))));

    /// <summary>Resolves <c>.</c> and <c>..</c>; a path that leaves the repository keeps its leading <c>..</c>.</summary>
    public static string Normalize(string path)
    {
        var parts = new List<string>();
        foreach (var part in path.Split('/'))
        {
            if (part is "" or ".") continue;
            if (part == ".." && parts.Count > 0 && parts[^1] != "..") parts.RemoveAt(parts.Count - 1);
            else parts.Add(part);
        }
        return string.Join("/", parts);
    }

    /// <summary>A <c>.d.ts</c> only describes code, often that of a compiled library.</summary>
    public static bool IsDeclaration(string path) => path.EndsWith(".d.ts", StringComparison.Ordinal);

    /// <summary>Parent folder of a posix path; "." when there is none (matches Node path.dirname).</summary>
    public static string Dirname(string path)
    {
        var idx = path.LastIndexOf('/');
        return idx <= 0 ? (idx == 0 ? "/" : ".") : path[..idx];
    }
}
