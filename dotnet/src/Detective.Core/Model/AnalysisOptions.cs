namespace Detective.Core.Model;

/// <summary>
/// Top level options for a run. <see cref="Path"/> is the repository to analyze, or
/// any folder in it (defaults to the current working directory when empty).
/// </summary>
public sealed class AnalysisOptions
{
    public string Path { get; set; } = string.Empty;

    /// <summary>Config file location, relative to the root of the repository.</summary>
    public string ConfigPath { get; set; } = ".detective/dotnet/config.json";

    /// <summary>When set, author names are replaced by a rotating set of demo users.</summary>
    public bool DemoMode { get; set; }

    /// <summary>
    /// When set, the analyses leave no files in the repository, neither a configuration nor the cache of the
    /// git log. What is there already is used.
    /// </summary>
    public bool ReadOnly { get; set; }

    public string ResolvedPath => string.IsNullOrWhiteSpace(Path)
        ? Directory.GetCurrentDirectory()
        : System.IO.Path.GetFullPath(Path);
}
