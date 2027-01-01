using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using Xunit;

namespace Detective.Tests;

/// <summary>Runs the command-line tool as its own process, like a user or a script does.</summary>
public class CliTests
{
    [Theory]
    [InlineData("--limit-comits 5", "unknown argument '--limit-comits'")]
    [InlineData("one two", "unknown argument 'two'")]
    [InlineData("--limit-commits abc", "--limit-commits needs a whole number from 0 on, not 'abc'")]
    [InlineData("--limit-months -1", "--limit-months needs a whole number from 0 on, not '-1'")]
    [InlineData("--min-score --json", "--min-score needs a value")]
    [InlineData("--module", "--module needs a value")]
    [InlineData("--metric 1", "--metric must be one of McCabe, Length, not '1'")]
    [InlineData("--check --json", "--check needs a value")]
    [InlineData("--check ", "--check needs a value")] // the variable with the branch is empty
    [InlineData("--mcp --limit-commits 5", "--limit-commits has no effect together with --mcp")]
    [InlineData("--check main --mcp", "--check has no effect together with --mcp")]
    [InlineData("--min-together 0", "--min-together needs a whole number from 1 on, not '0'")]
    [InlineData("--min-fixes 0", "--min-fixes needs a whole number from 1 on, not '0'")]
    [InlineData("--analysis hotspot", "--analysis must be one of coupling, change-coupling, hidden-coupling, hotspots, bugfix-hotspots,")]
    public void Wrong_arguments_are_reported(string arguments, string expected)
    {
        var (exitCode, output, error) = Run(arguments.Split(' '));

        Assert.Equal(1, exitCode);
        Assert.Empty(output);
        Assert.StartsWith("error: " + expected, error);
    }

    [Fact]
    public void Failed_analyses_are_reported()
    {
        using var repo = new TempGitRepo(); // without commits
        var missing = Path.Combine(repo.Path, "missing");

        var (exitCode, output, error) = Run("--path", missing, "--json");
        Assert.Equal((1, ""), (exitCode, output));
        Assert.Equal($"error: '{missing}' is not a git repository.", error.Trim());

        (exitCode, output, error) = Run("--path", repo.Path, "--json");
        Assert.Equal((1, ""), (exitCode, output));
        Assert.Contains("error: git log failed: ", error);
    }

    [Fact]
    public void Json_is_a_single_document()
    {
        using var repo = TempGitRepo.WithTwoProjects();

        using var all = Json("--path", repo.Path, "--json");
        Assert.Equal(
            new[] { "Coupling", "ChangeCoupling", "HiddenCoupling", "TeamAlignment", "Hotspots", "BugfixHotspots", "TrendAnalysis", "Code" },
            all.RootElement.EnumerateObject().Select(result => result.Name));

        using var one = Json(repo.Path, "--json", "-a", "Hotspots", "-m", "B");
        var hotspot = Assert.Single(one.RootElement.GetProperty("Hotspots").EnumerateArray());
        Assert.Equal("B/Two.cs", hotspot.GetProperty("FileName").GetString());

        static JsonDocument Json(params string[] args)
        {
            var (exitCode, output, error) = Run(args);
            Assert.True(exitCode == 0, error);
            return JsonDocument.Parse(output);
        }
    }

    [Fact]
    public void Tables_show_which_modules_are_coupled()
    {
        using var repo = TempGitRepo.WithTwoProjects();
        repo.Write("B/B.csproj", """
            <Project Sdk="Microsoft.NET.Sdk">
              <ItemGroup><ProjectReference Include="..\A\A.csproj" /></ItemGroup>
            </Project>
            """);
        repo.Write("B/Two.cs", "class Two : One { }");

        var (_, output, _) = Run("--path", repo.Path);

        Assert.Contains("1×  B  ->  A", output);
        Assert.DoesNotContain("A  ->  B", output);
        Assert.Contains("1×  A  <->  B", output);
    }

