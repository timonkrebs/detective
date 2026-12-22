using System.Text;
using System.Xml;
using System.Xml.Linq;
using Detective.Core.Infrastructure;
using Microsoft.CodeAnalysis.CSharp;

namespace Detective.Core.Roslyn;

/// <summary>
/// What the dependency analysis needs to know about a project folder: which other
/// projects its code can see, which files it compiles, with which preprocessor
/// symbols, and which namespaces it imports globally.
///
/// <para>Project files are read as plain XML, so neither an SDK nor a restore is
/// needed. MSBuild conditions are not evaluated: what is added under a condition
/// counts, and what is only removed under one stays.</para>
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

    /// <summary>What a project may target that does not say so, or only with a property. The analysis itself uses the first.</summary>
    private static readonly string[] AnyFramework = { "net10.0", "netstandard2.0", "net48" };

    private readonly StringBuilder _globalUsings = new();
    private readonly HashSet<CSharpProject> _conditionalReferences = new();

    // What each project file compiles: all files in its folder or none, then the last <Compile> item that matches decides.
    private readonly List<(bool AllInFolder, List<(bool Included, GlobMatcher Files)> Items)> _compiled = new();

    private CSharpProject(string folder) => Folder = folder;

    /// <summary>Repo-relative folder; empty for a project in the repository root.</summary>
    public string Folder { get; }

    /// <summary>The projects this one references directly.</summary>
    public HashSet<CSharpProject> References { get; } = new();

    /// <summary>Source text with the <c>global using</c> directives the SDK would generate.</summary>
    public string GlobalUsings => _globalUsings.ToString();

    /// <summary>The preprocessor symbols of each target framework and build configuration, the newest framework first.</summary>
    public List<CSharpParseOptions> ParseOptions { get; private set; } = new();

    /// <summary>
    /// Whether the project compiles the file. Usually it does so with all files in its folder, but
    /// <c>&lt;Compile&gt;</c> items can exclude some of them and link others from elsewhere.
    /// </summary>
    public bool Compiles(string file, bool isInFolder) => _compiled.Exists(project => project.Items.Aggregate(
        isInFolder && project.AllInFolder, (compiled, item) => item.Files.IsMatch(file) ? item.Included : compiled));

    /// <summary>A stand-in for files no project compiles, e.g. in a repo without project files.</summary>
    public static CSharpProject ForLooseFiles(IEnumerable<CSharpProject> projects)
    {
        var project = new CSharpProject(string.Empty);
        project.References.UnionWith(projects);
        project._globalUsings.Append(ImplicitUsings);
        project.AddParseOptions(AnyFramework, new());
        return project;
    }

    /// <summary>Reads every <c>.csproj</c>; several projects in one folder are merged.</summary>
    public static List<CSharpProject> ReadAll(string repoPath)
    {
        var paths = SourceFiles.Find(repoPath, ".csproj");
        var byFolder = paths.Select(FolderOf).Distinct().ToDictionary(folder => folder, folder => new CSharpProject(folder));
        foreach (var path in paths) byFolder[FolderOf(path)].Read(repoPath, path, paths, byFolder);

        // What Directory.Build.targets adds to all test projects, for example, would be circular in the tested ones.
        foreach (var project in byFolder.Values)
            foreach (var reference in project._conditionalReferences)
                if (!reference.Reachable().Contains(project)) project.References.Add(reference);

        return byFolder.Values.ToList();
    }

    /// <summary>All projects whose code this one can see: references are transitive, as in SDK-style projects.</summary>
    public HashSet<CSharpProject> Reachable()
    {
        var reached = new HashSet<CSharpProject>();
        var open = new Queue<CSharpProject>(References);
        while (open.TryDequeue(out var project))
            if (project != this && reached.Add(project))
                foreach (var next in project.References) open.Enqueue(next);
        return reached;
    }

    private void Read(string repoPath, string path, List<string> allPaths, Dictionary<string, CSharpProject> byFolder)
    {
        var usesSdk = false;
        var defaultItems = true;
        var implicitUsings = false;
        var frameworks = new List<string>();
        var constants = new Constants();
        var compileItems = new List<(bool Included, GlobMatcher Files)>();

        // In the order MSBuild reads them: later files win.
        foreach (var (file, xml) in FilesToEvaluate(repoPath, path))
        {
            foreach (var element in xml.Descendants())
            {
                var include = element.Attribute("Include")?.Value ?? string.Empty;
                switch (element.Name.LocalName)
                {
                    case "Project" or "Import" when element.Attribute("Sdk") != null:
                    case "Sdk":
                        usesSdk = true;
                        break;

                    case "EnableDefaultItems" or "EnableDefaultCompileItems" when !IsConditional(element):
                        defaultItems = element.Value.Trim().ToLowerInvariant() != "false";
                        break;

                    case "ImplicitUsings":
                        implicitUsings = element.Value.Trim().ToLowerInvariant() is "enable" or "true";
                        break;

                    case "Using" when include.Length > 0:
                        AddGlobalUsing(element, include);
                        break;

                    // Without the output assembly the reference only orders the build.
                    case "ProjectReference" when !IsFalse(element, "ReferenceOutputAssembly"):
                        (IsConditional(element) ? _conditionalReferences : References).UnionWith(Items(include, file)
                            .SelectMany(item => Resolve(item, allPaths))
                            .Select(reference => byFolder[FolderOf(reference)])
                            .Where(reference => reference != this));
                        break;

                    case "Compile":
                        AddCompileItems(compileItems, element, file);
                        break;

                    // The last one belongs to old project files: their frameworks define no symbols.
                    case "TargetFramework" or "TargetFrameworks" or "TargetFrameworkVersion" when element.Value.Length > 0:
                        if (!IsConditional(element)) frameworks.Clear();
                        frameworks.AddRange(Split(element.Value).Where(f => !f.StartsWith("$(TargetFramework")));
                        break;

                    case "DefineConstants":
                        constants.Add(element);
                        break;
                }
            }
        }

        if (implicitUsings) _globalUsings.Append(ImplicitUsings);
        // Without an SDK a project lists all its files. If it has no such list, that is somewhere we do not look.
        _compiled.Add((defaultItems && (usesSdk || !compileItems.Exists(item => item.Included)), compileItems));
        AddParseOptions(frameworks, constants);
    }

    private void AddParseOptions(IEnumerable<string> frameworks, Constants constants)
    {
        var newest = FrameworkSymbols.Of(AnyFramework[0]).ToList();
        ParseOptions = frameworks
            .DefaultIfEmpty("$(TargetFramework)")
            .SelectMany(framework => framework.Contains("$(") ? AnyFramework : new[] { framework })
            .SelectMany(_ => constants.Alternatives(), (framework, symbols) => new CSharpParseOptions(
                LanguageVersion.Preview, preprocessorSymbols: FrameworkSymbols.Of(framework).Concat(symbols).Distinct().Order()))
            .Concat(ParseOptions)
            .Distinct()
            .OrderByDescending(options => options.PreprocessorSymbolNames.Intersect(newest).Count())
            .ToList();
    }

    /// <summary>The values <c>DefineConstants</c> can have, e.g. one for each build configuration.</summary>
    private sealed class Constants
    {
        private readonly List<HashSet<string>> _values = new() { new() };
        private readonly HashSet<string> _optional = new() { "DEBUG", "TRACE" };

        public void Add(XElement element)
        {
            var constants = Split(element.Value, ';', ',', ' ').Where(SyntaxFacts.IsValidIdentifier).ToHashSet();
            var isConditional = IsConditional(element);
            if (element.Value.Contains("$(DefineConstants)"))
            {
                if (isConditional) _optional.UnionWith(constants);
                else _values.ForEach(value => value.UnionWith(constants));
                return;
            }
            if (!isConditional) _values.Clear();
            _values.Add(constants);
        }

        /// <summary>Not every combination, which would be too many: each value with all optional constants and with none.</summary>
        public IEnumerable<IEnumerable<string>> Alternatives() =>
            _values.SelectMany(value => new[] { value.Concat(_optional), value });
    }

    private void AddCompileItems(List<(bool Included, GlobMatcher Files)> items, XElement element, string file)
    {
        var included = Known("Include");
        if (included.Count > 0) Add(true, included.Concat(Known("Exclude").Select(item => "!" + item)));

        // Directory.Build.props comes before the files in the folder are added: it cannot remove them.
        var removed = IsConditional(element) || file.EndsWith(".props") ? new() : Known("Remove");
        if (removed.Count > 0) Add(false, removed);

        void Add(bool included, IEnumerable<string> patterns) => items.Add((included, new GlobMatcher(patterns, ignoreCase: true)));

        List<string> Known(string attribute) => Items(element.Attribute(attribute)?.Value ?? string.Empty, file)
            .Where(item => !item.Contains("$(")).ToList();
    }

    private static IEnumerable<(string File, XDocument Xml)> FilesToEvaluate(string repoPath, string project)
    {
        // From the repository root down to the project.
        var folders = new List<string> { FolderOf(project) };
        while (folders[0].Length > 0) folders.Insert(0, FolderOf(folders[0]));

        var files = folders.Select(folder => Combine(folder, "Directory.Build.props"))
            .Append(project)
            .Concat(folders.Select(folder => Combine(folder, "Directory.Build.targets")));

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
        foreach (var name in Split(include))
            _globalUsings.AppendLine(
                IsTrue(element, "Static") ? $"global using static {name};"
                : string.IsNullOrEmpty(alias) ? $"global using {name};"
                : $"global using {alias} = {name};");
    }

    /// <summary>The paths of an <c>Include</c> list, relative to the repository root.</summary>
    private IEnumerable<string> Items(string include, string file)
    {
        foreach (var raw in Split(include))
        {
            // Relative paths start at the project, even in an imported file.
            var item = PathUtils.ToPosix(raw)
                .Replace("$(MSBuildThisFileDirectory)", "/" + Combine(FolderOf(file), string.Empty))
                .Replace("$(MSBuildProjectDirectory)", "/" + Folder);
            yield return Normalize(item.StartsWith('/') ? item : Combine(Folder, item));
        }
    }

    private static IEnumerable<string> Resolve(string item, List<string> allPaths)
    {
        if (item.Contains('*'))
        {
            var glob = new GlobMatcher(new[] { item });
            return allPaths.Where(glob.IsMatch);
        }

        // A path built from a property such as $(SolutionDir): the file name still identifies the project.
        if (item.Contains("$("))
        {
            var name = "/" + item[(item.LastIndexOf('/') + 1)..];
            var candidates = allPaths.Where(p => ("/" + p).EndsWith(name, StringComparison.OrdinalIgnoreCase)).ToList();
            return candidates.Count == 1 ? candidates : Array.Empty<string>();
        }

        return allPaths.Where(p => p.Equals(item, StringComparison.OrdinalIgnoreCase));
    }

    private static string[] Split(string list, params char[] separators) => list.Split(
        separators.Length > 0 ? separators : new[] { ';' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    /// <summary>True when MSBuild only applies the element in some builds.</summary>
    private static bool IsConditional(XElement element) => element.AncestorsAndSelf()
        .Any(e => e.Attribute("Condition") != null || e.Name.LocalName is "Otherwise" or "Target");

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
