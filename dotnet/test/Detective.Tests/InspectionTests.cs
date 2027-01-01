using Detective.Core;
using Detective.Core.Model;

namespace Detective.Tests;

/// <summary>What somebody should know about files before changing them, and what a lasting engine needs for that.</summary>
public class InspectionTests
{
    [Fact]
    public void Tells_what_the_history_knows_about_a_file()
    {
        using var repo = TempGitRepo.WithTwoProjects(); // 1st commit with both files
        repo.Change("Add a rule", ("A/One.cs", "class One { int Of(bool b) => b ? 1 : 0; }"), ("B/Two.cs", "class Two { int x; }"));
        repo.Change("Fix the rule", ("A/One.cs", "class One { int Of(bool b, bool c) => b && c ? 1 : 0; }"), ("B/Two.cs", "class Two { int y; }"));
        var fix = repo.Git("rev-parse", "HEAD").Trim();
        repo.Write("A/One.cs", "class One\n{\n    int Of(bool b, bool c) => b && c ? 1 : 0;\n}");
        var lastChange = DateTimeOffset.Now.AddDays(1);
        repo.Commit("Change only one", lastChange);

        var result = Engine(repo).Inspect(["A/One.cs"], 1);

        var file = Assert.Single(result.Files);
        Assert.Equal(("A/One.cs", null, "A"), (file.FileName, file.Note, file.Module));
        Assert.Equal((4, 0, 3), (file.Commits, file.LargeCommits, file.Complexity));
        Assert.Equal(("Fix the rule", fix), (Assert.Single(file.Fixes).Message, file.Fixes[0].Commit));
        Assert.Equal((2, 4), (file.Trend!.Rise, file.Trend.Changes.Count));
        Assert.Equal("4 commits on the main line", result.Trends!.DescribePeriod()[..26]);
        Assert.Equal($"{lastChange:s}", $"{file.LastChange:s}");
        var companion = Assert.Single(result.Companions);
        Assert.Equal(("B/Two.cs", "A/One.cs", 3, 4, fix), (companion.FileName, companion.With, companion.Together, companion.Commits, companion.Latest.Hash));
        Assert.Equal(["Fix the rule", "Add a rule", "init"], result.RelatedCommits.Select(commit => commit.Commit.Message));
        Assert.Equal((companion.Latest, 1), (result.RelatedCommits[0].Commit, result.RelatedCommits[0].Common));
    }

    [Fact]
    public void The_working_tree_tells_what_a_file_is_like_now()
    {
        using var repo = TempGitRepo.WithTwoProjects();
        repo.Write("A/One.cs", "class One\n{\n    int Of(bool b) => b ? 1 : 0;\n}");
        repo.Write("app/one.ts", "export const of = (b: boolean) => b ? 1 : 0;");
        repo.Write(".detective/dotnet/config.json", """{ "scopes": ["A"], "filter": { "files": ["**/*.cs", "**/*.ts", "**/*.csproj"] } }""");

        var files = Inspect(repo, "A/One.cs", "app/one.ts", "A/A.csproj");

        Assert.Equal(("A", 2, 1), (files[0].Module, files[0].Complexity, files[0].Commits));
        Assert.Equal((null, 2, 0), (files[1].Module, files[1].Complexity, files[1].Commits)); // not even in git yet
        Assert.Equal(("A", null, 1), (files[2].Module, files[2].Complexity, files[2].Commits)); // it has no complexity
        Assert.Equal([null, "No commits to it are known. If it was renamed just now, ask for its old name, too.", null], files.Select(file => file.Note));
    }

    [Fact]
    public void Names_only_files_that_change_along_again_and_again()
    {
        using var repo = new TempGitRepo();
        var often = Enumerable.Range(10, 12).Select(i => $"A/Often{i}.cs").ToArray();
        string[] seldom = ["A/Seldom1.cs", "A/Seldom2.cs", "A/Seldom3.cs", "A/Seldom4.cs"];
        for (var i = 1; i <= 11; i++) // the first commit adds all files
        {
            var files = new List<string> { "A/Main.cs" };
            if (i <= 5) files.AddRange([.. often, "A/Gone.cs"]);
            if (i <= 3) files.AddRange(seldom);
            if (i <= 2) files.Add("A/Rare.cs");
            repo.Change($"change {i}", files.Select(file => (file, $"class C{i} {{ }}")).ToArray());
        }
        File.Delete(Path.Combine(repo.Path, "A/Gone.cs"));

        // The strongest signs, and no more than anybody wants to look at
        var companions = Companions("A/Main.cs");
        Assert.Equal(often[..10], companions.Select(companion => companion.FileName));
        Assert.All(companions, companion => Assert.Equal((5, 11, "change 5"), (companion.Together, companion.Commits, companion.Latest.Message)));
        Assert.Empty(Companions("A/Rare.cs")); // it always changed with others, but only twice

        // Weaker ones only count as long as there are hardly others.
        foreach (var other in often[1..]) File.Delete(Path.Combine(repo.Path, other));
        companions = Companions("A/Main.cs");
        Assert.Equal([often[0], seldom[0], seldom[1]], companions.Select(companion => companion.FileName));
        Assert.Equal((3, 11), (companions[1].Together, companions[1].Commits));

        // Three times in eleven are enough, but not in twelve.
        repo.Change("change 12", ("A/Main.cs", "class C12 { }"));
        Assert.Equal([often[0]], Companions("A/Main.cs").Select(companion => companion.FileName));

        List<Companion> Companions(string file) => Engine(repo).Inspect([file], 20).Companions;
    }

    /// <summary>Before that, no commit could change both. A share of all commits would hide what belongs together.</summary>
    [Fact]
    public void Only_commits_count_since_the_other_file_was_added()
    {
        using var repo = new TempGitRepo();
        for (var i = 1; i <= 6; i++)
        {
            var files = new List<string> { "A/Main.cs" };
            if (i is 1 or >= 4) files.AddRange(["A/Again.cs", i <= 5 ? "A/Before.cs" : "A/Moved.cs", "A/Old.cs"]);
            if (i >= 4) files.Add("A/New.cs");
            if (i is 1 or 2 or 4 or 5) files.Add("A/Back.cs"); // 5 times together, but only 2 since it is back
            foreach (var file in files) repo.Write(file, $"class C{i} {{ }}\n// what makes the file\n// longer, so that Git\n// finds the new name\n");
            if (i == 2) File.Delete(Path.Combine(repo.Path, "A/Again.cs"));
            if (i == 3) File.Delete(Path.Combine(repo.Path, "A/Back.cs"));
            if (i == 5) repo.Git("mv", "A/Before.cs", "A/Moved.cs"); // that adds no file
            repo.Commit($"change {i}");
        }
        Assert.Equal(["A/Again.cs: 3 of 3", "A/New.cs: 3 of 3", "A/Moved.cs: 4 of 6", "A/Old.cs: 4 of 6"], Companions(repo));

        // In a shallow clone, the first known commit to a file is usually not the one that added it.
        using var clone = repo.ShallowClone(5); // so "change 3" is the first one
        Assert.Equal(["A/Again.cs: 3 of 3", "A/New.cs: 3 of 3", "A/Moved.cs: 3 of 4", "A/Old.cs: 3 of 4"], Companions(clone));

        static IEnumerable<string> Companions(TempGitRepo repo) =>
            Engine(repo).Inspect(["A/Main.cs"], 20).Companions.Select(file => $"{file.FileName}: {file.Together} of {file.Commits}");
    }

    /// <summary>Then the main branch adds all files at once that the other branch added one by one before.</summary>
    [Fact]
    public void A_file_can_be_added_on_two_branches()
    {
        using var repo = new TempGitRepo();
        var start = new DateTimeOffset(2026, 1, 1, 12, 0, 0, TimeSpan.Zero);
        Commit(0, "A/Main.cs");
        repo.Git("branch", "release");
        for (var day = 1; day <= 4; day++) Commit(day, "A/Main.cs", "A/New.cs");
        repo.Git("checkout", "-q", "release");
        repo.Git("merge", "-q", "--squash", "-");
        repo.Commit("all at once", start.AddDays(5));
        repo.Git("checkout", "-q", "-");
        repo.Git("merge", "-q", "--no-edit", "release");
        Commit(6, "A/Main.cs", "A/Other.cs");

        var companion = Assert.Single(Engine(repo).Inspect(["A/Main.cs"], 20).Companions);
        Assert.Equal(("A/New.cs", 5, 6), (companion.FileName, companion.Together, companion.Commits)); // not only the last two

        void Commit(int day, params string[] files)
        {
            foreach (var file in files) repo.Write(file, $"class C{day} {{ }}");
            repo.Commit($"day {day}", start.AddDays(day));
        }
    }