    [Fact]
    public void Hidden_coupling_is_shown_from_the_given_number_of_commits_on()
    {
        using var repo = TempGitRepo.WithTwoProjects();
        repo.Write("A/One.cs", "class One { int next; }");
        repo.Commit("change only one");

        var (_, output, _) = Run(repo.Path, "-a", "hidden-coupling", "--min-together", "1");
        Assert.Contains(" 50%     1 of 2    commits  A/One.cs  <->  B/Two.cs", output);

        (_, output, _) = Run(repo.Path, "-a", "hidden-coupling");
        Assert.DoesNotContain("One.cs", output);
        Assert.Contains("(none)", output);
    }

    [Fact]
    public void Bugfix_hotspots_are_shown_from_the_given_number_of_fixes_on()
    {
        using var repo = TempGitRepo.WithTwoProjects();
        repo.Write("A/One.cs", "class One { int next; }");
        repo.Commit("Fix the next one");

        var (_, output, _) = Run(repo.Path, "-a", "bugfix-hotspots", "--min-fixes", "1");
        Assert.Contains(" 50%     1 of 2    commits  A/One.cs", output);
        Assert.DoesNotContain("Two.cs", output);

        (_, output, _) = Run(repo.Path, "-a", "bugfix-hotspots", "--min-fixes", "1", "--limit-commits", "1");
        Assert.Contains("100%     1 of 1    commits  A/One.cs", output);

        (_, output, _) = Run(repo.Path, "-a", "bugfix-hotspots", "--min-fixes", "1", "--module", "B");
        Assert.Contains("(none)", output);

        (_, output, _) = Run(repo.Path, "-a", "bugfix-hotspots");
        Assert.DoesNotContain("One.cs", output);
        Assert.Contains("(none)", output);
    }

    [Fact]
    public void The_trend_names_the_change_that_contributed_most()
    {
        using var repo = TempGitRepo.WithTwoProjects();
        repo.Write("A/One.cs", "class One { int Of(bool b, bool c) => b && c ? 1 : 0; }");
        repo.Commit("Add a rule");
        repo.Write("A/One.cs", "class One\n{\n    int Of(bool b, bool c, bool d) => b && c && d ? 1 : 0;\n}");
        repo.Write("A/New.cs", "class New { int Of(bool b) => b ? 1 : 0; }");
        repo.Write("A/Simplified.cs", "class Simplified { int Of(bool b) => b ? 1 : !b ? 2 : b ? 3 : 0; }");
        repo.Write("B/New.cs", "class New { int Of(bool b) => b ? 1 : 0; }");
        repo.Commit("Add more rules");
        repo.Write("A/Simplified.cs", "class Simplified { int Of(bool b) => b ? 1 : !b ? 2 : 0; }");
        repo.Write("B/New.cs", "class New { int Of(bool b) => !b ? 1 : b ? 2 : 0; }");
        repo.Commit("Change rules");
        var today = DateTime.Now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

        var (_, output, _) = RunIn(new() { ["LC_ALL"] = "th_TH.UTF-8" }, repo.Path, "-a", "trend-analysis"); // counts the years from another one on
        Assert.Contains($"== Trend analysis (4 commits on the main line since {today})", output);
        Assert.Contains($"""
                 +3        1 -> 4        1 -> 4           3  A/One.cs
                                                             +2 on {today}: Add a rule
                 +1  new   2 -> 3        1 -> 1           2  B/New.cs
                                                             +1 on {today}: Change rules

                     new  complexity  lines  other new file
              {today}           3      1  A/Simplified.cs
              {today}           2      1  A/New.cs

            """.ReplaceLineEndings(), output);
        Assert.DoesNotContain("Two.cs", output);

        (_, output, _) = Run(repo.Path, "-a", "trend-analysis", "--limit-commits", "1", "--module", "A");
        Assert.Contains("== Trend analysis (1 commit on the main line since ", output);
        Assert.Contains("(no file became more complex)", output);
        Assert.DoesNotContain(".cs", output); // neither the one of the other module nor the one that became simpler

        for (var i = 0; i < 97; i++) repo.Git("commit", "-q", "--allow-empty", "-m", "empty");
        Assert.Contains("(100 commits ", Run(repo.Path, "-a", "trend-analysis").Output);
        Assert.Contains("(101 commits ", Run(repo.Path, "-a", "trend-analysis", "--limit-commits", "0").Output);
    }

