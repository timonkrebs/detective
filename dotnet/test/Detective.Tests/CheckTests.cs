using Detective.Core;
using Detective.Core.Analysis;
using Detective.Core.Model;
using static Detective.Tests.GitLogParserTests;

namespace Detective.Tests;

/// <summary>The check of a change, such as a pull request.</summary>
public class CheckTests
{
    [Fact]
    public void Finds_files_that_nearly_always_changed_along()
    {
        var log = Log(Repeat(9, "Map.cs", "Reduce.cs").Append(Commit("only one", "Map.cs")).ToArray());

        var hint = Assert.Single(MissingFiles(log, "Map.cs"));
        Assert.Equal(new MissingFile("Reduce.cs", ChangedFile: "Map.cs", Together: 9, Changes: 10), hint);
        Assert.Equal(90, hint.Percent);

        Assert.Equal(new MissingFile("Map.cs", "Reduce.cs", 9, 9), Assert.Single(MissingFiles(log, "Reduce.cs")));
        Assert.Empty(MissingFiles(log + "\0" + Commit("only one again", "Map.cs"), "Map.cs"));
    }

    [Fact]
    public void Nothing_is_missing_when_it_is_changed_or_gone_or_when_little_is_known()
    {
        var log = Log(Repeat(5, "Map.cs", "Reduce.cs").ToArray());

        Assert.Single(MissingFiles(log, "Map.cs"));
        Assert.Empty(MissingFiles(log, "Map.cs", "Reduce.cs"));
        Assert.Empty(MissingFiles(log, "Map.cs", "Reduce.cs => Fold.cs"));
        Assert.Empty(MissingFiles(log, "Map.cs", "Fold.cs => Reduce.cs"));
        Assert.Empty(MissingFiles(log, "Other.cs"));
        Assert.Empty(MissingFilesAnalyzer.Calc(log, Changed("Map.cs"), new Config(), Limits.None, exists: _ => false));
        Assert.Empty(MissingFilesAnalyzer.Calc(log, Changed("Map.cs"), new Config(), new Limits { LimitCommits = 4 }, exists: _ => true));
    }

    [Fact]
    public void Other_languages_count_when_the_filter_has_them()
    {
        var log = Log(Repeat(5, "api/Item.cs", "app/item.ts").ToArray());
        var config = new Config { Filter = { Files = { "**/*.cs", "**/*.ts" } } };

        Assert.Empty(MissingFiles(log, "api/Item.cs"));
        Assert.Equal(
            new MissingFile("app/item.ts", "api/Item.cs", 5, 5),
            Assert.Single(MissingFilesAnalyzer.Calc(log, Changed("api/Item.cs"), config, Limits.None, exists: _ => true)));
    }

    [Fact]
    public void Renamed_files_are_known_by_their_old_name_and_reported_by_the_new_one()
    {
        var log = Log(Repeat(5, "Old.cs", "Reduce.cs").ToArray());

        var hint = new MissingFile("Reduce.cs", ChangedFile: "New.cs", 5, 5);
        Assert.Equal(hint, Assert.Single(MissingFiles(log, "Old.cs => New.cs")));

        // The filter goes by the names of today, too.
        var config = new Config { Filter = { Files = { "New.cs", "Reduce.cs" } } };
        Assert.Equal(hint, Assert.Single(
            MissingFilesAnalyzer.Calc(log, Changed("Old.cs => New.cs"), config, Limits.None, exists: _ => true)));
    }

    [Fact]
    public void Each_file_is_reported_once_with_the_strongest_reason_first()
    {
        var log = Log(new[]
        {
            Repeat(9, "Map.cs", "Race.cs", "Reduce.cs"),
            Repeat(1, "Map.cs"),
            Repeat(6, "Api.cs", "ApiTests.cs"),
        }.SelectMany(commits => commits).ToArray());

        Assert.Equal(
            new[] { new MissingFile("Reduce.cs", "Race.cs", 9, 9), new MissingFile("ApiTests.cs", "Api.cs", 6, 6) },
            MissingFiles(log, "Map.cs", "Race.cs", "Api.cs"));
    }

    [Fact]
    public void Large_changes_say_nothing_about_two_files()
    {
        var others = Enumerable.Range(1, 29).Select(i => $"File{i}.cs").Append("Map.cs");

        Assert.Empty(MissingFiles(Log(Repeat(9, others.Append("Reduce.cs").ToArray()).ToArray()), "Map.cs"));
        Assert.Equal(29, MissingFiles(Log(Repeat(9, others.ToArray()).ToArray()), "Map.cs").Count);
    }

    [Theory]
    [InlineData("src/Core -> src/Web", "src/Core/A.cs", "src/Web/Pages/B.cs", true)]
    [InlineData("src/Core -> src/Web", "src/Web/B.cs", "src/Core/A.cs", false)]
    [InlineData("src/Core -> src/Web", "src/CoreTests/A.cs", "src/Web/B.cs", false)]
    [InlineData("./src/Core/ -> src/{Api,Web}", "src/Core/A.cs", "src/Web/B.cs", true)]
    // Several folders at once: each of them may use itself.
    [InlineData("src/* -> src/*", "src/Core/A.cs", "src/Web/B.cs", true)]
    [InlineData("src/* -> src/*", "src/Core/A.cs", "src/Core/Model/B.cs", false)]
    [InlineData("** -> **", "src/Core/A.cs", "src/Web/B.cs", false)] // the outermost ones
    // One folder inside of the other.
    [InlineData("src/Core -> src/Core/Old", "src/Core/A.cs", "src/Core/Old/B.cs", true)]
    [InlineData("src/Core -> src/Core/Old", "src/Core/Old/A.cs", "src/Core/Old/B.cs", false)]
    [InlineData("src/Core/Model -> src/Core", "src/Core/Model/A.cs", "src/Core/B.cs", true)]
    [InlineData("src/Core/Model -> src/Core", "src/Core/Model/A.cs", "src/Core/Model/B.cs", false)]
    // Everything outside of a folder.
    [InlineData("!src/Api -> src/Db", "Program.cs", "src/Db/B.cs", true)]
    [InlineData("!src/Api -> src/Db", "src/Api/A.cs", "src/Db/B.cs", false)]
    [InlineData("!src/Api -> src/Db", "src/Db/A.cs", "src/Db/B.cs", false)]
    [InlineData("src/Core -> !src/Model", "src/Core/A.cs", "src/Web/B.cs", true)]
    [InlineData("src/Core -> !src/Model", "src/Core/A.cs", "src/Model/B.cs", false)]
    [InlineData("src/Core -> !src/Model", "src/Core/A.cs", "src/Core/B.cs", false)]
    [InlineData(". -> src/Old", "Program.cs", "src/Old/B.cs", true)]
    [InlineData(". -> src/Old", "src/Old/A.cs", "src/Old/B.cs", false)]
    public void Rules_keep_folders_apart(string rule, string file, string used, bool isForbidden)
    {
        var deps = new Dictionary<string, List<string>> { [file] = new() { used }, [used] = new() };

        var violations = new DependencyRules(new[] { Rule(rule) }).FindViolations(deps);

        Assert.Equal(isForbidden ? new[] { new ForbiddenDependency(file, used, Rule(rule)) } : Array.Empty<ForbiddenDependency>(), violations);
    }

