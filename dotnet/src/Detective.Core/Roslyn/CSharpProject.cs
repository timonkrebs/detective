using System.Text;
using System.Xml;
using System.Xml.Linq;
using Detective.Core.Infrastructure;

namespace Detective.Core.Roslyn;

/// <summary>
/// What the dependency analysis needs to know about a project folder: which other
/// projects its code can see, which files it compiles from elsewhere and which
/// namespaces it imports globally.
///
/// <para>Project files are read as plain XML, so neither an SDK nor a restore is
/// needed. MSBuild conditions are not evaluated; conditional items all count.</para>
/// </summary>
internal sealed class CSharpProject
{
    // The namespaces <ImplicitUsings> adds for the default SDK.
    private const string ImplicitUsings =
        """
        global using System;
        global using System.Collections.Generic;
        global using System.IO;
        global using System.Linq;
        global using System.Net.Http;
        global using System.Threading;
        global using System.Threading.Tasks;

        """;

    private readonly StringBuilder _globalUsings = new();
    private readonly List<string> _linkedFiles = new();

    private CSharpProject(string folder) => Folder = folder;

    /// <summary>Repo-relative folder; empty for a project in the repository root.</summary>
    public string Folder { get; }

    /// <summary>Folders of the projects this one references directly.</summary>
    public HashSet<string> References { get; } = new(StringComparer.Ordinal);

    /// <summary>Source text with the <c>global using</c> directives the SDK would generate.</summary>
    public string GlobalUsings => _globalUsings.ToString();

    /// <summary>The files outside the project folder that it compiles via <c>&lt;Compile Include&gt;</c>.</summary>
    public IEnumerable<string> LinkedFiles(IEnumerable<string> files) =>
        _linkedFiles.Count == 0 ? Array.Empty<string>() : files.Where(new GlobMatcher(_linkedFiles).IsMatch);

    /// <summary>A stand-in for files no project compiles, e.g. in a repo without project files.</summary>
    public static CSharpProject ForLooseFiles(IEnumerable<CSharpProject> projects)
    {
        var project = new CSharpProject(string.Empty);
        project.References.UnionWith(projects.Select(p => p.Folder));
        project._globalUsings.Append(ImplicitUsings);
        return project;
    }

    /// <summary>Reads every <c>.csproj</c>; several projects in one folder are merged.</summary>
    public static List<CSharpProject> ReadAll(string repoPath)
    {
        var paths = SourceFiles.Find(repoPath, ".csproj");
        var projects = new SortedDictionary<string, CSharpProject>(StringComparer.Ordinal);
        foreach (var path in paths)
        {
            var folder = FolderOf(path);
            if (!projects.TryGetValue(folder, out var project))
                projects[folder] = project = new CSharpProject(folder);
            project.Read(repoPath, path, paths);
        }
        return projects.Values.ToList();
    }

    private void Read(string repoPath, string path, List<string> allProjects)
    {
        var implicitUsings = false;

        // From the outermost Directory.Build.props down to the project: later files win.
        foreach (var (file, xml) in FilesToEvaluate(repoPath, path))
        {
            foreach (var element in xml.Descendants())
            {
                var include = element.Attribute("Include")?.Value ?? string.Empty;
                switch (element.Name.LocalName)
                {
                    case "ImplicitUsings":
                        implicitUsings = element.Value.Trim().ToLowerInvariant() is "enable" or "true";
                        break;

                    case "Using" when include.Length > 0:
                        AddGlobalUsing(element, include);
                        break;

                    // Without the output assembly the reference only orders the build.
                    case "ProjectReference" when !IsFalse(element, "ReferenceOutputAssembly"):
                        foreach (var item in Items(include, file))
                            References.UnionWith(Resolve(item, allProjects).Select(FolderOf).Where(f => f != Folder));
                        break;

                    case "Compile":
                        _linkedFiles.AddRange(Items(include, file)
                            .Where(i => !i.Contains("$(") && !IsBelow(Folder, i)));
                        break;
                }
            }
        }

        if (implicitUsings) _globalUsings.Append(ImplicitUsings);
    }

    private static IEnumerable<(string File, XDocument Xml)> FilesToEvaluate(string repoPath, string project)
    {
        var files = new List<string>();
        for (var folder = FolderOf(project); ; folder = FolderOf(folder))
        {
            files.Add(Combine(folder, "Directory.Build.props"));
            files.Add(Combine(folder, "Directory.Build.targets"));
            if (folder.Length == 0) break;
        }
        files.Reverse();
        files.Add(project);

        foreach (var file in files.Where(file => File.Exists(Path.Combine(repoPath, file))))
        {
            XDocument xml;
            try { xml = XDocument.Load(Path.Combine(repoPath, file)); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or XmlException) { continue; }
            yield return (file, xml);
        }
    }

    private void AddGlobalUsing(XElement element, string include)
    {
        var alias = element.Attribute("Alias")?.Value;
        foreach (var name in include.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            _globalUsings.AppendLine(
                IsTrue(element, "Static") ? $"global using static {name};"
                : string.IsNullOrEmpty(alias) ? $"global using {name};"
                : $"global using {alias} = {name};");
    }

    /// <summary>The paths of an <c>Include</c> list, relative to the repository root.</summary>
    private IEnumerable<string> Items(string include, string file)
    {
        foreach (var raw in include.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            // Relative paths start at the project, even in an imported file.
            var item = PathUtils.ToPosix(raw)
                .Replace("$(MSBuildThisFileDirectory)", "/" + Combine(FolderOf(file), string.Empty))
                .Replace("$(MSBuildProjectDirectory)", "/" + Folder);
            yield return Normalize(item.StartsWith('/') ? item : Combine(Folder, item));
        }
    }

    private static IEnumerable<string> Resolve(string item, List<string> allProjects)
    {
        if (item.Contains('*'))
        {
            var glob = new GlobMatcher(new[] { item });
            return allProjects.Where(glob.IsMatch);
        }

        // A path built from a property such as $(SolutionDir): the file name still identifies the project.
        if (item.Contains("$("))
        {
            var name = "/" + item[(item.LastIndexOf('/') + 1)..];
            var candidates = allProjects.Where(p => ("/" + p).EndsWith(name, StringComparison.OrdinalIgnoreCase)).ToList();
            return candidates.Count == 1 ? candidates : Array.Empty<string>();
        }

        return allProjects.Where(p => p.Equals(item, StringComparison.OrdinalIgnoreCase));
    }

    private static bool IsTrue(XElement element, string name) => HasValue(element, name, "true");
    private static bool IsFalse(XElement element, string name) => HasValue(element, name, "false");

    /// <summary>Item metadata can be written as an attribute or as a child element.</summary>
    private static bool HasValue(XElement element, string name, string value) =>
        (element.Attribute(name)?.Value ?? element.Elements().FirstOrDefault(e => e.Name.LocalName == name)?.Value)
        ?.Trim().Equals(value, StringComparison.OrdinalIgnoreCase) == true;

    /// <summary>True when the folder contains the path; the repository root contains everything.</summary>
    public static bool IsBelow(string folder, string path) =>
        folder.Length == 0 || path.StartsWith(folder + "/", StringComparison.Ordinal);

    private static string FolderOf(string path) => path[..Math.Max(path.LastIndexOf('/'), 0)];

    private static string Combine(string folder, string path) => folder.Length == 0 ? path : folder + "/" + path;

    /// <summary>Resolves <c>.</c> and <c>..</c>; a path that leaves the repository keeps its leading <c>..</c>.</summary>
    private static string Normalize(string path)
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
}