    [Fact]
    public void A_check_fails_only_when_a_new_dependency_is_forbidden()
    {
        using var repo = TempGitRepo.WithTwoProjects();
        Assert.Contains("(the configuration has no rules)", Run(repo.Path, "--check", "HEAD").Output);
        Assert.Empty(repo.Git("status", "--short")); // a new configuration would be a change, too

        repo.Write(".detective/dotnet/config.json", """{ "forbidden": [{ "from": "A", "to": "B" }] }""");
        for (var i = 0; i < 5; i++)
        {
            repo.Write("A/One.cs", $"class One {{ int i{i}; }}");
            repo.Write("B/Two.cs", $"class Two {{ int i{i}; }}");
            repo.Commit("change both");
        }
        var (exitCode, output, error) = Run(repo.Path, "--check", "HEAD");
        Assert.Equal((0, 2), (exitCode, output.Split("(none)").Length - 1));
        Assert.Contains(" on HEAD", error);

        repo.Write("A/A.csproj", """<Project><ItemGroup><ProjectReference Include="..\B\B.csproj" /></ItemGroup></Project>""");
        repo.Write("A/One.cs", "class One : Two { }");
        (exitCode, output, _) = Run(repo.Path, "--check", "HEAD");
        Assert.Equal(2, exitCode);
        Assert.Contains("  100%     6 of 6    changes  A/One.cs  ->  B/Two.cs", output);
        Assert.Contains("  A/One.cs  ->  B/Two.cs  (rule: A -> B)", output);
        Assert.DoesNotContain("::", output);

        (exitCode, output, _) = Run(repo.Path, "--check", "HEAD", "--json");
        Assert.Equal(2, exitCode);
        using var json = JsonDocument.Parse(output);
        Assert.Equal(1, json.RootElement.GetProperty("NewViolations").GetArrayLength());
        Assert.Equal(100, json.RootElement.GetProperty("MissingFiles")[0].GetProperty("Percent").GetInt32());

        repo.Write("logo.png", "\0");
        repo.Commit("use B");
        repo.Write("temp/.gitkeep", "");
        var temp = Path.Combine(repo.Path, "temp");
        (exitCode, output, _) = RunIn(new() { ["TMPDIR"] = temp, ["TMP"] = temp }, repo.Path, "--check", "HEAD");
        Assert.Equal(0, exitCode);
        Assert.Contains("(older ones, which do not count: 1)", output);
        Assert.Empty(Directory.GetDirectories(temp, "detective-*")); // held the files before the change
        (_, output, _) = RunIn(new() { ["TMPDIR"] = temp, ["TMP"] = temp }, repo.Path, "--check", "HEAD", "--json");
        Assert.Contains("\"ChangedFiles\": 1,", output); // temp/.gitkeep, and nothing of its own

        // The files before the change need a place. Otherwise, a check also works where nobody can write, such as in a container.
        temp = Path.Combine(repo.Path, "B", "Two.cs"); // a file, because Windows would create a missing folder
        (exitCode, _, error) = RunIn(new() { ["TMPDIR"] = temp, ["TMP"] = temp }, repo.Path, "--check", "HEAD");
        Assert.Equal(1, exitCode);
        Assert.StartsWith($"error: The folder for temporary files, {temp}", error);
        repo.Write(".detective/dotnet/config.json", "{}");
        foreach (var place in new[] { temp, "." }) // the other one is relative to where the test runs, which is not where Git does
        {
            foreach (var file in new[] { "B/Two.cs", "logo.png" }) // Git has to look into them to see that they are still the same
                File.SetLastWriteTimeUtc(Path.Combine(repo.Path, file), DateTime.UtcNow.AddDays(-1));
            (exitCode, output, _) = RunIn(new() { ["TMPDIR"] = place, ["TMP"] = place }, repo.Path, "--check", "HEAD", "--json");
            using var result = JsonDocument.Parse(output);
            Assert.Equal((0, 2), (exitCode, result.RootElement.GetProperty("ChangedFiles").GetInt32())); // the configuration and temp/.gitkeep
        }
    }