    [Theory]
    [InlineData("A -> C", "no analyzed file is in 'C'.")]
    [InlineData("a -> B", "no analyzed file is in 'a'.")]
    [InlineData("!A -> !B", "one side must name a folder.")]
    [InlineData(". -> !B", "one side must name a folder.")]
    [InlineData("A -> Web", "nothing connects the languages of the two sides.")]
    public void A_rule_without_effect_is_reported(string rule, string reason)
    {
        using var repo = TempGitRepo.WithTwoProjects();
        repo.Write("Web/package.json", """{ "dependencies": { "@angular/core": "^20.0.0" } }""");
        repo.Write("Web/src/main.ts", "");

        var error = Assert.Throws<InvalidDataException>(() => Check(repo, "HEAD", rule));

        Assert.Equal($"The rule '{rule}' in .detective/dotnet/config.json has no effect: {reason}", error.Message);
    }

    [Fact]
    public void A_rule_can_be_about_code_that_a_sparse_checkout_leaves_out()
    {
        using var repo = TempGitRepo.WithTwoProjects();
        repo.Git("update-index", "--skip-worktree", "B/Two.cs"); // somebody wants to hide a change, but the file is there
        Assert.Null(Check(repo, "HEAD", "A -> B").NoteOnCode());
        repo.Git("update-index", "--no-skip-worktree", "B/Two.cs");

        repo.Git("sparse-checkout", "set", "A");

        var result = Check(repo, "HEAD", "A -> B");
        Assert.Equal((1, true), (result.Rules, result.IsCodeIncomplete));
        Assert.Equal("This is a sparse checkout: forbidden dependencies on files that it leaves out are not found.", result.NoteOnCode());
        Assert.Null(Check(repo, "HEAD").NoteOnCode()); // without a rule, nobody looks for any
        Assert.Throws<InvalidDataException>(() => Check(repo, "HEAD", "A -> C"));

        repo.Write(".detective/dotnet/config.json", """{ "filter": { "files": ["A/**"] }, "forbidden": [{ "from": "A", "to": "B" }] }""");
        Assert.Throws<InvalidDataException>(() => new DetectiveEngine(new AnalysisOptions { Path = repo.Path }).Check("HEAD"));
    }

    [Fact]
    public void One_side_of_a_rule_can_be_the_whole_repository()
    {
        using var repo = TempGitRepo.WithTwoProjects();

        Assert.Equal(1, Check(repo, "HEAD", "!B -> B").Rules);
        Assert.Equal(1, Check(repo, "HEAD", "A -> .").Rules);
    }

    [Fact]
    public void Only_new_violations_count()
    {
        using var repo = TempGitRepo.WithTwoProjects();
        repo.Write("A/A.csproj", """<Project><ItemGroup><ProjectReference Include="..\B\B.csproj" /></ItemGroup></Project>""");
        repo.Write("A/Old.cs", "class Old { Two two; }");
        repo.Write("C/C.csproj", """<Project><ItemGroup><ProjectReference Include="..\B\B.csproj" /></ItemGroup></Project>""");
        repo.Write("C/Moved.cs", "class Moved { Two two; }");
        repo.Commit("uses B before there is a rule");
        repo.Git("branch", "base");

        repo.Git("mv", "A/Old.cs", "A/StillOld.cs");
        repo.Git("mv", "C/Moved.cs", "A/Moved.cs"); // C may use B, but A may not
        repo.Commit("rename");
        repo.Write("A/One.cs", "class One { Two two; }"); // not committed yet
        repo.Write("A/New.cs", "class New { Two two; }"); // not even added

        var result = Check(repo, "base", "A -> B");

        Assert.Equal(new[] { "A/Moved.cs", "A/New.cs", "A/One.cs" }, result.NewViolations.Select(v => v.File));
        Assert.Equal(new ForbiddenDependency("A/StillOld.cs", "B/Two.cs", Rule("A -> B")), Assert.Single(result.OldViolations));
        Assert.Equal(1, result.Rules);
    }

    [Fact]
    public void Violations_stay_old_when_the_folder_is_renamed_in_the_configuration_as_well()
    {
        const string config = """{ "filter": { "files": ["A/**", "B/**"] }, "forbidden": [{ "from": "A", "to": "B" }] }""";
        using var repo = TempGitRepo.WithTwoProjects();
        repo.Write("A/A.csproj", """<Project><ItemGroup><ProjectReference Include="..\B\B.csproj" /></ItemGroup></Project>""");
        repo.Write("A/One.cs", "class One { Two two; }");
        repo.Write(".detective/dotnet/config.json", config);
        repo.Commit("rule");
        repo.Git("branch", "base");

        repo.Git("mv", "A", "Renamed");
        repo.Write(".detective/dotnet/config.json", config.Replace("A", "Renamed"));
        var result = new DetectiveEngine(new AnalysisOptions { Path = repo.Path }).Check("base");

        Assert.Empty(result.NewViolations);
        Assert.Equal("Renamed/One.cs", Assert.Single(result.OldViolations).File);
    }