    [Fact]
    public void Only_the_latest_commits_tell_what_changes_along_today()
    {
        using var repo = new TempGitRepo();
        for (var i = 1; i <= 40; i++)
        {
            var files = new List<string> { "A/Main.cs" };
            if (i is 1 or > 30) files.Add("A/Lately.cs");
            if (i <= 18) files.Add("A/Formerly.cs"); // 18 of all 40, but only 8 of the latest 30
            repo.Change($"change {i}", files.Select(file => (file, $"class C{i} {{ }}")).ToArray());
        }

        Assert.Equal(
            [("A/Lately.cs", 10, 30), ("A/Formerly.cs", 8, 30)],
            Engine(repo).Inspect(["A/Main.cs"], 20).Companions.Select(file => (file.FileName, file.Together, file.Commits)));
    }

    [Fact]
    public void Commits_of_many_files_say_little_about_any_two_of_them()
    {
        using var repo = new TempGitRepo();
        for (var i = 1; i <= 3; i++) repo.Change($"tidy up {i}", Enumerable.Range(1, 60).Select(n => ($"A/F{n}.cs", $"class C{i} {{ }}")).ToArray());
        for (var i = 1; i <= 2; i++) repo.Change($"change {i}", ("A/F1.cs", $"class D{i} {{ }}"));
        Assert.Equal([(3, 5), (3, 5), (3, 5)], Companions("A/F1.cs")); // weak signs, so there are only three of them
        Assert.Equal(10, Companions("A/F2.cs").Count); // it did not change without the others

        repo.Change("change 3", ("A/F1.cs", "class D3 { }"));
        Assert.Empty(Companions("A/F1.cs")); // half of the commits would be enough if they were small

        List<(int, int)> Companions(string file) =>
            Engine(repo).Inspect([file], 20).Companions.ConvertAll(companion => (companion.Together, companion.Commits));
    }

    [Fact]
    public void Commits_of_very_many_files_do_not_count()
    {
        using var repo = new TempGitRepo();
        for (var i = 1; i <= 4; i++) // 200 files, and one more in the last commit
            repo.Change($"change {i}", Enumerable.Range(1, i < 4 ? 200 : 201).Select(n => ($"A/F{n}.cs", $"class C{i} {{ }}")).ToArray());
        repo.Change("change 5", ("A/F1.cs", "class C5 { }"), ("A/F201.cs", "class C5 { }"));

        var result = Engine(repo).Inspect(["A/F1.cs", "A/F201.cs"], 20);

        Assert.Equal([(5, 1), (2, 1)], result.Files.Select(file => (file.Commits!.Value, file.LargeCommits)));
        Assert.Equal(["change 5", "change 3", "change 2"], result.RelatedCommits.Select(commit => commit.Commit.Message));
        Assert.Equal((1, 199, 0), (result.RelatedCommits[1].Common, result.RelatedCommits[1].AlsoChanged.Count, result.RelatedCommits[1].AlsoAdded.Count));
        Assert.Empty(Engine(repo).Inspect(["A/F2.cs"], 20).Companions); // the large one would tip the scales
    }

    [Fact]
    public void Everything_that_is_not_excluded_belongs_to_a_change()
    {
        using var repo = new TempGitRepo();
        for (var i = 1; i <= 4; i++)
            repo.Change($"change {i}", ("src/One.cs", $"class One {{ int x{i}; }}"), ("src/page.html", $"<p>{i}</p>"),
                ("texts/de.json", $"{{ \"n\": {i} }}"), ("gen/Out.cs", $"class Out {{ int x{i}; }}"), ("gen/out.json", $"{{ \"n\": {i} }}"));
        repo.Write(".detective/dotnet/config.json", """{ "scopes": ["src"], "filter": { "files": ["**/*.cs", "!gen/**"], "logs": ["change 2"] } }""");

        var result = Engine(repo).Inspect(["src/One.cs"], 20);
        Assert.Equal(3, result.Files.Single().Commits);
        Assert.Equal([("src/page.html", 3), ("texts/de.json", 3)], result.Companions.Select(companion => (companion.FileName, companion.Together)));
        Assert.Equal(["change 4", "change 3", "change 1"], result.RelatedCommits.Select(commit => commit.Commit.Message));
        Assert.Equal(["src/page.html", "texts/de.json"], result.RelatedCommits[0].AlsoChanged);
        Assert.Null(result.Note);

        // So files that are not analyzed can be asked about as well.
        result = Engine(repo).Inspect(["src/page.html"], 20);
        var page = Assert.Single(result.Files);
        Assert.Equal((3, "src", null, null, null), (page.Commits, page.Module, page.Complexity, page.Trend, page.Note));
        Assert.Equal("Complexity, trend, bug fixes and rules are only known for **/*.cs, !gen/**.", result.Note);
        Assert.Equal(["src/One.cs", "texts/de.json"], result.Companions.Select(companion => companion.FileName));
        Assert.Null(result.Trends);

        // The others are in no list, and do not make a commit larger. But whoever asks about one of them gets its history.
        repo.Change("change 5", [("src/One.cs", "class One { }"), .. Enumerable.Range(1, 250).Select(n => ($"gen/F{n}.cs", $"class F{n} {{ }}"))]);
        repo.Change("change 6", ("gen/Out.cs", "class Out { }"), ("gen/New.cs", "class New { }"));
        result = Engine(repo).Inspect(["gen/Out.cs"], 20);
        var generated = Assert.Single(result.Files);
        Assert.Equal((4, 0, null, null, null), (generated.Commits, generated.LargeCommits, generated.Complexity, generated.Trend, generated.Note));
        Assert.Equal([("src/One.cs", 3), ("src/page.html", 3), ("texts/de.json", 3)], result.Companions.Select(companion => (companion.FileName, companion.Together)));
        Assert.Equal(["change 4", "change 3", "change 1"], result.RelatedCommits.Select(commit => commit.Commit.Message));
        result = Engine(repo).Inspect(["src/One.cs"], 20);
        Assert.Equal((4, 0), (result.Files.Single().Commits, result.Files.Single().LargeCommits));
        Assert.Equal((3, 4), (result.Companions[0].Together, result.Companions[0].Commits));
        Assert.Equal(["change 1"], Engine(repo).Inspect(["web/New.cs"], 20).RelatedCommits.Select(commit => commit.Commit.Message)); // the others only added excluded ones
        File.Delete(Path.Combine(repo.Path, "gen/Out.cs"));
        Assert.Equal("It does not exist any more.", Inspect(repo, "gen/Out.cs").Single().Note);
    }

    [Fact]
    public void Several_files_share_a_single_list_with_the_strongest_reason_for_each_other_file()
    {
        using var repo = new TempGitRepo();
        for (var i = 1; i <= 5; i++)
        {
            var files = new List<string> { "A/One.cs", "A/Both.cs" };
            if (i <= 4) files.Add("A/Two.cs"); // so Both changed in all commits of Two as well, but One has more of them
            if (i is 1 or >= 4) files.Add("A/Late.cs"); // 3 of 5 with One, only 2 with Two
            repo.Change($"change {i}", files.Select(file => (file, $"class C{i} {{ }}")).ToArray());
        }

        Assert.Equal(
            [("A/Both.cs", "A/One.cs", 5, 5), ("A/Late.cs", "A/One.cs", 3, 5)], // A/Two.cs changed with One, but is known already
            Engine(repo).Inspect(["A/Two.cs", "A/One.cs"], 20).Companions.Select(file => (file.FileName, file.With, file.Together, file.Commits)));
    }

    [Fact]
    public void Names_the_commits_that_changed_most_of_the_files()
    {
        using var repo = new TempGitRepo();
        repo.Write("A/Gone.cs", "class Gone { }");
        Commit("all three", "One", "Two", "Three", "Often", "Rare");
        File.Delete(Path.Combine(repo.Path, "A/Gone.cs"));
        Commit("two, the older one", "One", "Two", "Often");
        Commit("two", "Two", "Three", "Often", "Rare", "Once");
        Commit("two, but nothing else", "One", "Two");
        Commit("one", "One", "Other");
        Commit("one, but nothing else", "One"); // tells the least, so it only comes after the others
        Commit("none", "Often", "Other");
        Commit("alone", "Alone");
        Commit("alone again", "Alone");

        Assert.Equal(["all three (3): +Often, +Rare", "two, but nothing else (2): ", "two (2): Often, Rare, +Once"], Commits("One", "Two", "Three"));
        Assert.Equal(["one (1): +Other", "two, but nothing else (1): Two", "two, the older one (1): Two, Often"], Commits("One"));
        Assert.Equal(["none (1): Often", "one (1): One"], Commits("Other")); // the others have nothing to do with it
        Assert.Equal(["alone again (1): ", "alone (1): "], Commits("Alone"));

        // Another commit with all of the files is a stronger sign than two with one of them.
        Commit("all again", "One", "Two", "Three", "Rare", "Zone", "Zoo");
        foreach (var file in new[] { "One", "Two" }) Commit("Zone and " + file, file, "Zone");
        Commit("all and both", "One", "Two", "Three", "Zone", "Zoo");
        Assert.Equal("all and both (3): Zone, Zoo", Commits("One", "Two", "Three").First());
        Commit("all and Zoo", "One", "Two", "Three", "Zoo");
        Assert.Equal("all and both (3): Zoo, Zone", Commits("One", "Two", "Three").ElementAt(1));

        void Commit(string message, params string[] files) =>
            repo.Change(message, files.Select(file => ($"A/{file}.cs", $"class {file} {{ /* {message} */ }}")).ToArray());

        IEnumerable<string> Commits(params string[] files) =>
            Engine(repo).Inspect(files.Select(file => $"A/{file}.cs"), 20).RelatedCommits.Select(commit =>
                $"{commit.Commit.Message} ({commit.Common}): {string.Join(", ", [.. Names(commit.AlsoChanged), .. Names(commit.AlsoAdded).Select(name => "+" + name)])}");

        static IEnumerable<string?> Names(List<string> files) => files.Select(Path.GetFileNameWithoutExtension);
    }

