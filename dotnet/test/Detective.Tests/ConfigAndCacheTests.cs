using Detective.Core;
using Detective.Core.Git;
using Detective.Core.Infrastructure;
using Detective.Core.Model;

namespace Detective.Tests;

public class ConfigAndCacheTests
{
    private const string TypeScriptConfig = ".detective/config.json";
    private const string DotnetConfig = ".detective/dotnet/config.json";

    [Fact]
    public void First_run_takes_over_the_people_but_not_the_modules_of_the_typescript_version()
    {
        using var repo = TempGitRepo.WithTwoProjects();
        const string typeScript = """
            {
              "scopes": ["apps/frontend"],
              "filter": { "files": ["**/*.ts"], "logs": ["prettier"] },
              "teams": { "core": ["Test User"] },
              "aliases": { "tu": "Test User" }
            }
            """;
        repo.Write(TypeScriptConfig, typeScript);

        var config = new DetectiveEngine(new AnalysisOptions { Path = repo.Path }).Config;

        Assert.Equal(new[] { "A", "B" }, config.Scopes);
        Assert.Contains("**/*.cs", config.Filter.Files);
        Assert.Equal(new[] { "prettier" }, config.Filter.Logs);
        Assert.Equal(new[] { "Test User" }, config.Teams["core"]);
        Assert.Equal("Test User", config.Aliases["tu"]);
        Assert.Equal(typeScript, File.ReadAllText(Path.Combine(repo.Path, TypeScriptConfig)));
    }

    [Theory]
    [InlineData("A/A.csproj A/One.cs B/B.csproj B/Two.cs docs/Sample.cs", "A B")]
    [InlineData("App.csproj Program.cs Lib/Lib.csproj Lib/A.cs", ". Lib")]
    // A single project in the root, or none at all: its folders say more than the project.
    [InlineData("App.csproj Program.cs Models/Item.cs Models/Base/Entity.cs Views/Page.cs obj/Generated.cs", ". Models Views")]
    [InlineData("App.csproj Program.cs", ".")]
    [InlineData("src/A.cs test/B.cs docs/readme.md", "src test")]
    [InlineData("readme.md", "")]
    public void Modules_are_the_projects_or_top_level_folders(string files, string modules)
    {
        using var repo = new TempGitRepo();
        foreach (var file in files.Split(' ')) repo.Write(file, "");

        Assert.Equal(modules, string.Join(' ', ConfigService.DetectScopes(repo.Path)));
    }

    [Fact]
    public void A_changed_config_applies_to_the_next_analysis()
    {
        using var repo = TempGitRepo.WithTwoProjects();
        var engine = new DetectiveEngine(new AnalysisOptions { Path = repo.Path });
        Assert.Equal(new[] { "A", "B" }, engine.Coupling().Dimensions);

        engine.SaveConfig(new Config { Scopes = new() { "B" } });
        Assert.Equal(new[] { "B" }, engine.Coupling().Dimensions);

        repo.Write(DotnetConfig, """{ "scopes": ["A", "B"], "filter": { "files": ["A/**"] } }""");
        Assert.Equal(new[] { 1, 0 }, engine.ModuleInfo().FileCount);
    }

    /// <summary>For example one under version control that only holds the rules for pull requests.</summary>
    [Fact]
    public void A_config_without_modules_always_knows_the_current_ones()
    {
        using var repo = TempGitRepo.WithTwoProjects();
        var engine = new DetectiveEngine(new AnalysisOptions { Path = repo.Path });
        repo.Write(DotnetConfig, """{ "forbidden": [{ "from": "A", "to": "B" }] }""");
        Assert.Equal(new[] { "A", "B" }, engine.Config.Scopes);

        repo.Write("C/C.csproj", "<Project />");
        Assert.Equal(new[] { "A", "B", "C" }, engine.Config.Scopes);
        Assert.Equal(new DependencyRule("A", "B"), Assert.Single(engine.Config.Forbidden));

        repo.Write(DotnetConfig, """{ "scopes": [] }"""); // someone deselected all of them
        Assert.Empty(engine.Config.Scopes);
    }

    [Theory]
    [InlineData("""{ "filter": null }""")]
    [InlineData("""{ "filter": { "files": null, "logs": null } }""")]
    [InlineData("""{ "scopes": null, "groups": null, "teams": null, "aliases": null, "entries": null, "forbidden": null }""")]
    public void Null_is_the_same_as_nothing(string json)
    {
        using var repo = TempGitRepo.WithTwoProjects();
        repo.Write(DotnetConfig, json);
        var engine = new DetectiveEngine(new AnalysisOptions { Path = repo.Path });

        Assert.Equal(new[] { 1, 1 }, engine.Coupling().FileCount);
        Assert.Equal(2, engine.Hotspots(new HotspotCriteria()).Hotspots.Count);
        Assert.Single(engine.TeamAlignment().Teams);
        Assert.Equal(0, engine.Check("HEAD").Rules);
    }