    /// <summary>It can take a minute, and the files before the change would need a lot of space every time.</summary>
    [Theory]
    [InlineData("INT")] // Ctrl+C
    [InlineData("TERM")]
    [InlineData("HUP")] // somebody closes the window
    [InlineData("TERM", "Git waits")] // such as for a server that does not answer
    [InlineData("TERM", "cleans up")] // it has already started to delete the files
    public void A_check_that_is_stopped_leaves_nothing_behind(string signal, string moment = "reads files")
    {
        if (OperatingSystem.IsWindows()) return; // has no such signals
        using var repo = WithViolations(1000);
        var temp = Directory.CreateTempSubdirectory("det-test-");
        try
        {
            var (started, ended) = (Path.Combine(temp.FullName, "started"), Path.Combine(temp.FullName, "ended"));
            if (moment == "Git waits")
            {
                repo.Git("config", "filter.slow.clean", $"touch '{started}'; while [ -e '{started}' ]; do sleep 0.1; done; touch '{ended}'");
                repo.Write(".gitattributes", "*.ts filter=slow");
                repo.Write("Data/db.ts", "export class Db { x = 1; }");
            }
            using var process = Start(new() { ["TMPDIR"] = temp.FullName }, repo.Path, "--check", "HEAD");
            while (!process.HasExited && !(moment == "Git waits" ? File.Exists(started) : HasFileBefore(temp, "Code/file0.ts"))) Thread.Sleep(1);
            if (moment == "cleans up")
            {
                while (!process.HasExited && !HasFileBefore(temp, "Data/db.ts")) Thread.Sleep(1); // the last one
                var code = Path.Combine(temp.GetDirectories("detective-*").Single().FullName, "base/Code");
                while (!process.HasExited && Enumerable.Range(0, 1000).All(i => File.Exists(Path.Combine(code, $"file{i}.ts")))) { }
            }
            Process.Start("sh", ["-c", $"kill -{signal} {process.Id}"]).WaitForExit();
            Assert.True(process.WaitForExit(30_000));
            Assert.Empty(temp.GetFileSystemInfos("detective-*"));
            Assert.DoesNotContain("error", process.StandardError.ReadToEnd()); // such as that Git failed
            if (signal == "TERM" && moment != "cleans up") Assert.Equal(128 + 15, process.ExitCode); // the others can be switched off for the tests

            if (moment != "Git waits") return;
            File.Delete(started);
            Thread.Sleep(1000);
            Assert.False(File.Exists(ended)); // or the commands would have gone on without the check
        }
        finally { temp.Delete(recursive: true); }
    }

    /// <summary>In a container, a signal does not always end the program. Without its files, every violation would be a new one.</summary>
    [Fact]
    public void A_check_without_its_files_gives_no_result()
    {
        if (OperatingSystem.IsWindows()) return; // has no shell for the script
        using var repo = WithViolations(1);
        var temp = Directory.CreateTempSubdirectory("det-test-");
        try
        {
            // The old file becomes a pipe. Whoever reads it waits until there is something in it.
            repo.Git("config", "filter.pipe.smudge", "file=$(ls \"$TMPDIR\"/detective-*/base/Code/file0.ts) && rm \"$file\" && mkfifo \"$file\" && cat");
            repo.Change("use the filter", (".gitattributes", "Data/* filter=pipe"));
            using var process = Start(new() { ["TMPDIR"] = temp.FullName }, repo.Path, "--check", "HEAD");
            while (!process.HasExited && !HasFileBefore(temp, "Data/db.ts")) Thread.Sleep(1); // the last one

            var folder = temp.GetDirectories("detective-*").Single().FullName;
            Assert.True(Process.Start("sh", ["-c", $"exec > '{folder}/base/Code/file0.ts'; mv '{folder}' '{temp}/moved'"]).WaitForExit(30_000));
            var error = process.StandardError.ReadToEnd();
            process.WaitForExit();
            Assert.StartsWith("error: ", error);
            Assert.Equal(1, process.ExitCode);
        }
        finally { temp.Delete(recursive: true); }
    }