    /// <summary>It has no commits yet, but others have added similar files before.</summary>
    [Fact]
    public void Tells_what_belonged_to_similar_files_when_they_were_new()
    {
        using var repo = new TempGitRepo();
        Commit("init", "app/app.ts", "app/routes.ts", "app/orders/old/old.ts", "api/Api.cs", "LICENSE");
        Commit("add users", "app/users/users.ts", "app/users/users.html", "app/routes.ts");
        Commit("add orders", "app/orders/orders.ts", "app/routes.ts", "app/menu.html");
        Commit("change orders", "app/orders/orders.ts", "app/routes.ts");
        Commit("add an endpoint", "api/v1/Orders.cs", "api/Api.cs", "app/routes.ts");
        Commit("add a service", "services/orders/Dockerfile", "services/orders/a.sh", "services/compose.yml");
        Commit("add pages", "pages/a-list.page.ts", "pages/b-list.service.ts", "pages/users.page.ts", "pages/index.html");
        Commit("generate very many", [.. Enumerable.Range(1, 200).Select(i => $"app/gen/gen{i}.ts"), "app/orders/gen.ts", "app/routes.ts"]);

        // The same folder tells the most, then the nearest one above it with everything in it.
        Assert.Equal(["add orders (1): app/routes.ts, +app/orders/orders.ts, +app/menu.html"], Commits("app/orders/detail.ts"));
        Assert.Equal(["init (1)"], Commits("app/config.ts").Select(commit => commit.Split(':')[0]));
        Assert.Equal(["add orders (1)", "add users (1)", "init (1)"], Commits("app/invoices/invoices.ts").Select(commit => commit.Split(':')[0]));
        Assert.Equal(["add orders (1)", "add users (1)", "init (1)"], Commits("app/gen/more.ts").Select(commit => commit.Split(':')[0]));
        Assert.Equal(["add users (1)"], Commits("app/users/form.html").Select(commit => commit.Split(':')[0]));
        Assert.Equal(["add pages (1)", "add orders (1)", "add users (1)"], Commits("web/page.html").Select(commit => commit.Split(':')[0]));
        Assert.Empty(Commits("app/orders/orders.css"));
        // A file without an extension is similar to those of the same name, and a new folder is similar to nothing.
        Assert.Equal(["add a service (1): +services/orders/Dockerfile, +services/compose.yml, +services/orders/a.sh"], Commits("services/users/Dockerfile"));
        Assert.Empty(Commits("services/users"));

        // The files whose names end alike are the best models.
        Assert.Equal(["add pages (1): +pages/users.page.ts, +pages/a-list.page.ts, +pages/b-list.service.ts, +pages/index.html"], Commits("pages/orders.page.ts"));
        Assert.Equal(["add pages (2): +pages/b-list.service.ts, +pages/users.page.ts, +pages/a-list.page.ts, +pages/index.html"],
            Commits("pages/orders.page.ts", "pages/orders.service.ts"));

        // Together with a file that has commits, the one that has to do with both of them comes first.
        Assert.Equal("add an endpoint (2): app/routes.ts, +api/v1/Orders.cs", Commits("api/Api.cs", "api/v1/Users.cs").First());
        // A folder can have been empty until now, and a file can already be there without a commit.
        repo.Write("app/orders/detail.ts", "export const x = 1;");
        Assert.Equal(["add orders (1): app/routes.ts, +app/orders/orders.ts, +app/menu.html"], Commits("app/orders/detail.ts"));

        // Files that the configuration excludes only help whoever adds another one of them.
        repo.Write(".detective/dotnet/config.json", """{ "scopes": ["app"], "filter": { "files": ["**/*.ts", "!**/*.page.ts", "!**/*.html"] } }""");
        Assert.Equal(["add pages (1): +pages/b-list.service.ts"], Commits("pages/orders.page.ts"));
        Assert.Equal(["add pages (1)", "add orders (1)", "add users (1)"], Commits("web/page.html").Select(commit => commit.Split(':')[0]));
        repo.Write(".detective/dotnet/config.json", """{ "scopes": ["app"], "filter": { "files": ["**/*.ts", "!pages/**"] } }""");
        Assert.Equal(["add orders (1)", "add users (1)"], Commits("web/page.html").Select(commit => commit.Split(':')[0]));

        void Commit(string message, params string[] files) => repo.Change(message, files.Select(file => (file, $"// {message}")).ToArray());

        IEnumerable<string> Commits(params string[] files) =>
            Engine(repo).Inspect(files, 20).RelatedCommits.Select(commit =>
                $"{commit.Commit.Message} ({commit.Common}): {string.Join(", ", [.. commit.AlsoChanged, .. commit.AlsoAdded.Select(name => "+" + name)])}");
    }

    /// <summary>One was deleted, and the other one is called like that since then.</summary>
    [Fact]
    public void Names_a_file_only_once_if_two_had_its_name()
    {
        using var repo = new TempGitRepo();
        repo.Change("init", ("A/Main.cs", "class Main { }"), ("A/One.cs", "class One { }"), ("A/Two.cs", "class Two { }"));
        File.Delete(Path.Combine(repo.Path, "A/Two.cs"));
        repo.Commit("delete");
        repo.Git("mv", "A/One.cs", "A/Two.cs");
        repo.Commit("rename");

        Assert.Equal(["A/Two.cs"], Engine(repo).Inspect(["A/Main.cs"], 20).RelatedCommits.Single().AlsoAdded);
    }

    /// <summary>To Git, it is a new file then, and its history starts again.</summary>
    [Fact]
    public void Names_the_file_that_was_probably_moved_and_changed_at_the_same_time()
    {
        using var repo = TempGitRepo.WithTwoProjects();
        repo.Write("B/Name.cs", "class Name { }");
        repo.Write("A/Other.cs", "class Other { }");
        repo.Write("B/NotOne.cs", "class NotOne { }");
        repo.Commit("more files");
        File.Delete(Path.Combine(repo.Path, "A/One.cs"));
        File.Delete(Path.Combine(repo.Path, "B/Name.cs"));
        File.Delete(Path.Combine(repo.Path, "A/Other.cs"));
        File.Delete(Path.Combine(repo.Path, "B/NotOne.cs"));
        repo.Write("C/One.cs", "namespace C;\n\npublic interface IOne\n{\n    void Something();\n}");
        repo.Write("C/MyOther.cs", "namespace C;\n\npublic interface IOther\n{\n    void Something(int a);\n}");
        repo.Commit("move");
        repo.Change("change", ("C/One.cs", "namespace C;\n\npublic interface IOne\n{\n    void Anything();\n}"));

        Assert.Equal("It may have been moved: the commit that added it deleted 'A/One.cs'. Ask for that, too.", Note("C/One.cs"));
        Assert.Null(Note("C/MyOther.cs"));
        Assert.Null(Note("B/Two.cs"));
        Assert.Equal((2, "It does not exist any more."), (Inspect(repo, "A/One.cs").Single().Commits, Note("A/One.cs")));
        repo.Git("mv", "C/One.cs", "C/First.cs");
        repo.Commit("rename");
        Assert.Equal("It may have been moved: the commit that added it deleted 'A/One.cs'. Ask for that, too.", Note("C/First.cs"));

        // Which one of several it was, nobody knows.
        repo.Change("add", ("A/Two.cs", "class Two { }"));
        File.Delete(Path.Combine(repo.Path, "A/Two.cs"));
        File.Delete(Path.Combine(repo.Path, "B/Two.cs"));
        repo.Write("C/Two.cs", "namespace C;\n\npublic interface ITwo\n{\n    void Something(string b);\n}");
        repo.Commit("move both");
        Assert.Null(Note("C/Two.cs"));

        // The first commit that counts is not always the one that added the file.
        repo.Write(".detective/dotnet/config.json", """{ "scopes": ["C"], "filter": { "files": ["**/*.cs"], "logs": ["generated"] } }""");
        repo.Change("generated", ("C/Same.cs", "class Same { }"), ("D/Same.cs", "class Same { /* something else */ }"));
        File.Delete(Path.Combine(repo.Path, "D/Same.cs"));
        repo.Change("drop one", ("C/Same.cs", "class Same { int x; }"));
        Assert.Null(Note("C/Same.cs"));

        // The old name can also be the end of the new one.
        Directory.CreateDirectory(Path.Combine(repo.Path, "New"));
        repo.Git("mv", "C", "New/C");
        Assert.Equal(
            [("C/First.cs", 3, "It does not exist any more."), ("New/C/First.cs", 0, "There is no 'C/First.cs', but the path of this file ends like that. " +
                "No commits to it are known. If it was renamed just now, ask for its old name, too.")],
            Inspect(repo, "C/First.cs").Select(file => (file.FileName, file.Commits!.Value, file.Note)));

        string? Note(string path) => Inspect(repo, path).Single().Note;
    }