    [Fact]
    public void Files_that_are_not_in_git_do_not_count()
    {
        using var repo = TempGitRepo.WithTwoProjects();
        repo.Write("A/A.csproj", """<Project><ItemGroup><ProjectReference Include="..\B\B.csproj" /></ItemGroup></Project>""");
        repo.Write(".gitignore", "*.g.cs");
        repo.Commit("ignore generated code");
        repo.Write("A/Generated.g.cs", "class Generated { Two two; }");

        Assert.Empty(Check(repo, "HEAD", "A -> B").NewViolations);
    }

    /// <summary>Someone reviews a pull request as a whole, whatever its commits look like.</summary>
    [Fact]
    public void A_merged_branch_is_one_change_and_the_target_may_have_moved_on()
    {
        using var repo = TempGitRepo.WithTwoProjects();
        for (var i = 0; i < 5; i++)
        {
            repo.Git("checkout", "-q", "-b", $"feature{i}");
            Change("A/One.cs", i);
            Change("B/Two.cs", i);
            repo.Git("checkout", "-q", "-");
            repo.Git("merge", "-q", "--no-ff", "-m", "merge", $"feature{i}");
        }
        repo.Git("branch", "base");
        repo.Git("checkout", "-q", "-b", "feature");
        Change("A/One.cs", 5);
        repo.Git("checkout", "-q", "base");
        Change("B/Two.cs", 5); // someone else did it, but not as part of this change
        repo.Git("checkout", "-q", "feature");

        Assert.Equal(
            new MissingFile("B/Two.cs", "A/One.cs", Together: 6, Changes: 6), // with the first commit
            Assert.Single(Check(repo, "base").MissingFiles));

        void Change(string file, int i)
        {
            repo.Write(file, $"class Changed{i} {{ }}");
            repo.Commit($"change {file}");
        }
    }

    [Fact]
    public void Checking_does_not_touch_what_is_staged()
    {
        using var repo = TempGitRepo.WithTwoProjects();
        repo.Write("A/A.csproj", """<Project><ItemGroup><ProjectReference Include="..\B\B.csproj" /></ItemGroup></Project>""");
        repo.Write("A/One.cs", "class One { Two two; }");
        repo.Commit("use B");
        repo.Write("A/One.cs", "class One { Two again; }");
        repo.Git("add", "A/One.cs");
        repo.Write("A/One.cs", "class One { Two again, andAgain; }");
        var index = File.ReadAllBytes(Path.Combine(repo.Path, ".git/index"));

        Assert.Single(Check(repo, "HEAD", "A -> B").OldViolations);

        Assert.Equal(index, File.ReadAllBytes(Path.Combine(repo.Path, ".git/index")));
    }

    /// <summary>
    /// In a copied repository, all files have another date than the index says. Git would lock it to correct that, and as
    /// long as it cannot do so, everything but texts seems to be different.
    /// </summary>
    [Fact]
    public void The_contents_tell_what_changed_and_the_index_stays_as_it_is()
    {
        using var repo = TempGitRepo.WithTwoProjects();
        repo.Write("logo.png", "\0");
        repo.Commit("add a logo");
        var index = Path.Combine(repo.Path, ".git/index");
        var before = File.ReadAllBytes(index);
        foreach (var file in new[] { "A/One.cs", "logo.png" }) File.SetLastWriteTimeUtc(Path.Combine(repo.Path, file), DateTime.UtcNow.AddMinutes(-5));
        var engine = new DetectiveEngine(new AnalysisOptions { Path = repo.Path, ReadOnly = true });

        Assert.Equal(0, engine.Check("HEAD").ChangedFiles);
        Assert.Equal(before, File.ReadAllBytes(index));

        File.WriteAllText(index + ".lock", ""); // somebody else commits at this moment
        Assert.Equal(0, engine.Check("HEAD").ChangedFiles);
    }

    /// <summary>The older state is only analyzed once, but what it is compared with can change at any time.</summary>
    [Fact]
    public void Checking_again_notices_other_rules_and_commits()
    {
        using var repo = TempGitRepo.WithTwoProjects();
        repo.Write("A/A.csproj", """<Project><ItemGroup><ProjectReference Include="..\B\B.csproj" /></ItemGroup></Project>""");
        repo.Write("A/One.cs", "class One { Two two; }");
        repo.Write("A/Sub/Three.cs", "class Three { One one; }");
        repo.Commit("use the other ones");
        var engine = new DetectiveEngine(new AnalysisOptions { Path = repo.Path, ReadOnly = true });
        repo.Write(".detective/dotnet/config.json", """{ "forbidden": [{ "from": "A", "to": "B" }] }""");
        Assert.Equal((0, 1), Count());
        Assert.Equal((0, 1), Count());

        repo.Write(".detective/dotnet/config.json", """{ "forbidden": [{ "from": "A", "to": "B" }, { "from": "A/Sub", "to": "!A/Sub" }] }""");
        Assert.Equal((0, 2), Count());

        repo.Write("A/New.cs", "class New { Two two; }");
        Assert.Equal((1, 2), Count());
        repo.Commit("use it once more");
        Assert.Equal((0, 3), Count());

        (int New, int Old) Count()
        {
            engine.Refresh();
            var result = engine.Check("HEAD");
            return (result.NewViolations.Count, result.OldViolations.Count);
        }
    }

    [Fact]
    public void Counts_every_file_that_is_different()
    {
        using var repo = TempGitRepo.WithTwoProjects();
        var engine = new DetectiveEngine(new AnalysisOptions { Path = repo.Path, ReadOnly = true });
        Assert.Equal(0, engine.Check("HEAD").ChangedFiles);

        repo.Write(".gitignore", "*.log");
        repo.Write("build.log", "ignored");
        repo.Write("A/One.cs", "class One { int x; }");
        repo.Write("B/Größe.cs", "class Size { }");
        File.Delete(Path.Combine(repo.Path, "B/Two.cs"));
        Assert.Equal((4, 1), Count("HEAD")); // the configuration does not cover the first one

        repo.Commit("change");
        Assert.Equal((0, 0), Count("HEAD"));
        Assert.Equal((4, 1), Count("HEAD~1"));

        foreach (var file in new[] { "build.log", ".gitignore" }) repo.Move(file, "A/" + file);
        Assert.Equal((1, 1), Count("HEAD"));

        if (!OperatingSystem.IsLinux()) return; // the others would take these for the same file
        repo.Write("A/One.cs", "class One { int y; }");
        repo.Write("A/ONE.cs", "class Another { }");
        Assert.Equal((3, 1), Count("HEAD"));

        (int Changed, int Unchecked) Count(string branch)
        {
            var result = engine.Check(branch);
            return (result.ChangedFiles, result.UncheckedFiles);
        }
    }

