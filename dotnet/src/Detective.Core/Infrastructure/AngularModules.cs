using System.Text.Json;

namespace Detective.Core.Infrastructure;

/// <summary>
/// Finds the modules of Angular code. A project of the workspace is one module, like a <c>.csproj</c>.
/// As most applications are a single project, the folders in <c>src/app</c> are modules of their own.
/// </summary>
internal static class AngularModules
{
    // These only group others. For the rest, the folder itself says what belongs together.
    private static readonly HashSet<string> Groups = new(StringComparer.OrdinalIgnoreCase)
    {
        "feature", "features", "page", "pages", "module", "modules", "domain", "domains", "view", "views", "area", "areas",
    };

    /// <summary>Empty when the repository has no Angular code.</summary>
    public static List<string> Find(string repoPath)
    {
        var files = SourceFiles.Find(repoPath, ".ts", ".json").ToLookup(file => Path.GetFileName(file) switch
        {
            "package.json" or "project.json" or "angular.json" => Path.GetFileName(file),
            var name => Path.GetExtension(name),
        });

        var packages = files["package.json"].Where(file => DependsOnAngular(Read(file))).Select(PathUtils.Dirname).ToList();
        var projects = files["angular.json"].SelectMany(ProjectsOf)
            // Nx has one file per project. Early versions of .NET Core used the same name.
            .Concat(files["project.json"].Where(file => packages.Exists(package => IsIn(package, file))).Select(file => NewProject(PathUtils.Dirname(file))))
            .ToList();
        projects.AddRange(packages.Where(package => !projects.Exists(project => IsIn(package, project.Root))).Select(package => NewProject(package)));

        var sources = files[".ts"].Where(file => !PathUtils.IsDeclaration(file))
            .Select(file => PathUtils.Dirname(file) + "/").ToHashSet(StringComparer.Ordinal);
        return projects
            .SelectMany(project => FoldersIn(project.Source + "/app").SelectMany(Ungroup).Append(project.Root))
            .Where(module => sources.Any(folder => IsIn(module, folder)))
            .Distinct(StringComparer.Ordinal)
            .ToList();

        JsonElement? Read(string file) => JsonFile.Read(Path.Combine(repoPath, file));

        IEnumerable<(string Root, string Source)> ProjectsOf(string workspace) =>
            Read(workspace).Get("projects").Properties().Select(project => (JsonElement?)project.Value)
                .Where(project => project.Text("root") != null)
                .Select(project => NewProject(PathUtils.Dirname(workspace) + "/" + project.Text("root"),
                    project.Text("sourceRoot") is { } source ? PathUtils.Dirname(workspace) + "/" + source : null));

        List<string> Ungroup(string folder) =>
            Groups.Contains(Path.GetFileName(folder)) && FoldersIn(folder) is { Count: > 0 } grouped ? grouped : new List<string> { folder };

        List<string> FoldersIn(string parent)
        {
            var prefix = PathUtils.NormalizeFolder(parent);
            return sources.Where(folder => folder.StartsWith(prefix, StringComparison.Ordinal) && folder.Length > prefix.Length)
                .Select(folder => folder[..folder.IndexOf('/', prefix.Length)]).Distinct().ToList();
        }
    }

    private static (string Root, string Source) NewProject(string root, string? source = null) =>
        (PathUtils.Normalize(root) is { Length: > 0 } folder ? folder : ".", source ?? root + "/src");

    private static bool DependsOnAngular(JsonElement? package) => new[] { "dependencies", "devDependencies", "peerDependencies" }
        .Any(kind => package.Get(kind).Get("@angular/core") != null);

    private static bool IsIn(string folder, string path) => path.StartsWith(PathUtils.NormalizeFolder(folder), StringComparison.Ordinal);
}