    /// <summary>Such as if somebody cleans up. Old violations would seem new, or all files deleted.</summary>
    [Theory]
    [InlineData("smudge", "base/Code")] // while Git writes the files before the change
    [InlineData("smudge", "base.index")] // which knows all of them
    [InlineData("clean", "")] // while Git looks for changes
    public void A_check_gives_no_result_if_somebody_deletes_its_files(string filter, string files)
    {
        if (OperatingSystem.IsWindows()) return; // has no shell for the script
        using var repo = WithViolations(2);
        repo.Move("Code/file0.ts", "Code/moved.ts");
        repo.Write("Data/db.ts", "export class Db { x = 1; }");
        repo.Write(".git/info/attributes", "Data/* filter=cleanup");
        var temp = Directory.CreateTempSubdirectory("det-test-");
        try
        {
            Assert.Equal(0, Check().ExitCode);
            repo.Git("config", "filter.cleanup." + filter, $"rm -r '{temp}'/detective-*/{files}; cat");
            var (exitCode, _, error) = Check();
            Assert.StartsWith("error: Somebody", error);
            Assert.Equal(1, exitCode);
        }
        finally { temp.Delete(recursive: true); }

        (int ExitCode, string, string Error) Check() => RunIn(new() { ["TMPDIR"] = temp.FullName }, repo.Path, "--check", "HEAD");
    }

    /// <summary>Git keeps the bytes of each name. In old repositories, they are not always UTF-8, and then some names look the same here.</summary>
    [Fact]
    public void A_check_also_works_with_names_that_nobody_can_read()
    {
        if (!OperatingSystem.IsLinux()) return; // the others do not allow them
        using var repo = WithViolations(1);
        repo.Write(".gitignore", "temp");
        repo.Write("notes.txt", "Notes");
        Shell("mkdir temp Docs; for name in 'Gr\\366\\337e' 'Gr\\374\\337e'; do echo \"$name\" > \"$(printf \"Docs/$name.txt\")\"; done");
        repo.Commit("add texts");
        repo.Git("mv", "Docs", "Texts");
        repo.Git("mv", "Code/file0.ts", "Code/moved.ts");
        repo.Move("notes.txt", "Texts/notes.txt"); // without telling Git, which is asked twice then

        var (exitCode, output, error) = RunIn(new() { ["TMPDIR"] = Path.Combine(repo.Path, "temp") }, repo.Path, "--check", "HEAD");
        Shell("rm -r Texts temp"); // .NET cannot delete them, either
        Assert.DoesNotContain("error", error);
        Assert.Contains("(older ones, which do not count: 1)", output);
        Assert.Equal(0, exitCode);

        void Shell(string command) => Process.Start(new ProcessStartInfo("sh", ["-c", command]) { WorkingDirectory = repo.Path })!.WaitForExit();
    }

    private static TempGitRepo WithViolations(int count)
    {
        var repo = new TempGitRepo();
        repo.Write(".detective/dotnet/config.json", """{ "filter": { "files": ["**/*.ts"] }, "forbidden": [{ "from": "Code", "to": "Data" }] }""");
        for (var i = 0; i < count; i++) repo.Write($"Code/file{i}.ts", "import { Db } from '../Data/db';\nnew Db();\n");
        repo.Write("Data/db.ts", "export class Db { }");
        repo.Commit("init");
        return repo;
    }