    /// <summary>If its content changed a lot, Git says that one file was deleted and another one added.</summary>
    [Theory]
    [InlineData("Old/Model", "New")]
    [InlineData("Old/Model", "Old")] // one level up
    [InlineData("Old/Model", "New", false)] // somebody moves the files without telling Git
    [InlineData("Old", "New", true, true)] // for those who still use the old name
    public void A_file_that_moves_along_with_its_folder_stays_the_same(string from, string to, bool withGit = true, bool leavesLink = false)
    {
        if (leavesLink && OperatingSystem.IsWindows()) return; // only lets administrators create links
        using var repo = WithRule();
        var names = new[] { "One", "Two", "Three", "Index" };
        foreach (var name in names) repo.Write($"{from}/{name}.cs", $"class {name}\n{{\n    // This text about {name}\n    // stays the same.\n}}\n");
        repo.Write($"{from}/Index.cs", "class Index { Db db; }");
        repo.Commit("init");

        foreach (var name in names) repo.Move($"{from}/{name}.cs", $"{to}/{name}.cs");
        repo.Write($"{to}/Index.cs", "class Index { Db other; }");
        Directory.Delete(Path.Combine(repo.Path, from));
        if (leavesLink) Directory.CreateSymbolicLink(Path.Combine(repo.Path, from), to);
        if (withGit) repo.Git("add", "-A");

        var result = ReadOnly(repo).Check("HEAD");
        Assert.Empty(result.NewViolations);
        Assert.Equal($"{to}/Index.cs", Assert.Single(result.OldViolations).File);
        Assert.Equal(leavesLink ? 5 : 4, result.ChangedFiles);
    }

    /// <summary>The closest folder that helps tells where <c>Api/Web/Index.cs</c> went.</summary>
    [Theory]
    [InlineData("Api/Web/One > Server/Web/One, Api/Web/Two > Server/Web/Two, Api/Web/Three > Shared/Three")]
    [InlineData("Api/Web/One > Shared/One, Api/Web/Two > Site/Two, Api/Web/Three > Shared/Three", "Site")]
    [InlineData("Api/Web/One > Server/Web/One, Api/Data/Two > Model/Data/Two, Api/Data/Three > Model/Data/Three")]
    [InlineData("Api/Web/One > Shared/One, Api/Data/Two > Server/Data/Two")]
    public void Not_every_file_moves_along_with_its_folder(string moves, string folder = "Server/Web")
    {
        using var repo = WithRule();
        var files = moves.Split(", ").Select(move => move.Split(" > ")).ToList();
        foreach (var file in files) repo.Write($"{file[0]}.cs", $"class {Path.GetFileName(file[0])}\n{{\n    // This text stays the same.\n}}\n");
        repo.Write("Api/Web/Index.cs", "class Index { Db db; }");
        repo.Commit("init");

        foreach (var file in files) repo.Move($"{file[0]}.cs", $"{file[1]}.cs");
        repo.Move("Api/Web/Index.cs", $"{folder}/Index.cs");
        repo.Write($"{folder}/Index.cs", "class Index { Db other; }");
        repo.Git("add", "-A");

        var result = ReadOnly(repo).Check("HEAD");
        Assert.Equal($"{folder}/Index.cs", Assert.Single(result.OldViolations).File);
        Assert.Equal(files.Count + 1, result.ChangedFiles);
    }

    /// <summary>The closest folder tells more than one further up, unless only a few of its files went there.</summary>
    [Theory]
    [InlineData("Web/One > Site/One, Data/Two > Server/Data/Two", "Site", "Server/Web")]
    [InlineData("Web/One > Site/One, Web/Two > Site/Two, Web/Three > Shared/Three, Data/Four > Server/Data/Four", "Server/Web", "Shared")]
    public void One_folder_tells_more_than_another_where_a_file_went(string moves, string folder, string other)
    {
        using var repo = WithRule();
        var files = moves.Split(", ").Select(move => move.Split(" > ")).ToList();
        foreach (var file in files) repo.Write($"Api/{file[0]}.cs", $"class {Path.GetFileName(file[0])}\n{{\n    // This text stays the same.\n}}\n");
        repo.Write("Api/Web/Index.cs", "class Index { Db db; }");
        repo.Commit("init");

        foreach (var file in files) repo.Move($"Api/{file[0]}.cs", $"{file[1]}.cs");
        File.Delete(Path.Combine(repo.Path, "Api/Web/Index.cs"));
        foreach (var place in new[] { folder, other }) repo.Write($"{place}/Index.cs", "class Index { Db other; }");

        var result = ReadOnly(repo).Check("HEAD");
        Assert.Equal($"{folder}/Index.cs", Assert.Single(result.OldViolations).File);
        Assert.Equal($"{other}/Index.cs", Assert.Single(result.NewViolations).File);
        Assert.Equal(files.Count + 2, result.ChangedFiles);
    }

    [Fact]
    public void Two_files_become_one_if_their_folders_do()
    {
        using var repo = WithRule();
        repo.Write("Data/Log.cs", "class Log { }");
        foreach (var (folder, name, used) in new[] { ("Web", "One", "Db"), ("Jobs", "Two", "Log") })
        {
            repo.Write($"Api/{folder}/{name}.cs", $"class {name}\n{{\n    // This text stays the same.\n}}\n");
            repo.Write($"Api/{folder}/Index.cs", $"class {folder} {{ {used} {folder}; }}");
        }
        repo.Commit("init");

        repo.Move("Api/Web/One.cs", "Site/One.cs");
        repo.Move("Api/Jobs/Two.cs", "Site/Two.cs");
        foreach (var folder in new[] { "Web", "Jobs" }) File.Delete(Path.Combine(repo.Path, "Api", folder, "Index.cs"));
        repo.Write("Site/Index.cs", "class Index { Db db; Log log; }");

        var result = ReadOnly(repo).Check("HEAD");
        Assert.Empty(result.NewViolations);
        Assert.Equal(["Data/Db.cs", "Data/Log.cs"], result.OldViolations.Select(violation => violation.UsedFile).Order());
        Assert.Equal(4, result.ChangedFiles);
    }