    [Theory]
    [InlineData("""{ "from": "A" }""")]
    [InlineData("""{ "from": "A", "to": null }""")]
    public void An_incomplete_rule_is_reported(string rule)
    {
        using var repo = TempGitRepo.WithTwoProjects();
        repo.Write(DotnetConfig, $$"""{ "forbidden": [{{rule}}] }""");

        var error = Assert.Throws<InvalidDataException>(() => new DetectiveEngine(new AnalysisOptions { Path = repo.Path }).Config);

        Assert.Contains("config.json is not a valid configuration", error.Message);
        Assert.Contains("'to'", error.Message, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>For example the API and the WPF app, started for the first time in a repository.</summary>
    [Fact]
    public void Another_process_never_sees_a_half_written_config()
    {
        if (OperatingSystem.IsWindows()) return; // does not let a file be replaced while it is being read

        using var repo = TempGitRepo.WithTwoProjects();
        var path = Path.Combine(repo.Path, DotnetConfig);
        var config = new Config { Scopes = Enumerable.Range(0, 5000).Select(i => $"src/Module{i}").ToList() };
        ConfigService.Save(config, path);
        using var stop = new CancellationTokenSource();
        var writer = Task.Run(() => { while (!stop.IsCancellationRequested) ConfigService.Save(config, path); });

        // Reads the file itself, because the lock in ConfigService only holds within this process.
        for (var i = 0; i < 300; i++)
            Assert.EndsWith("}", File.ReadAllText(path));

        stop.Cancel();
        writer.Wait();
        Assert.Equal(new[] { "config.json" }, Directory.GetFiles(Path.GetDirectoryName(path)!).Select(Path.GetFileName));
    }

    [Fact]
    public void A_folder_inside_the_repository_stands_for_all_of_it()
    {
        using var repo = TempGitRepo.WithTwoProjects();

        var engine = new DetectiveEngine(new AnalysisOptions { Path = Path.Combine(repo.Path, "A") });

        Assert.Equal(repo.Path, engine.RepoPath);
        Assert.Equal(2, engine.Hotspots(new HotspotCriteria()).Hotspots.Count);
        Assert.False(Directory.Exists(Path.Combine(repo.Path, "A", ".detective")));
    }

    [Fact]
    public void Log_is_cached_until_the_next_commit()
    {
        using var repo = TempGitRepo.WithTwoProjects();
        var log = new GitLogProvider(repo.Path);
        Assert.True(log.IsStale());
        var first = log.GetLog();
        Assert.False(log.IsStale());

        repo.Write("A/One.cs", "class One { int x; }");
        repo.Commit("second");

        Assert.True(log.IsStale());
        Assert.DoesNotContain("second", first);
        Assert.Contains("second", log.GetLog());
        Assert.False(log.IsStale());
    }

    [Fact]
    public void Log_cache_of_another_format_or_program_is_neither_used_nor_overwritten()
    {
        using var repo = TempGitRepo.WithTwoProjects();
        repo.Write(".detective/log", "log of the TypeScript version");
        repo.Write(".detective/hash", "its key");
        repo.Write(".detective/dotnet/log", "another key\nanother log");

        Assert.Contains("init", new GitLogProvider(repo.Path).GetLog());

        Assert.Equal("log of the TypeScript version", File.ReadAllText(Path.Combine(repo.Path, ".detective/log")));
        Assert.Equal("its key", File.ReadAllText(Path.Combine(repo.Path, ".detective/hash")));
    }

    /// <summary>The Angular app sends several requests at once, and the first ones find no cache.</summary>
    [Fact]
    public void Parallel_first_requests_all_get_the_complete_log()
    {
        using var repo = TempGitRepo.WithTwoProjects();
        for (var i = 0; i < 300; i++)
            repo.Write($"A/Generated{i}.cs", "class Generated { }");
        repo.Commit("many files");
        var expected = new GitLogProvider(repo.Path).GetLog();

        for (var round = 0; round < 10; round++)
        {
            Directory.Delete(Path.Combine(repo.Path, ".detective"), recursive: true);
            var logs = new string[8];
            Parallel.For(0, logs.Length, i => logs[i] = new GitLogProvider(repo.Path).GetLog());
            Assert.All(logs, log => Assert.Equal(expected, log));
        }

        Assert.Equal(new[] { "log" }, Directory.GetFiles(Path.Combine(repo.Path, ".detective/dotnet")).Select(Path.GetFileName));
    }
}