    /// <summary>Whether the check has already written this file, as it was before the change, into the folder for temporary files.</summary>
    private static bool HasFileBefore(DirectoryInfo temp, string file) =>
        temp.GetDirectories("detective-*").Any(folder => File.Exists(Path.Combine(folder.FullName, "base", file)));

    [Fact]
    public void Says_that_a_shallow_clone_lacks_earlier_changes()
    {
        using var repo = TempGitRepo.WithTwoProjects();
        repo.Change("change", ("A/One.cs", "class One { int x; }"));
        using var clone = repo.ShallowClone(1);

        const string note = "note: This clone is shallow: it lacks changes up to ";
        var (_, output, error) = Run(clone.Path, "-a", "hotspots");
        Assert.Contains("(none)", output); // which would look like an answer otherwise
        Assert.Contains(note, error);
        Assert.Contains(note, Run(clone.Path, "--check", "HEAD").Error);
        foreach (var analysis in new[] { "coupling", "code" }) Assert.DoesNotContain(note, Run(clone.Path, "-a", analysis).Error); // do not look at the changes
        Assert.DoesNotContain(note, Run(repo.Path, "-a", "hotspots").Error);
    }

    [Fact]
    public void Says_what_a_check_cannot_find_in_a_sparse_checkout()
    {
        using var repo = TempGitRepo.WithTwoProjects();
        repo.Write(".detective/dotnet/config.json", """{ "forbidden": [{ "from": "A", "to": "B" }] }""");
        repo.Git("sparse-checkout", "set", "A");

        var (exitCode, _, error) = Run(repo.Path, "--check", "HEAD");

        Assert.Equal(0, exitCode);
        Assert.Contains("\nnote: This is a sparse checkout: ", error);
    }

    [Fact]
    public void In_GitHub_Actions_results_show_up_next_to_the_changed_file()
    {
        using var repo = new TempGitRepo();
        repo.Write(".detective/dotnet/config.json", """{ "forbidden": [{ "from": "A", "to": "B" }] }""");
        for (var i = 0; i < 5; i++)
        {
            repo.Write("A/100%, new.cs", $"class One {{ int i{i}; }}");
            repo.Write("B/Two.cs", $"class Two {{ int i{i}; }}");
            repo.Commit("change both");
        }
        repo.Write("A/100%, new.cs", "class One : Two { }");

        var gitHub = new Dictionary<string, string?> { ["GITHUB_ACTIONS"] = "true" };
        var (exitCode, output, _) = RunIn(gitHub, repo.Path, "--check", "HEAD");

        Assert.Equal(2, exitCode);
        Assert.Contains("\n::warning file=A/100%25%2C new.cs::5 of 5 earlier changes to this file also changed B/Two.cs. Was it forgotten?", output);
        Assert.Contains("\n::error file=A/100%25%2C new.cs::This file must not use B/Two.cs (rule: A -> B).", output);

        (exitCode, output, var error) = RunIn(gitHub, repo.Path, "--check", "100%");
        Assert.Equal((1, ""), (exitCode, output));
        Assert.StartsWith("::error::'100%25' cannot be compared: ", error);
    }

    private static (int ExitCode, string Output, string Error) Run(params string[] args) => RunIn(new(), args);

    private static (int ExitCode, string Output, string Error) RunIn(Dictionary<string, string?> environment, params string[] args)
    {
        using var process = Start(environment, args);
        var error = process.StandardError.ReadToEndAsync();
        var output = process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        return (process.ExitCode, output, error.Result);
    }

    private static Process Start(Dictionary<string, string?> environment, params string[] args)
    {
        var start = new ProcessStartInfo("dotnet")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        start.ArgumentList.Add(Path.Combine(AppContext.BaseDirectory, "Detective.Cli.dll"));
        foreach (var arg in args) start.ArgumentList.Add(arg);
        start.Environment["GITHUB_ACTIONS"] = null; // the tests run there as well
        foreach (var (name, value) in environment) start.Environment[name] = value;
        return Process.Start(start)!;
    }
}