    /// <summary>Like the <c>index.ts</c> of each feature in an Angular application. Git takes any of them, and only the other files tell which.</summary>
    [Theory]
    [InlineData("features/orders > , features/users > admin/users")]
    [InlineData("features/orders > admin/orders, features/users > admin/users")]
    [InlineData("features/orders > admin/people, features/users > admin/members")]
    [InlineData(" > admin/orders, features/users > admin/users")]
    public void A_file_with_the_same_content_as_others_moves_along_with_its_folder(string moves)
    {
        using var repo = new TempGitRepo();
        repo.Write(".detective/dotnet/config.json", """{ "filter": { "files": ["**/*.ts"] }, "forbidden": [{ "from": "shell", "to": "features" }, { "from": "shell", "to": "admin" }] }""");
        foreach (var folder in new[] { "features/orders", "features/users" }) WriteFeature(folder);
        foreach (var file in new[] { "features/app.ts", "admin/app.ts" }) repo.Write(file, ""); // so that both rules always have an effect
        repo.Write("shell/shell.ts", "import { Page } from '../features/users';\nnew Page();\n");
        repo.Commit("init");

        var users = "";
        foreach (var move in moves.Split(", ").Select(move => move.Split(" > ")))
        {
            users = move[1];
            if (move[0] == "") WriteFeature(move[1]);
            else if (move[1] == "") Directory.Delete(Path.Combine(repo.Path, move[0]), recursive: true);
            else foreach (var name in new[] { "index", "link", "page", "list", "edit" }) repo.Move($"{move[0]}/{name}.ts", $"{move[1]}/{name}.ts");
        }
        repo.Write("shell/shell.ts", $"import {{ Page }} from '../{users}';\nnew Page();\n");

        foreach (var known in new[] { "shell", users, "." }) // Git knows none of the new files, those of one folder, or all
        {
            repo.Git("add", "-u");
            repo.Git("add", known);
            var result = ReadOnly(repo).Check("HEAD");
            Assert.Empty(result.NewViolations);
            Assert.Equal([$"{users}/index.ts", $"{users}/page.ts"], result.OldViolations.Select(violation => violation.UsedFile).Order());
            Assert.Equal(11, result.ChangedFiles);
        }

        void WriteFeature(string folder)
        {
            repo.Write($"{folder}/index.ts", "export * from './page';\n");
            File.CreateSymbolicLink(Path.Combine(repo.Path, folder, "link.ts"), "nowhere.ts");
            foreach (var name in new[] { "Page", "List", "Edit" }) repo.Write($"{folder}/{name.ToLower()}.ts", $"export class {name} {{\n  // This is the one of {folder}.\n  title = '{folder}';\n}}\n");
        }
    }

    [Fact]
    public void A_folder_has_not_moved_because_one_inside_of_it_has()
    {
        using var repo = WithRule();
        repo.Write("Api/Web/One.cs", "class One\n{\n    // This text stays the same.\n}\n");
        repo.Write("Api/Jobs/Index.cs", "class Index { Db db; }");
        repo.Commit("init");

        repo.Move("Api/Web/One.cs", "Server/Pages/One.cs");
        File.Delete(Path.Combine(repo.Path, "Api/Jobs/Index.cs"));
        repo.Write("Server/Jobs/Index.cs", "class Index { Db other; }");

        var result = ReadOnly(repo).Check("HEAD");
        Assert.Equal("Server/Jobs/Index.cs", Assert.Single(result.NewViolations).File);
        Assert.Equal(3, result.ChangedFiles);
    }

    /// <summary>It can be more similar to the old file than the new one, which has changed since. Then that one could have been another file before.</summary>
    [Theory]
    [InlineData("New/First.cs.bak")]
    [InlineData(".history/One.cs")]
    [InlineData("Old - Copy/One.cs", "-A")]
    [InlineData("Old - Copy/One.cs", "New")] // Git knows the new file, and not that the old one is gone
    [InlineData("New/First - Copy.cs", "-A", true)]
    public void A_copy_does_not_take_the_place_of_a_moved_file(string copy, string known = "", bool isOfNewFile = false)
    {
        using var repo = WithRule();
        const string old = "class One\n{\n    // This text about one\n    // stays the same.\n    Db db;\n}\n";
        repo.Write("Old/One.cs", old);
        repo.Write("Old/Two.cs", old.Replace("class One", "class Two").Replace("Db db;", "int x;"));
        repo.Commit("init");

        repo.Move("Old/One.cs", "New/First.cs");
        repo.Write("New/First.cs", old.Replace("class One", "class First"));
        if (known != "") repo.Git("add", known);
        repo.Write(copy, isOfNewFile ? old.Replace("class One", "class First") : old);
        File.Delete(Path.Combine(repo.Path, "Old/Two.cs"));
        LooksRight("HEAD");

        if (known != "-A") return;
        repo.Git("commit", "-q", "-m", "move the first one");
        LooksRight("HEAD~1");

        void LooksRight(string branch)
        {
            var result = ReadOnly(repo).Check(branch);
            Assert.Equal("New/First.cs", Assert.Single(result.OldViolations).File);
            Assert.Equal(known != "" ? [copy] : [], result.NewViolations.Select(violation => violation.File));
            Assert.Equal(3, result.ChangedFiles);
        }
    }

