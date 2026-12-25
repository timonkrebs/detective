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

    /// <param name="Root">The folder of the project.</param>
    /// <param name="App">The one whose folders are modules of their own.</param>
    /// <param name="Workspace">The one with the configuration of the workspace.</param>
    private sealed record Project(string Root, string App, string Workspace);

    /// <summary>Empty when the repository has no Angular code.</summary>
    /// <param name="isAnalyzed">Tells which files count. A module has at least one of them that is in no other module.</param>
    public static List<string> Find(string repoPath, Func<string, bool> isAnalyzed)
    {
        var files = SourceFiles.Find(repoPath, ".ts", ".json").ToLookup(file => Path.GetFileName(file) switch
        {
            "package.json" or "angular.json" or "nx.json" or "workspace.json" or "project.json" => Path.GetFileName(file),
            var name => Path.GetExtension(name),
        });
        var packages = files["package.json"].Where(file => DependsOnAngular(Read(file))).Select(PathUtils.Dirname).ToHashSet();
        var workspaces = files["nx.json"].Select(PathUtils.Dirname).ToHashSet();
        var withAngular = packages.Select(package => FolderAround(package + "/package.json", workspaces)).ToHashSet();

        // Older versions of Nx list the projects in a workspace.json, newer ones have a file in each project.
        var projects = files["angular.json"].Concat(files["workspace.json"].Where(HasAngular)).SelectMany(ProjectsInWorkspace)
            .Concat(files["project.json"].Where(HasAngular).Select(ReadProject)).ToList();

        // A package can be a single project. For a workspace with several, these are the modules.
        var others = packages.ToHashSet();
        others.ExceptWith(projects.Select(project => project.Root));
        others.ExceptWith(projects.Select(project => FolderAround(project.Workspace + "/package.json", packages) ?? string.Empty));
        projects.AddRange(others.Select(package => NewProject(package, null, package)));

        var sources = files[".ts"].Where(file => !PathUtils.IsDeclaration(file) && isAnalyzed(file)).ToList();
        var folders = sources.SelectMany(FoldersAround).Distinct().ToLookup(PathUtils.Dirname); // by the one they are in
        var modules = projects.SelectMany(project => folders[AppOf(project)].SelectMany(Ungroup).Append(project.Root)).ToHashSet();
        return sources.Select(file => FolderAround(file, modules)).OfType<string>().Distinct().ToList();

        JsonElement? Read(string file) => JsonFile.Read(Path.Combine(repoPath, file));

        IEnumerable<Project> ProjectsInWorkspace(string file) =>
            from entry in Read(file).Get("projects").Properties()
            let project = (JsonElement?)entry.Value
            where project.Text("root") != null
            select NewProject(PathUtils.Dirname(file) + "/" + project.Text("root"), project.Text("sourceRoot"), PathUtils.Dirname(file));

        Project ReadProject(string file) =>
            NewProject(PathUtils.Dirname(file), Read(file).Text("sourceRoot"), FolderAround(file, workspaces) ?? FolderAround(file, packages)!);

        // Nx is not only for Angular, and early versions of .NET Core had a project.json as well.
        bool HasAngular(string file) => FolderAround(file, packages) != null
            || FolderAround(file, workspaces) is { } workspace && withAngular.Contains(workspace);

        // Nobody notices when the setting is outdated.
        string AppOf(Project project) => folders.Contains(project.App) ? project.App : PathUtils.Normalize(project.Root + "/src/app");

        IEnumerable<string> Ungroup(string folder) =>
            Groups.Contains(Path.GetFileName(folder)) && folders.Contains(folder) ? folders[folder] : new[] { folder };
    }

    /// <param name="source">Relative to the workspace.</param>
    private static Project NewProject(string root, string? source, string workspace) =>
        new(PathUtils.Normalize(root) is { Length: > 0 } folder ? folder : ".",
            PathUtils.Normalize((source == null ? root + "/src" : workspace + "/" + source) + "/app"), workspace);

    private static bool DependsOnAngular(JsonElement? package) => new[] { "dependencies", "devDependencies", "peerDependencies" }
        .Any(kind => package.Get(kind).Get("@angular/core") != null);

    /// <summary>The closest one of these folders that the file is in.</summary>
    private static string? FolderAround(string file, IReadOnlySet<string> folders) => FoldersAround(file).Append(".").FirstOrDefault(folders.Contains);

    /// <summary>All folders the file is in, starting with the closest one, without the root of the repository.</summary>
    private static IEnumerable<string> FoldersAround(string file)
    {
        for (var folder = PathUtils.Dirname(file); folder != "."; folder = PathUtils.Dirname(folder)) yield return folder;
    }
}