    [Theory]
    [InlineData("A/One.cs")]
    [InlineData("./A/One.cs")]
    [InlineData("A/../A//One.cs")]
    [InlineData("A\\One.cs")]
    [InlineData("a/one.CS")]
    [InlineData("{repo}/A/One.cs")]
    [InlineData("One.cs", "There is no 'One.cs', but the path of this file ends like that.")]
    [InlineData("one.cs", "There is no 'one.cs', but the path of this file ends like that.")]
    public void Finds_the_file_somebody_means(string path, string? note = null)
    {
        using var repo = TempGitRepo.WithTwoProjects();
        repo.Write("B/NotOne.cs", "class NotOne { }");
        repo.Commit("another one");

        var file = Inspect(repo, path.Replace("{repo}", Engine(repo).RepoPath), "A/One.cs").Single(); // the same file twice
        Assert.Equal(("A/One.cs", note, 1), (file.FileName, file.Note, file.Commits));
    }

    [Fact]
    public void Says_why_nothing_is_known_about_a_file()
    {
        using var repo = TempGitRepo.WithTwoProjects();
        repo.Write(".gitignore", "*.g.cs");
        repo.Write("A/Name.cs", "class Name { }");
        repo.Write("B/Name.cs", "class Name { }");
        repo.Commit("more files");
        repo.Write("A/One.g.cs", "class Generated { }");
        using var library = TempGitRepo.WithTwoProjects();
        repo.Git("-c", "protocol.file.allow=always", "submodule", "--quiet", "add", library.Path, "libs/library");
        var root = Engine(repo).RepoPath;
        const string notInGit = "It is not in git here: it is ignored, behind a link, part of a submodule, or a folder without files.";

        Assert.Equal($"It is not in the repository {root}. Use a path relative to that folder.", Note("../One.cs"));
        Assert.Equal($"It is not in the repository {root}. Use a path relative to that folder.", Note(".."));
        Assert.Equal($"It is not in the repository {root}. Use a path relative to that folder.", Note(Path.GetPathRoot(root)!));
        Assert.Equal($"It is not in the repository {root}. Use a path relative to that folder.", Note(root + "-old/A/One.cs"));
        Assert.Equal("It does not exist (yet).", Note("A/New.cs"));
        foreach (var folder in new[] { "A/New", "A.Tests", "libs/Shop.Orders/" })
            Assert.Equal("It does not exist (yet). If it is going to be a folder, name the files that you will add to it.", Note(folder));
        Assert.Equal(notInGit, Note("A/One.g.cs"));
        Assert.Equal(notInGit, Note("libs/library/A/One.cs"));
        Assert.Equal(notInGit, Note("libs/library"));
        repo.Git("submodule", "--quiet", "deinit", "--force", "libs/library"); // as in a clone that did not fetch it
        Assert.Equal(notInGit, Note("libs/library"));
        Directory.CreateDirectory(Path.Combine(repo.Path, "A/Model/Empty"));
        Assert.Equal("It is an empty folder. Name the files that you will add to it.", Note("A/Model/Empty"));
        Assert.Equal(notInGit, Note("A/Model"));
        repo.Write("A/Generated/Two.g.cs", "class Generated { }");
        Assert.Equal(notInGit, Note("A/Generated"));
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(Path.Combine(repo.Path, "A/Generated"), UnixFileMode.None);
            Assert.Equal(notInGit, Note("A/Generated")); // nobody but an administrator can see whether it is empty
            File.SetUnixFileMode(Path.Combine(repo.Path, "A/Generated"), UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
        Assert.Equal("It could be one of these: A/Name.cs, B/Name.cs.", Note("Name.cs"));
        for (var i = 10; i < 20; i++) repo.Write($"C/{i}/Name.cs", "class Name { }");
        Assert.EndsWith("C/16/Name.cs, C/17/Name.cs and 2 more.", Note("Name.cs"));
        Assert.Null(Note("A/A.csproj"));

        // The others are known all the same.
        var files = Inspect(repo, "A/New.cs", "../One.cs", "B/Two.cs");
        Assert.Equal([("A/New.cs", null, "A"), ("../One.cs", null, null), ("B/Two.cs", 1, "B")], files.Select(file => (file.FileName, file.Commits, file.Module)));

        string? Note(string path) => Inspect(repo, path).Single().Note;
    }

    /// <summary>They can lead out of the repository, or to something that never ends.</summary>
    [Fact]
    public void Does_not_look_at_what_a_link_leads_to()
    {
        if (OperatingSystem.IsWindows()) return; // only lets administrators create links
        using var other = TempGitRepo.WithTwoProjects();
        using var repo = TempGitRepo.WithTwoProjects();
        File.CreateSymbolicLink(Path.Combine(repo.Path, "A/Link.cs"), Path.Combine(other.Path, "A/One.cs"));
        File.CreateSymbolicLink(Path.Combine(repo.Path, "A/Folder"), other.Path);
        repo.Commit("add two links");

        var link = Inspect(repo, "A/Link.cs").Single();
        Assert.Equal((1, null, "It is a link. Ask about what it leads to."), (link.Commits, link.Complexity, link.Note));
        Assert.Equal((1, link.Note), (Inspect(repo, "A/Folder").Single().Commits, Inspect(repo, "A/Folder").Single().Note));
        Assert.Equal(["A/Folder"], Engine(repo).Inspect(["A/Link.cs"], 1).RelatedCommits.Single().AlsoAdded); // it is still there
        Assert.Equal(["A/One.cs", "B/Two.cs"], Engine(repo).Hotspots(new HotspotCriteria { MinScore = 0 }).Hotspots.Select(file => file.FileName).Order());
    }

    /// <summary>To Git, the files of the folder are gone then, although there can be others of the same name.</summary>
    [Theory]
    [InlineData("B")]
    [InlineData("B/Sub")]
    public void Does_not_look_into_a_folder_that_was_replaced_by_a_link(string folder)
    {
        if (OperatingSystem.IsWindows()) return; // only lets administrators create links
        using var other = TempGitRepo.WithTwoProjects();
        other.Write("B/Sub/Deep/Three.cs", "class Three { }");
        using var repo = TempGitRepo.WithTwoProjects();
        for (var i = 1; i <= 3; i++) repo.Change($"Fix {i}", ("B/Sub/Deep/Three.cs", $"class Three {{ int x{i}; }}"), ("A/One.cs", $"class One {{ int x{i}; }}"));
        Assert.Equal((3, 1, null), Three());
        Assert.Equal(["A/One.cs", "B/Sub/Deep/Three.cs", "B/Two.cs"], Hotspots());
        Assert.Equal(["A/One.cs", "B/Sub/Deep/Three.cs"], Engine(repo).BugfixHotspots().Select(file => file.FileName).Order());

        Directory.Delete(Path.Combine(repo.Path, folder), recursive: true);
        Directory.CreateSymbolicLink(Path.Combine(repo.Path, folder), Path.Combine(other.Path, folder));

        Assert.Equal((3, null, "It is not in git here: it is ignored, behind a link, part of a submodule, or a folder without files."), Three());
        Assert.Equal(folder == "B" ? ["A/One.cs"] : ["A/One.cs", "B/Two.cs"], Hotspots());
        Assert.Equal(["A/One.cs"], Engine(repo).BugfixHotspots().Select(file => file.FileName));
        Assert.Empty(Engine(repo).Inspect(["A/One.cs"], 1).Companions);

        (int?, int?, string?) Three() => Inspect(repo, "B/Sub/Deep/Three.cs").Single() is var file ? (file.Commits, file.Complexity, file.Note) : default;
        IEnumerable<string> Hotspots() => Engine(repo).Hotspots(new HotspotCriteria { MinScore = 0 }).Hotspots.Select(file => file.FileName).Order();
    }

    /// <summary>Somebody can tell Git not to look at a file, for example to work with another version of it.</summary>
    [Fact]
    public void Does_not_measure_another_file_in_its_place()
    {
        if (OperatingSystem.IsWindows()) return; // only lets administrators create links
        using var other = TempGitRepo.WithTwoProjects();
        using var repo = TempGitRepo.WithTwoProjects();
        repo.Git("update-index", "--skip-worktree", "B/Two.cs", "B/B.csproj");
        Directory.Delete(Path.Combine(repo.Path, "B"), recursive: true);
        Directory.CreateSymbolicLink(Path.Combine(repo.Path, "B"), Path.Combine(other.Path, "B"));

        Assert.Equal((1, null), Inspect(repo, "B/Two.cs").Select(file => (file.Commits, file.Complexity)).Single());
        Assert.Equal(["A/One.cs"], Engine(repo).Hotspots(new HotspotCriteria { MinScore = 0 }).Hotspots.Select(file => file.FileName));
        repo.Write(".detective/dotnet/config.json", """{ "forbidden": [{ "from": "A", "to": "B" }] }""");
        Assert.True(Engine(repo).Check("HEAD").IsCodeIncomplete); // the rule is about code that nobody can analyze here
    }

    /// <summary>On Linux, that happens when somebody unpacks an archive from Windows there.</summary>
    [Fact]
    public void A_name_can_hold_a_backslash()
    {
        if (OperatingSystem.IsWindows()) return; // there, it separates folders
        using var repo = TempGitRepo.WithTwoProjects();
        repo.Change("unpack", ("A\\One.cs", "class Other { }"), ("\\Root.cs", "class Root { }"));
        repo.Write("New\\One.cs", "class New { }");

        Assert.Equal(
            [("A\\One.cs", 1), ("\\Root.cs", 1), ("New\\One.cs", 0), ("B/Two.cs", 1)],
            Inspect(repo, "A\\One.cs", "\\Root.cs", "./New\\One.cs", "B\\Two.cs").Select(file => (file.FileName, file.Commits!.Value)));

        repo.Git("rm", "-q", "*\\\\*"); // to Git, this is a pattern
        Assert.Equal(
            [("A/One.cs", null), ("\\Root.cs", "It does not exist any more.")], // the first one is also how Windows writes another file
            Inspect(repo, "A\\One.cs", "\\Root.cs").Select(file => (file.FileName, file.Note)));
    }

    [Fact]
    public void A_file_can_have_the_name_of_a_commit()
    {
        using var repo = TempGitRepo.WithTwoProjects();
        repo.Change("Fix it", ("HEAD", "a file"), ("A/One.cs", "class One { int x; }"));
        using var clone = repo.ShallowClone(2);
        using var shallow = repo.ShallowClone(1);

        foreach (var (each, commits) in new[] { (repo, 2), (clone, 2), (shallow, 1) })
        {
            Assert.Equal($"{commits}", Engine(each).CommitCount());
            Assert.Equal(each == shallow ? 0 : 2, Inspect(each, "A/One.cs").Single().Commits);
            Assert.Equal(1, Engine(each).TrendsOfAllFiles().Files.Count(file => file.FileName == "A/One.cs"));
            Assert.Empty(Engine(each).Check("HEAD").MissingFiles);
        }
    }

    /// <summary>They can still be there: generated code that is ignored by now, or what has become a repository of its own.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Only_suggests_files_that_are_still_in_git(bool isSubmodule)
    {
        using var library = new TempGitRepo();
        library.Change("init", ("Two.cs", "class Two { int x; }"), ("B.csproj", "<Project />"));
        using var repo = TempGitRepo.WithTwoProjects();
        for (var i = 1; i <= 5; i++) repo.Change($"Fix {i}", ("A/One.cs", $"class One {{ int x{i}; }}"), ("B/Two.cs", $"class Two {{ int x{i}; }}"));
        repo.Write("A/One.cs", "class One { int x; }");
        Assert.Equal(["A/One.cs", "B/Two.cs", "A/One.cs", "B/Two.cs", "A/One.cs - B/Two.cs", "B/Two.cs"], Suggestions());

        repo.Git("rm", "-r", "-q", "--cached", "B");
        if (!isSubmodule) repo.Write(".gitignore", "B/");
        else
        {
            Directory.Delete(Path.Combine(repo.Path, "B"), recursive: true);
            repo.Git("-c", "protocol.file.allow=always", "submodule", "--quiet", "add", library.Path, "B");
        }
        repo.Commit("B is not ours any more");
        repo.Write("A/One.cs", "class One { int y; }");

        Assert.True(File.Exists(Path.Combine(repo.Path, "B/Two.cs")));
        Assert.Equal(["A/One.cs", "A/One.cs"], Suggestions());

        IEnumerable<string> Suggestions()
        {
            var engine = Engine(repo);
            return engine.Hotspots(new HotspotCriteria { MinScore = 0 }).Hotspots.Select(file => file.FileName).Order()
                .Concat(engine.BugfixHotspots().Select(file => file.FileName).Order())
                .Concat(engine.HiddenCoupling().Select(pair => $"{pair.FileA} - {pair.FileB}"))
                .Concat(engine.Check("HEAD").MissingFiles.Select(file => file.File)).ToList();
        }
    }

    /// <summary>Whoever has a worktree for each branch often keeps them in a folder that is a bare repository itself.</summary>
    [Fact]
    public void A_bare_repository_has_a_history_but_no_files()
    {
        using var repo = TempGitRepo.WithTwoProjects();
        for (var i = 1; i <= 5; i++) repo.Change($"Fix {i}", ("A/One.cs", $"class One {{ int x{i}; }}"), ("B/Two.cs", $"class Two {{ int x{i}; }}"));
        repo.Git("config", "core.bare", "true");
        repo.Git("worktree", "add", "-q", "-b", "other", "other");
        Assert.Equal((2, 2, 1), Count(repo.Path)); // it was a usual one before

        foreach (var folder in new[] { "A", "B" }) Directory.Delete(Path.Combine(repo.Path, folder), recursive: true);
        Assert.Equal((0, 0, 0), Count(repo.Path));
        var error = Assert.Throws<InvalidOperationException>(() => Engine(repo).Check("HEAD")).Message;
        Assert.EndsWith("is a bare repository without any files. Start Detective in one of its worktrees, which 'git worktree list' shows.", error);

        Assert.Equal((2, 2, 1), Count(Path.Combine(repo.Path, "other")));
        Assert.Equal(1, new DetectiveEngine(new AnalysisOptions { Path = Path.Combine(repo.Path, "other") }).Check("HEAD").ChangedFiles); // the configuration

        static (int, int, int) Count(string path)
        {
            var engine = new DetectiveEngine(new AnalysisOptions { Path = path });
            return (engine.Hotspots(new HotspotCriteria { MinScore = 0 }).Hotspots.Count, engine.BugfixHotspots().Count, engine.HiddenCoupling().Count);
        }
    }

    [Fact]
    public void A_file_that_cannot_be_read_does_not_hide_the_others()
    {
        using var repo = TempGitRepo.WithTwoProjects();
        var engine = Engine(repo);
        engine.Hotspots(new HotspotCriteria()); // or it would be the first one to read it
        using var _ = new FileStream(Path.Combine(repo.Path, "A/One.cs"), FileMode.Open, FileAccess.ReadWrite, FileShare.None);

        Assert.Equal([(1, null), (1, 1)], engine.Inspect(["A/One.cs", "B/Two.cs"], 20).Files.Select(file => (file.Commits, file.Complexity)));
    }

    [Fact]
    public void A_folder_stands_for_the_files_in_it()
    {
        using var repo = TempGitRepo.WithTwoProjects();
        repo.Write(".gitignore", "*.g.cs");
        repo.Write("A/One.g.cs", "class Generated { }");
        repo.Write("A/Sub/New.cs", "class New { }");
        repo.Write("AB/Another.cs", "class Another { }");
        File.Delete(Path.Combine(repo.Path, "B/Two.cs"));
        var engine = new DetectiveEngine(new AnalysisOptions { Path = repo.Path, ReadOnly = true }); // or there is a configuration, too

        Assert.Equal(["A/A.csproj", "A/One.cs", "A/Sub/New.cs"], Names("A"));
        Assert.Equal(["A/A.csproj", "A/One.cs", "A/Sub/New.cs", "B/B.csproj"], Names("A/", "A/One.cs", "B"));
        Assert.Equal([".gitignore", "A/A.csproj", "A/One.cs", "A/Sub/New.cs", "AB/Another.cs", "B/B.csproj"], Names("."));

        // That can be more than anyone wants to read.
        Assert.Equal(3, engine.Inspect(["A"], 3).Files.Count);
        Assert.Equal("These are 3 files, 3 of them in 'A'. Ask about 2 at most.", Refusal("A"));
        Assert.Equal("These are 4 files, 3 of them in 'A'. Ask about 2 at most.", Refusal("B", "A"));
        Assert.Equal("These are 3 files. Ask about 2 at most.", Refusal("A/One.cs", "A/A.csproj", "B/B.csproj"));

        // Git still has the file whose place somebody gave to a folder.
        File.Delete(Path.Combine(repo.Path, "A/One.cs"));
        repo.Write("A/One.cs/Part.cs", "class Part { }");
        Assert.Equal(["A/One.cs/Part.cs"], Names("A/One.cs"));

        IEnumerable<string> Names(params string[] paths) => engine.Inspect(paths, 20).Files.Select(file => file.FileName);
        string Refusal(params string[] paths) => Assert.Throws<ArgumentException>(() => engine.Inspect(paths, 2)).Message;
    }

    [Fact]
    public void Tells_the_rules_for_a_file_that_is_yet_to_be_written()
    {
        using var repo = TempGitRepo.WithTwoProjects();
        repo.Write("C/Three.cs", "class Three { }");
        repo.Write(".detective/dotnet/config.json", """
            { "forbidden": [{ "from": "A", "to": "{B,C}" }, { "from": "!C", "to": "C" }, { "from": "B", "to": "D" }] }
            """);

        Assert.Equal(["A -> {B,C}", "!C -> C"], Rules("A/New.cs"));
        Assert.Equal(["A -> {B,C}", "!C -> C"], Rules("A/One.cs"));
        Assert.Equal(["!C -> C"], Rules("B/Two.cs")); // there is nothing in D
        Assert.Empty(Rules("C/Three.cs"));
        Assert.Empty(Rules("A/A.csproj")); // nobody knows what it uses

        IEnumerable<string> Rules(string file) => Inspect(repo, file).Single().Rules.Select(rule => rule.ToString());
    }

    /// <summary>To Git, a renamed file is another one until the next commit, and it has all of its commits under the old name.</summary>
    [Fact]
    public void A_file_that_was_just_renamed_has_its_history_under_the_old_name()
    {
        using var repo = TempGitRepo.WithTwoProjects();
        for (var i = 1; i <= 3; i++) repo.Change($"fix {i}", ("A/One.cs", $"class One {{ int x{i}; }}"), ("B/Two.cs", $"class Two {{ int x{i}; }}"));
        repo.Git("mv", "A/One.cs", "A/Uno.cs");

        var file = Inspect(repo, "A/Uno.cs").Single();
        Assert.Equal((0, "No commits to it are known. If it was renamed just now, ask for its old name, too."), (file.Commits, file.Note));

        var result = Engine(repo).Inspect(["A/One.cs"], 1);
        file = result.Files.Single();
        Assert.Equal((4, 3, null, "It does not exist any more."), (file.Commits, file.Fixes.Count, file.Complexity, file.Note));
        Assert.Equal("B/Two.cs", result.Companions.Single().FileName);

        repo.Commit("rename");
        file = Inspect(repo, "A/Uno.cs").Single();
        Assert.Equal((5, 3, 1, null), (file.Commits, file.Fixes.Count, file.Complexity, file.Note));
    }

    [Fact]
    public void Names_files_that_a_sparse_checkout_leaves_out()
    {
        using var repo = TempGitRepo.WithTwoProjects();
        for (var i = 1; i <= 5; i++) repo.Change($"fix {i}", ("A/One.cs", $"class One {{ int x{i}; }}"), ("B/Two.cs", $"class Two {{ int x{i}; }}"));
        repo.Git("sparse-checkout", "set", "A");
        Assert.False(File.Exists(Path.Combine(repo.Path, "B/Two.cs")));

        var result = Engine(repo).Inspect(["A/One.cs"], 1);
        Assert.Equal("B/Two.cs", result.Companions.Single().FileName);
        var file = Inspect(repo, "B/Two.cs").Single();
        const string note = "Git still has it, but it cannot be read here: this may be a sparse checkout.";
        Assert.Equal((6, 5, null, note), (file.Commits, file.Fixes.Count, file.Complexity, file.Note));

        repo.Write("A/One.cs", "class One { }");
        Assert.Equal("B/Two.cs", Engine(repo).Check("HEAD").MissingFiles.Single().File);

        // Git does not notice that this one is gone.
        repo.Git("update-index", "--assume-unchanged", "A/A.csproj");
        File.Delete(Path.Combine(repo.Path, "A/A.csproj"));
        Assert.Equal(note, Inspect(repo, "A/A.csproj").Single().Note);
    }

    [Theory]
    [InlineData("Api/Orders.cs", "Api/Orders.cs", "It does not exist (yet).", "Api -> Data")] // not the one below
    [InlineData("legacy/api/orders.cs", "legacy/Api/Orders.cs", null)]
    [InlineData("Orders.cs", "legacy/Api/Orders.cs", "There is no 'Orders.cs', but the path of this file ends like that.")]
    [InlineData("Billing/Invoice.cs", "src/Billing/Invoice.cs", "There is no 'Billing/Invoice.cs', but the path of this file ends like that.")]
    [InlineData("Billing/Orders.cs", "Billing/Orders.cs", "It does not exist (yet).")]
    public void Tells_a_new_file_from_an_existing_one_in_another_folder(string path, string fileName, string? note, params string[] rules)
    {
        using var repo = new TempGitRepo();
        repo.Change("init", ("Api/Users.cs", "class Users { }"), ("Data/Db.cs", "class Db { }"), ("legacy/Api/Orders.cs", "class Orders { }"),
            ("src/Billing/Invoice.cs", "class Invoice { }"));
        repo.Write(".detective/dotnet/config.json", """{ "forbidden": [{ "from": "Api", "to": "Data" }] }""");

        var file = Inspect(repo, path).Single();

        Assert.Equal((fileName, note), (file.FileName, file.Note));
        Assert.Equal(rules, file.Rules.Select(rule => rule.ToString()));
    }

    [Theory]
    [InlineData("", "")]
    [InlineData(null, "")]
    [InlineData(".", "")]
    [InlineData("src/Shop.Api", "src/Shop.Api/**")]
    [InlineData("src\\Shop.Api\\", "src/Shop.Api/**")]
    [InlineData("{repo}/src/Shop.Api", "src/Shop.Api/**")]
    [InlineData("shop.api", "src/Shop.Api/**")]
    [InlineData("src/Shop.Api/Orders", "src/Shop.Api/Orders/**")]
    [InlineData("SRC/shop.api/orders", "src/Shop.Api/Orders/**")]
    [InlineData("src", "src/**")]
    [InlineData("Api", "There is no module or folder 'Api'. The modules are: lib/Common, src/Common, src/Shop.Api")]
    [InlineData("Common", "There is no single module or folder 'Common'. The modules are: lib/Common, src/Common, src/Shop.Api")]
    [InlineData("..", "There is no module or folder '..'. The modules are: lib/Common, src/Common, src/Shop.Api")]
    [InlineData("src/Common", "There is nothing to analyze in 'src/Common': 'filter.files' in the configuration only covers **/*.cs, !**/obj/**, !**/bin/**.")]
    [InlineData("src/Shop.Api/docs", "There is nothing to analyze in 'src/Shop.Api/docs': 'filter.files' in the configuration only covers **/*.cs, !**/obj/**, !**/bin/**.")]
    public void Finds_the_folder_somebody_means(string? name, string expected)
    {
        using var repo = RepoWithThreeModules();
        var engine = Engine(repo);

        Assert.Equal(expected, Answer(() => engine.FindFolder(name?.Replace("{repo}", engine.RepoPath))));
    }

    /// <summary>On a Mac or Windows, both ways to write it lead there. Git and the configuration only know one.</summary>
    [Fact]
    public void A_folder_can_be_written_with_other_upper_and_lower_case_letters()
    {
        using var repo = TempGitRepo.WithTwoProjects();
        repo.Change("more", ("A/Deleted.cs", "class Deleted { }"));
        File.Delete(Path.Combine(repo.Path, "A/Deleted.cs")); // is not there by either name
        repo.Write(".detective/dotnet/config.json", """{ "forbidden": [{ "from": "A", "to": "B" }] }""");
        if (OperatingSystem.IsLinux())
        {
            repo.Write(".git/info/exclude", "a");
            repo.Write("a/One.cs", "class Built { }");
            repo.Write("a/Sub/Built.cs", "class Built { }");
            var other = Inspect(repo, "a/Sub/New.cs").Single(); // here, that is another folder, even if some names are the same
            Assert.Equal(("a/Sub/New.cs", null), (other.FileName, other.Module));

            Directory.Delete(Path.Combine(repo.Path, "a"), recursive: true);
            Directory.CreateSymbolicLink(Path.Combine(repo.Path, "a"), "A"); // now it is like there
        }

        var file = Inspect(repo, "a/Sub/New.cs").Single();
        Assert.Equal(("A/Sub/New.cs", "A", 1), (file.FileName, file.Module, file.Rules.Count));
        Assert.Equal(["A/A.csproj", "A/One.cs"], Inspect(repo, "a").Select(other => other.FileName));
    }

    /// <summary>On a Mac or Windows, the old name still leads to a file if only upper and lower case letters changed.</summary>
    [Fact]
    public void A_name_can_be_an_old_one_although_there_is_a_file()
    {
        using var repo = TempGitRepo.WithTwoProjects();
        repo.Change("more", ("Api/Old.cs", "class Old { }"), ("Api/Three.cs", "class Three { }"));
        File.Delete(Path.Combine(repo.Path, "Api/Old.cs"));
        repo.Commit("delete one");
        foreach (var (old, now) in new[] { ("Api", "api"), ("B/Two.cs", "B/TWO.cs") })
        {
            repo.Git("mv", old, "between");
            repo.Git("mv", "between", now);
        }
        if (OperatingSystem.IsLinux()) // to make it look like there
        {
            repo.Write(".git/info/exclude", "/Api\n/B/Two.cs");
            Directory.CreateSymbolicLink(Path.Combine(repo.Path, "Api"), "api");
            repo.Write("B/Two.cs", "class Two { }");
        }

        const string unknown = "No commits to it are known. If it was renamed just now, ask for its old name, too.";
        Assert.Equal([("Api/Three.cs", 1, "It does not exist any more."), ("api/Three.cs", 0, unknown)], Find("Api/Three.cs"));
        Assert.Equal([("B/Two.cs", 1, "It does not exist any more."), ("B/TWO.cs", 0, unknown)], Find("B/Two.cs"));
        Assert.Equal([("Api/Old.cs", 2, "It does not exist any more.")], Find("Api/Old.cs"));

        IEnumerable<(string, int, string?)> Find(string path) => Inspect(repo, path).Select(file => (file.FileName, file.Commits!.Value, file.Note));
    }

    [Fact]
    public void Finds_the_modules_in_a_folder()
    {
        using var repo = RepoWithThreeModules();
        repo.Write("lib/Common/Clock.cs", "class Clock { }");
        var engine = Engine(repo);

        Assert.Equal("src/Shop.Api", Modules("Shop.Api"));
        Assert.Equal("src/Common, src/Shop.Api", Modules("src"));
        Assert.Equal("lib/Common, src/Common, src/Shop.Api", Modules(""));
        Assert.Equal("There is no module in 'src/Shop.Api/Orders'. The modules are: lib/Common, src/Common, src/Shop.Api", Modules("src/Shop.Api/Orders"));

        // As the configuration writes them. One in the root folder is in no other one.
        repo.Write(".detective/dotnet/config.json", """{ "scopes": [".", "./lib", "src/Shop.Api/"] }""");
        Assert.Equal("., ./lib, src/Shop.Api/", Modules("."));
        Assert.Equal("./lib", Modules("LIB"));
        Assert.Equal("src/Shop.Api/", Modules("src"));
        Assert.Equal(("lib/**", "src/Shop.Api/**"), (engine.FindFolder("lib"), engine.FindFolder("Shop.Api/")));

        string Modules(string name) => Answer(() => string.Join(", ", engine.FindModules(name)));
    }

    [Fact]
    public void Says_so_when_there_are_no_modules()
    {
        using var repo = new TempGitRepo();
        repo.Change("init", ("src/app.py", "print(1)"), ("web/app.ts", "export const x = 1;"));
        const string error = "There are no modules here. Detective finds C# projects and Angular code by itself; for other code, " +
            ".detective/dotnet/config.json has to name the folders in 'scopes' and the files in 'filter.files'. Then it knows how often " +
            "they change and who changes them, but neither how complex they are nor what they use.";

        Assert.Equal([error, error], [Answer(() => Engine(repo).FindFolder("")), Answer(() => $"{Engine(repo).FindModules("src")}")]);
        Assert.False(Engine(repo).HasCode());

        repo.Write(".detective/dotnet/config.json", """{ "scopes": ["src", "web"], "filter": { "files": ["**/*.py", "**/*.ts"] } }""");
        Assert.Equal(("web/**", "src"), (Engine(repo).FindFolder("web"), Engine(repo).FindModules("src").Single()));
        Assert.True(Engine(repo).HasCode());
        Assert.Equal(["src/app.py", "web/app.ts"], Engine(repo).Hotspots(new HotspotCriteria()).Hotspots.Select(file => file.FileName).Order());
    }

    /// <summary>Whoever asks about a folder does not know which others in it are modules, or that it is in none.</summary>
    [Fact]
    public void A_folder_includes_everything_in_it()
    {
        using var repo = new TempGitRepo();
        repo.Write("src/App/App.csproj", "<Project />");
        repo.Write("src/App/Plugins/Plugins.csproj", "<Project />");
        for (var i = 1; i <= 5; i++)
            repo.Change($"fix {i}", ("src/App/Main.cs", Code("Main", i)), ("src/App/Plugins/Mail.cs", Code("Mail", i)), ("src/Shared/Clock.cs", Code("Clock", i)));
        var engine = Engine(repo);

        Assert.Equal(["src/App/Main.cs"], FilesIn("src/App")); // the module itself
        Assert.Equal(["src/App/Main.cs", "src/App/Plugins/Mail.cs"], FilesIn(engine.FindFolder("App")));
        Assert.Equal(["src/App/Plugins/Mail.cs"], FilesIn(engine.FindFolder("Plugins")));
        Assert.Equal(["src/Shared/Clock.cs"], FilesIn(engine.FindFolder("src/Shared")));
        Assert.Equal(3, engine.HiddenCoupling(module: engine.FindFolder("src")).Count);
        Assert.Equal(2, engine.HiddenCoupling(module: engine.FindFolder("src/Shared")).Count);

        // Without a folder, what is in no module does not count for these analyses, but it does for the hotspots.
        Assert.Equal(["src/App/Main.cs", "src/App/Plugins/Mail.cs"], engine.BugfixHotspots().Select(file => file.FileName).Order());
        Assert.Equal(["src/App/Main.cs", "src/App/Plugins/Mail.cs"], engine.Trends().Files.Select(file => file.FileName).Order());
        Assert.Single(engine.HiddenCoupling());
        Assert.Equal(3, engine.Hotspots(new HotspotCriteria()).Hotspots.Count);

        // If there is a folder with exactly this name, nobody means a module whose path ends like that.
        repo.Write("plugins/Old.cs", "class Old { }");
        Assert.Equal("plugins/**", engine.FindFolder("plugins"));

        string[] FilesIn(string folder)
        {
            var files = engine.Hotspots(new HotspotCriteria { Module = folder }).Hotspots.Select(file => file.FileName).Order().ToArray();
            Assert.Equal(files, engine.BugfixHotspots(module: folder).Select(file => file.FileName).Order());
            Assert.Equal(files, engine.Trends(folder).Files.Select(file => file.FileName).Order());
            return files;
        }

        static string Code(string name, int i) => $"class {name} {{ int Of(int a) => a > {i} ? {string.Concat(Enumerable.Repeat("a > 0 ? 1 : ", i))} 1 : 0; }}";
    }

    /// <summary>To Git, a commit without known predecessors adds everything that was there before.</summary>
    [Fact]
    public void In_a_shallow_clone_nobody_gets_the_work_of_others()
    {
        using var repo = TempGitRepo.WithTwoProjects();
        for (var i = 1; i <= 4; i++) repo.Change($"Fix {i}", (i % 2 == 0 ? "A/One.cs" : "B/Two.cs", $"class C{i} {{ }}"));
        repo.Change("Add a project", ("C/C.csproj", "<Project />"));
        using var clone = repo.ShallowClone(4); // "Fix 2" is the first one
        var engine = Engine(clone);

        Assert.Equal([("A/One.cs", 1, 1), ("B/Two.cs", 1, 1)], Commits());
        Assert.NotNull(engine.NoteOnHistory());
        var known = engine.Inspect(["A/A.csproj"], 1); // has been there for a long time, so nobody looks for similar ones
        Assert.Equal((0, "No commits to it are known.", 0), (known.Files.Single().Commits, known.Files.Single().Note, known.RelatedCommits.Count));
        File.Delete(Path.Combine(clone.Path, "A/A.csproj"));
        Assert.Equal("It does not exist any more.", Inspect(clone, "A/A.csproj").Single().Note);

        // The missing commits can come later, while HEAD stays where it is.
        clone.Git("fetch", "-q", "--unshallow", new Uri(repo.Path).AbsoluteUri, "HEAD");
        Assert.Equal([("A/One.cs", 3, 2), ("B/Two.cs", 3, 2)], Commits());
        Assert.Null(engine.NoteOnHistory());

        IEnumerable<(string, int, int)> Commits() =>
            engine.Inspect(["A/One.cs", "B/Two.cs"], 2).Files.Select(file => (file.FileName, file.Commits!.Value, file.Fixes.Count));
    }

    [Fact]
    public void A_branch_can_be_complete_although_another_one_is_not()
    {
        using var repo = TempGitRepo.WithTwoProjects();
        for (var i = 1; i <= 2; i++) repo.Change($"Fix {i}", ("A/One.cs", $"class C{i} {{ }}"));
        using var clone = new TempGitRepo();
        clone.Git("fetch", "-q", new Uri(repo.Path).AbsoluteUri, "HEAD:whole");
        clone.Git("checkout", "-q", "whole");
        repo.Change("Fix 3", ("A/One.cs", "class C3 { }"));
        clone.Git("fetch", "-q", "--depth", "1", new Uri(repo.Path).AbsoluteUri, "HEAD:shallow");

        Assert.Null(Engine(clone).NoteOnHistory());
        Assert.False(Engine(clone).Check("HEAD").IsHistoryIncomplete);
        Assert.Equal(3, Engine(clone).Inspect(["A/One.cs"], 1).Files.Single().Commits); // also the first one of all
        clone.Git("checkout", "-q", "shallow");
        Assert.NotNull(Engine(clone).NoteOnHistory());
        Assert.Equal(0, Engine(clone).Inspect(["A/One.cs"], 1).Files.Single().Commits);
    }

    /// <summary>Git also notes that a clone ends at the very first commit, if it was told to go exactly that far.</summary>
    [Fact]
    public void A_shallow_clone_can_have_the_whole_history()
    {
        using var repo = TempGitRepo.WithTwoProjects();
        repo.Change("Fix 1", ("A/One.cs", "class C1 { }"));
        using var clone = repo.ShallowClone(2);
        Assert.Equal("true", clone.Git("rev-parse", "--is-shallow-repository").Trim());

        Assert.Null(Engine(clone).NoteOnHistory());
        Assert.False(Engine(clone).Check("HEAD").IsHistoryIncomplete);
        Assert.Equal([("A/One.cs", 2), ("B/Two.cs", 1)], Engine(clone).Hotspots(new HotspotCriteria()).Hotspots.Select(file => (file.FileName, file.Commits)).Order());
    }

    /// <summary>When another repository was merged, its first commit can still be there, and it did add all of its files.</summary>
    [Fact]
    public void A_shallow_clone_can_have_the_whole_history_of_a_branch()
    {
        using var other = new TempGitRepo();
        other.Change("Fix everything\n\nparent companies wanted it", ("C/C.csproj", "<Project />"), ("C/Three.cs", "class Three { }"));
        other.Change("Fix it again", ("C/Three.cs", "class Three { int x; }"));
        using var repo = TempGitRepo.WithTwoProjects();
        for (var i = 1; i <= 3; i++) repo.Change($"Fix {i}", ("A/One.cs", $"class C{i} {{ }}"));
        repo.Merge(other);
        using var clone = repo.ShallowClone(3); // "Fix 2" is the first one of the main line

        Assert.NotNull(Engine(clone).NoteOnHistory());
        Assert.Equal([("A/One.cs", 1), ("C/Three.cs", 2)], Engine(clone).Hotspots(new HotspotCriteria()).Hotspots.Select(file => (file.FileName, file.Commits)).Order());
        Assert.Equal((1, 2), (Inspect(clone, "C/C.csproj").Single().Commits, Inspect(clone, "C/Three.cs").Single().Fixes.Count));

        // It can also be the main line that is complete.
        other.Merge(repo);
        using var reversed = other.ShallowClone(3);
        Assert.NotNull(Engine(reversed).NoteOnHistory());
        var trends = Engine(reversed).Trends();
        Assert.False(trends.IsHistoryIncomplete);
        Assert.Equal(2, trends.Files.Single(file => file.FileName == "C/Three.cs").Changes.Count);
    }

    /// <summary>The branches are cut off at the same number of commits, not at the same time.</summary>
    [Fact]
    public void A_shallow_clone_lacks_changes_up_to_the_latest_cut()
    {
        using var repo = new TempGitRepo();
        var start = new DateTimeOffset(2026, 1, 1, 12, 0, 0, TimeSpan.Zero);
        Commit(1);
        repo.Git("checkout", "-q", "-b", "topic");
        foreach (var day in new[] { 10, 11, 12 }) Commit(day);
        repo.Git("checkout", "-q", "-");
        foreach (var day in new[] { 2, 3, 13 }) Commit(day, "Main");
        repo.Git("merge", "-q", "--no-edit", "topic");
        repo.Git("tag", "both");
        repo.Git("checkout", "-q", "--orphan", "other");
        foreach (var day in new[] { 20, 21, 22, 23 }) Commit(day, "Other");
        repo.Git("merge", "-q", "--no-edit", "--allow-unrelated-histories", "both");

        using var clone = repo.ShallowClone(5); // 13, 3 and 2; 12, 11 and 10; all of the other ones, so these are complete
        Assert.Contains("it lacks changes up to " + TrendResult.ToDay(start.AddDays(10)) + ".", Engine(clone).NoteOnHistory());

        void Commit(int day, string file = "Topic")
        {
            repo.Write($"A/{file}.cs", $"class C{day} {{ }}");
            repo.Commit($"day {day}", start.AddDays(day));
        }
    }

    [Fact]
    public void Knows_which_branch_changes_are_meant_for()
    {
        using var repo = TempGitRepo.WithTwoProjects();
        repo.Git("branch", "-m", "topic");
        Assert.Null(Engine(repo).FindMainBranch());

        foreach (var branch in new[] { "master", "main" }) // from the last choice to the first one
        {
            repo.Git("branch", branch);
            Assert.Equal($"refs/heads/{branch}", Engine(repo).FindMainBranch());
        }
        foreach (var branch in new[] { "master", "main", "release/next" })
        {
            repo.Git("update-ref", $"refs/remotes/origin/{branch}", "HEAD");
            if (branch == "release/next") repo.Git("symbolic-ref", "refs/remotes/origin/HEAD", "refs/remotes/origin/release/next");
            Assert.Equal($"refs/remotes/origin/{branch}", Engine(repo).FindMainBranch());
        }
        repo.Git("update-ref", "-d", "refs/remotes/origin/release/next"); // so HEAD points to nothing
        Assert.Equal("refs/remotes/origin/main", Engine(repo).FindMainBranch());
    }

    [Fact]
    public void Leaves_nothing_in_the_repository_if_it_may_only_read()
    {
        using var repo = TempGitRepo.WithTwoProjects();
        var engine = new DetectiveEngine(new AnalysisOptions { Path = repo.Path, ReadOnly = true });

        Assert.Equal(["A", "B"], engine.Config.Scopes);
        Assert.Equal(2, engine.Hotspots(new HotspotCriteria()).Hotspots.Count);
        engine.Inspect(["A/One.cs"], 20);
        engine.Check("HEAD");
        Assert.Empty(repo.Git("status", "--porcelain", "--ignored"));

        // It notices new commits all the same, and a configuration.
        repo.Change("change", ("A/One.cs", "class One { int x; }"));
        Assert.Equal(2, engine.Inspect(["A/One.cs"], 20).Files.Single().Commits);
        repo.Write(".detective/dotnet/config.json", """{ "scopes": ["B"] }""");
        Assert.Equal(["B"], engine.Config.Scopes);
        Assert.Equal(["config.json"], Directory.GetFiles(Path.Combine(repo.Path, ".detective/dotnet")).Select(Path.GetFileName));
    }

    [Fact]
    public void Uses_the_log_that_is_already_in_the_repository()
    {
        using var repo = TempGitRepo.WithTwoProjects();
        var file = Path.Combine(repo.Path, ".detective/dotnet/log");
        new DetectiveEngine(new AnalysisOptions { Path = repo.Path }).GetLog();
        File.WriteAllText(file, File.ReadAllText(file).Replace("init", "from the file"));

        Assert.Contains("from the file", new DetectiveEngine(new AnalysisOptions { Path = repo.Path, ReadOnly = true }).GetLog());
    }

    [Theory]
    [InlineData("B/Two.cs", "class Two { One one; }", "B -> A")]
    [InlineData("B/More.cs", "class More { One one; }", "B -> A")]
    [InlineData("A/One.cs", "class Uno { }", "")]
    [InlineData("B/Two.cs", null, "")]
    [InlineData("B/B.csproj", "<Project />", "")]
    [InlineData("Directory.Build.targets", """<Project><ItemGroup><Compile Remove="Two.cs" /></ItemGroup></Project>""", "")]
    [InlineData("README.md", "nothing that matters", "B -> A")]
    public void Notices_that_the_code_has_changed(string file, string? content, string expected)
    {
        using var repo = TempGitRepo.WithTwoProjects();
        repo.Write("B/B.csproj", """<Project><ItemGroup><ProjectReference Include="..\A\A.csproj" /></ItemGroup></Project>""");
        repo.Write("B/Two.cs", "class Two { One one; }");
        var engine = Engine(repo);
        Assert.Equal("B -> A", Uses());

        if (content != null) repo.Write(file, content);
        else File.Delete(Path.Combine(repo.Path, file));
        Assert.Equal("B -> A", Uses()); // that is fast, because it does not look again

        engine.Refresh();
        Assert.Equal(expected, Uses());
        Assert.Equal(expected, Uses());

        string Uses() => string.Join(", ", engine.Coupling().Pairs().Select(pair => $"{pair.ModuleA} -> {pair.ModuleB}"));
    }

    private static TempGitRepo RepoWithThreeModules()
    {
        var repo = new TempGitRepo();
        foreach (var project in new[] { "src/Shop.Api", "src/Common", "lib/Common" }) repo.Write($"{project}/P.csproj", "<Project />");
        repo.Write("src/Shop.Api/Orders/Order.cs", "class Order { }");
        repo.Write("src/Shop.Api/docs/orders.md", "How to order something");
        repo.Commit("init");
        return repo;
    }

    private static string Answer(Func<string> question)
    {
        try { return question(); }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException) { return e.Message; }
    }

    private static DetectiveEngine Engine(TempGitRepo repo) => new(new AnalysisOptions { Path = repo.Path });

    private static List<FileReport> Inspect(TempGitRepo repo, params string[] files) => Engine(repo).Inspect(files, 20).Files;
}