    /// <summary>With a copy of the old one next to it, the new file could also have been the deleted one. That one was allowed to use the database.</summary>
    [Fact]
    public void A_deleted_file_is_no_excuse_for_a_moved_one()
    {
        using var repo = WithRule();
        const string old = "class One\n{\n    // This text about one\n    // stays the same.\n    int x;\n}\n";
        repo.Write("Old/One.cs", old);
        repo.Write("Old/Two.cs", old.Replace("class One", "class Two").Replace("int x;", "Db db;"));
        repo.Commit("init");

        repo.Move("Old/One.cs", "New/One.cs");
        repo.Write("New/One.cs", old.Replace("int x;", "int x;\n    Db db;"));
        repo.Git("add", "New");
        repo.Write("Old - Copy/One.cs", old);
        File.Delete(Path.Combine(repo.Path, "Old/Two.cs"));

        Assert.Equal("New/One.cs", Assert.Single(ReadOnly(repo).Check("HEAD").NewViolations).File);
    }

    /// <summary>Git does not recognize the new one. Then the copy is the most similar one, until somebody tells that the folder has moved.</summary>
    [Fact]
    public void A_copy_does_not_take_the_place_of_a_file_that_moved_along_with_its_folder()
    {
        using var repo = WithRule();
        foreach (var name in new[] { "One", "Two" }) repo.Write($"Old/{name}.cs", $"class {name}\n{{\n    // This text stays the same.\n}}\n");
        repo.Write("Old/Index.cs", "class Index { Db db; }");
        repo.Commit("init");

        repo.Git("mv", "Old", "New");
        repo.Write("New/Index.cs", "class Index { Db other; }");
        repo.Git("add", "-A");
        repo.Write("Backup/Index.cs", "class Index { Db db; }");

        var result = ReadOnly(repo).Check("HEAD");
        Assert.Equal("New/Index.cs", Assert.Single(result.OldViolations).File);
        Assert.Equal("Backup/Index.cs", Assert.Single(result.NewViolations).File);
        Assert.Equal(4, result.ChangedFiles);
    }

    [Theory]
    [InlineData(false)] // the one that has its name now is new, and Git knows neither of them yet
    [InlineData(true)] // or it comes from a third folder, and somebody told Git
    public void A_file_can_go_somewhere_else_than_its_folder(bool isReplaced)
    {
        using var repo = WithRule();
        foreach (var name in new[] { "One", "Two" }) repo.Write($"Old/{name}.cs", $"class {name}\n{{\n    // This text stays the same.\n}}\n");
        repo.Write("Old/Index.cs", "class Index\n{\n    // This is the one that uses the tables\n    // It is in the old folder.\n    Db db;\n}\n");
        repo.Write("Other/Index.cs", "class Other\n{\n    // This one does not know the database.\n    // It is in another folder.\n}\n");
        repo.Commit("init");

        foreach (var name in new[] { "One", "Two" }) repo.Move($"Old/{name}.cs", $"New/{name}.cs");
        repo.Move("Old/Index.cs", "Web/Index.cs");
        repo.Write("New/Index.cs", "class Other\n{\n    // This one does not know the database.\n    // It is in another folder.\n    Db db;\n}\n"); // as long as the old one
        if (isReplaced)
        {
            File.Delete(Path.Combine(repo.Path, "Other/Index.cs"));
            repo.Git("add", "-u");
            repo.Git("add", "New");
        }

        var result = ReadOnly(repo).Check("HEAD");
        Assert.Equal("Web/Index.cs", Assert.Single(result.OldViolations).File);
        Assert.Equal("New/Index.cs", Assert.Single(result.NewViolations).File);
        Assert.Equal(4, result.ChangedFiles);
    }

    [Fact]
    public void A_similar_file_in_git_does_not_take_the_place_of_a_moved_one()
    {
        using var repo = WithRule();
        repo.Write("Shop/Orders.cs", Access("Orders"));
        repo.Commit("init");
        repo.Change("the same for quotes", ("Shop/Quotes.cs", Access("Quotes")));
        repo.Move("Shop/Orders.cs", "Archive/Orders.cs");

        var result = ReadOnly(repo).Check("HEAD~1");
        Assert.Equal("Archive/Orders.cs", Assert.Single(result.OldViolations).File);
        Assert.Equal("Shop/Quotes.cs", Assert.Single(result.NewViolations).File);
        Assert.Equal(2, result.ChangedFiles);

        // The same in a single commit, for which somebody has forgotten a file.
        repo.Git("reset", "-q", "--soft", "HEAD~1");
        repo.Write("Archive/Orders.cs", Access("Orders") + "// and more\n");
        repo.Git("add", "-u");
        result = ReadOnly(repo).Check("HEAD");
        Assert.Equal("Archive/Orders.cs", Assert.Single(result.OldViolations).File);
        Assert.Equal("Shop/Quotes.cs", Assert.Single(result.NewViolations).File);
        Assert.Equal(2, result.ChangedFiles);

        static string Access(string name) => $"class {name}\n{{\n    // Everything that the shop knows\n    // about them is in here.\n    Db db;\n}}\n";
    }

    /// <summary>Then, Git only looks for files with the same content. For this test, two are too many.</summary>
    [Fact]
    public void Many_new_files_do_not_hide_where_a_file_went()
    {
        using var repo = WithRule();
        const string old = "class One\n{\n    // This text about one\n    // stays the same.\n    Db db;\n}\n";
        repo.Write("Old/One.cs", old);
        repo.Commit("init");
        repo.Git("config", "diff.renameLimit", "1");

        repo.Move("Old/One.cs", "New/First.cs");
        repo.Write("New/First.cs", old.Replace("class One", "class First"));
        repo.Git("add", "-A");
        repo.Write("New/Second.cs", "class Second { }");

        var result = ReadOnly(repo).Check("HEAD");
        Assert.Equal("New/First.cs", Assert.Single(result.OldViolations).File);
        Assert.Empty(result.NewViolations);
        Assert.Equal(2, result.ChangedFiles);
    }

    /// <summary>A filter can store what it reads somewhere, like that of Git LFS, or it is not installed.</summary>
    [Fact]
    public void Other_new_files_are_not_read()
    {
        using var repo = WithRule();
        repo.Write("A/One.cs", "class One { Db db; }");
        repo.Write("A/Two.cs", "class Two { }");
        repo.Write("B/Three.cs", "class Three { }");
        repo.Write("LICENSE", "a license");
        repo.Write("notes.md", "some notes");
        repo.Write("old.png", "a picture");
        File.SetLastWriteTimeUtc(Path.Combine(repo.Path, "old.png"), DateTime.UtcNow.AddMinutes(-5)); // certainly the same as in Git
        repo.Change("init", (".gitattributes", "*.png filter=large"));
        repo.Git("config", "filter.large.clean", "exit 1");
        repo.Git("config", "filter.large.smudge", "cat");
        repo.Git("config", "filter.large.required", "true");
        repo.Move("A/One.cs", "C/One.cs");
        repo.Write("Data/Db.cs", "class Db { int x; }");
        repo.Write("new.png", "another picture");
        repo.Move("LICENSE", "COPYING"); // has no ending, and looking at all files would be too much
        repo.Git("rm", "-q", "notes.md");
        repo.Write(".plans/notes.md", "some notes"); // such a folder is left out, so there is nothing to look at for this ending

        var result = ReadOnly(repo).Check("HEAD");
        Assert.Equal("C/One.cs", Assert.Single(result.OldViolations).File);
        Assert.Equal(7, result.ChangedFiles);

        // Git reads it if it may be the old one. When that fails, there is still a result, but nobody knows where the class has gone.
        File.Delete(Path.Combine(repo.Path, "old.png"));
        result = ReadOnly(repo).Check("HEAD");
        Assert.Equal("C/One.cs", Assert.Single(result.NewViolations).File);
        Assert.Equal(9, result.ChangedFiles);

        // Unless Git knows where its folder is now.
        repo.Move("C/One.cs", "B/One.cs");
        repo.Git("mv", "A/Two.cs", "B/Two.cs");
        result = ReadOnly(repo).Check("HEAD");
        Assert.Equal("B/One.cs", Assert.Single(result.OldViolations).File);
        Assert.Equal(9, result.ChangedFiles);
    }

    /// <summary>If it does not have the contents of the files, Git asks for all of them at once, and for none that do not exist.</summary>
    [Fact]
    public void A_partial_clone_connects_once()
    {
        if (OperatingSystem.IsWindows()) return; // has no shell for the script
        using var origin = WithRule();
        var files = new[] { "One", "Two", "Three" };
        foreach (var name in files) origin.Write($"A/{name}.cs", $"class {name} {{ Db db; }}");
        origin.Write(".gitattributes", "* text=auto");
        origin.Commit("init");
        origin.Change("change all", files.Select(name => ($"A/{name}.cs", $"class {name} {{ Db db; int x; }}")).ToArray());
        using var repo = origin.PartialClone();
        var script = Path.Combine(repo.Path, ".git/upload-pack");
        repo.Write(".git/upload-pack", "#!/bin/sh\necho connected >> \"$0.log\"\nexec git upload-pack \"$@\"\n");
        File.SetUnixFileMode(script, UnixFileMode.UserRead | UnixFileMode.UserExecute);
        repo.Git("config", "remote.origin.uploadpack", ".git/upload-pack"); // the whole path could have spaces

        Assert.Equal(3, ReadOnly(repo).Check("HEAD~1").OldViolations.Count);
        Assert.Single(File.ReadAllLines(script + ".log"));

        repo.Move("A/One.cs", "B/One.cs");
        repo.Write("B/Four.cs", "class Four { }");
        Assert.Contains("B/One.cs", ReadOnly(repo).Check("HEAD").OldViolations.Select(violation => violation.File));
        Assert.Single(File.ReadAllLines(script + ".log"));
    }

    [Fact]
    public void What_is_not_going_to_be_committed_does_not_count()
    {
        using var library = TempGitRepo.WithTwoProjects();
        using var repo = WithRule();
        repo.Git("-c", "protocol.file.allow=always", "submodule", "--quiet", "add", library.Path, "Library");
        repo.Commit("init");

        new DetectiveEngine(new AnalysisOptions { Path = repo.Path }).BugfixHotspots(); // leaves the log of Git for the next analysis
        Assert.Contains(".detective/dotnet/log", repo.Git("status", "--short", "--untracked-files=all"));
        repo.Write("Library/A/One.cs", "class One { int x; }");
        repo.Git("config", "submodule.Library.ignore", "none");
        Assert.Equal(0, ReadOnly(repo).Check("HEAD").ChangedFiles);

        repo.Git("-C", "Library", "-c", "user.name=Test", "-c", "user.email=test@example.com", "commit", "-q", "-a", "-m", "change");
        repo.Git("config", "submodule.Library.ignore", "all"); // keeps it out of 'git diff', but not out of a pull request
        Assert.Equal(1, ReadOnly(repo).Check("HEAD").ChangedFiles);
    }

    /// <summary>Most files of the folder are in Sales now. But there have been others with the same names before.</summary>
    [Fact]
    public void Git_knows_best_where_a_file_went()
    {
        using var repo = WithRule();
        foreach (var name in new[] { "One", "Two", "Three" }) repo.Write($"Orders/{name}.cs", $"class {name}\n{{\n    // Something about {name}\n}}\n");
        repo.Write("Orders/Helper.cs", "class Helper\n{\n    // It should not know the database.\n    Db db;\n}\n");
        repo.Write("Orders/Index.cs", "class Index { Db db; }");
        repo.Write("Orders/Map.cs", "class Map { }");
        repo.Write("Billing/Invoice.cs", "class Invoice { }");
        foreach (var name in new[] { "Helper", "Index" }) repo.Write($"Sales/{name}.cs", $"class Sales{name} {{ }}");
        for (var i = 1; i <= 5; i++) repo.Change("change", ("Sales/Map.cs", $"class SalesMap {{ int x{i}; }}"), ("Sales/MapTests.cs", $"class MapTests {{ int x{i}; }}"));

        repo.Git("mv", "Orders/One.cs", "Orders/Two.cs", "Orders/Three.cs", "Sales");
        repo.Git("mv", "Orders/Helper.cs", "Billing");
        repo.Write("Sales/Helper.cs", "class SalesHelper { Db db; }");
        repo.Git("rm", "-q", "Orders/Index.cs", "Orders/Map.cs");
        repo.Write("Sales/Index.cs", "class SalesIndex { Db db; }"); // has the content of the other one now

        var result = ReadOnly(repo).Check("HEAD");
        Assert.Equal(["Billing/Helper.cs", "Sales/Index.cs"], result.OldViolations.Select(violation => violation.File).Order());
        Assert.Equal("Sales/Helper.cs", Assert.Single(result.NewViolations).File);
        Assert.Empty(result.MissingFiles); // Sales/Map.cs is the same as before, so its tests can be, too
        Assert.Equal(8, result.ChangedFiles);
    }

    /// <summary>Assistants often work next to each other in worktrees of the same repository.</summary>
    [Fact]
    public void Another_repository_in_this_one_counts_once()
    {
        using var repo = TempGitRepo.WithTwoProjects();
        repo.Git("worktree", "add", "-q", "-b", "other", "Trees/other");
        Assert.Equal(1, ReadOnly(repo).Check("HEAD").ChangedFiles);

        // Git cannot add one without any commits. It recognizes the files that somebody moved all the same.
        repo.Git("init", "-q", "Trees/new");
        repo.Write("Trees/new/New.cs", "class New { }");
        repo.Move("A/One.cs", "B/One.cs");
        Assert.Equal(3, ReadOnly(repo).Check("HEAD").ChangedFiles);

        // Somebody takes back what they added by mistake.
        repo.Git("add", "Trees/other");
        repo.Git("commit", "-q", "-m", "add everything");
        repo.Git("rm", "-q", "--cached", "Trees/other");
        Assert.Equal(3, ReadOnly(repo).Check("HEAD").ChangedFiles);
    }

    /// <summary>Not even what hardly anybody would notice: an object without content, or a part of a split index.</summary>
    [Theory]
    [InlineData("false")]
    [InlineData("true")]
    [InlineData("true", true)]
    public void Checking_writes_nothing_into_the_repository(string splitIndex, bool isNewSetting = false)
    {
        using var repo = WithRule();
        if (!isNewSetting) repo.Git("config", "core.splitIndex", splitIndex);
        repo.Git("config", "diff.autoRefreshIndex", "false"); // then every file with a new date counts as changed for Git
        repo.Write("A/One.cs", "class One { Db db; }");
        repo.Write("A/Zero.cs", "class Zero { }");
        repo.Commit("init");
        if (isNewSetting) repo.Git("config", "core.splitIndex", splitIndex); // Git splits the index as soon as it notes something in there
        File.SetLastWriteTimeUtc(Path.Combine(repo.Path, "A/One.cs"), DateTime.UtcNow.AddMinutes(-5)); // such as this date
        foreach (var name in new[] { "Two", "Three", "Four" }) repo.Write($"A/{name}.cs", $"class {name} {{ }}"); // or so many files that it splits it anew
        repo.Move("A/Zero.cs", "B/Zero.cs"); // it only looks at new files if another one is lost
        var before = Files();

        var result = ReadOnly(repo).Check("HEAD");

        Assert.Equal((4, 1), (result.ChangedFiles, result.OldViolations.Count));
        Assert.Equal(before, Files());

        IEnumerable<(string, string)> Files() => Directory.GetFiles(repo.Path, "*", SearchOption.AllDirectories).Order()
            .Select(file => (file, Convert.ToBase64String(File.ReadAllBytes(file)))).ToList();
    }

    [Fact]
    public void Without_a_common_commit_it_says_what_to_do()
    {
        using var repo = TempGitRepo.WithTwoProjects();
        repo.Git("branch", "base");
        repo.Write("A/One.cs", "class One { int x; }");
        repo.Commit("change");
        using var clone = repo.ShallowClone(1);

        Assert.Equal("'other' cannot be compared: fatal: Not a valid object name other.", Error(repo, "other"));
        repo.Git("checkout", "-q", "--orphan", "other");
        repo.Commit("start again");
        Assert.Equal("'base' and the current branch have no commit in common.", Error(repo, "base"));
        Assert.Equal(
            "'base' cannot be compared: fatal: Not a valid object name base. " +
            "This clone is shallow: fetch the whole history, with actions/checkout by 'fetch-depth: 0'.", Error(clone, "base"));

        // Someone who fetched more than the last commit on purpose gets a result, and is told.
        Assert.True(Check(clone, "HEAD").IsHistoryIncomplete);
        Assert.False(Check(repo, "HEAD").IsHistoryIncomplete);

        static string Error(TempGitRepo repo, string branch) =>
            Assert.Throws<InvalidOperationException>(() => Check(repo, branch)).Message;
    }

    /// <summary>A project in which only the code in the folder Data may use the class <c>Db</c>. Nothing is committed yet.</summary>
    private static TempGitRepo WithRule()
    {
        var repo = new TempGitRepo();
        repo.Write("Shop.csproj", "<Project Sdk=\"Microsoft.NET.Sdk\" />");
        repo.Write("Data/Db.cs", "class Db { }");
        repo.Write(".detective/dotnet/config.json", """{ "forbidden": [{ "from": "!Data", "to": "Data" }] }""");
        return repo;
    }

    /// <summary>With an engine that leaves no configuration in the repository, which would be one more new file.</summary>
    private static DetectiveEngine ReadOnly(TempGitRepo repo) => new(new AnalysisOptions { Path = repo.Path, ReadOnly = true });

    private static CheckResult Check(TempGitRepo repo, string branch, params string[] rules)
    {
        var engine = new DetectiveEngine(new AnalysisOptions { Path = repo.Path });
        var config = engine.Config;
        config.Forbidden = rules.Select(Rule).ToList();
        engine.SaveConfig(config);
        return engine.Check(branch);
    }

    private static DependencyRule Rule(string text)
    {
        var folders = text.Split(" -> ");
        return new DependencyRule(folders[0], folders[1]);
    }

    private static List<MissingFile> MissingFiles(string log, params string[] changes) =>
        MissingFilesAnalyzer.Calc(log, Changed(changes), new Config(), Limits.None, exists: _ => true);

    private static Dictionary<string, string> Changed(params string[] files) =>
        files.Select(file => file.Split(" => ")).ToDictionary(names => names[0], names => names[^1]);

    private static IEnumerable<string> Repeat(int times, params string[] files) =>
        Enumerable.Repeat(Commit("change", files), times);
}
