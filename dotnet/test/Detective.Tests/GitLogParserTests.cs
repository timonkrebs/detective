using Detective.Core;
using Detective.Core.Git;
using Detective.Core.Model;
using Xunit;

namespace Detective.Tests;

public class GitLogParserTests
{
    [Fact]
    public void Parses_headers_bodies_and_dates()
    {
        const string log =
            "\"Doe,\tJane <jane@x.io>,2024-03-02T12:00:00+00:00\tfeat: a\"5fee1a\n" +
            "10\t2\tsrc/a/File.cs\0" +
            "-\t-\tsrc/b/Other.cs\0" +
            "\0" +
            "\"John <john@x.io>,2024-03-01T12:00:00Z\tsay \"hello\"\tand \"bye\"\"\n" + // how newer versions of Git write UTC
            "2\t0\tsrc/a/File.cs\0";

        var entries = Parse(log);

        Assert.Equal(2, entries.Count);
        var first = entries[0];
        Assert.Equal("Doe,\tJane", first.Header.UserName);
        Assert.Equal("jane@x.io", first.Header.Email);
        Assert.Equal(new DateTimeOffset(2024, 3, 2, 12, 0, 0, TimeSpan.Zero), first.Header.Date);
        Assert.Equal("feat: a", first.Header.Message);
        Assert.Equal(
            new[] { ("src/a/File.cs", 10, 2), ("src/b/Other.cs", 0, 0) }, // binary files have no line numbers
            first.Body.Select(b => (b.Path, b.LinesAdded, b.LinesRemoved)));
        Assert.Equal("John", entries[1].Header.UserName);
        Assert.Equal(first.Header.Date.AddDays(-1), entries[1].Header.Date);
        Assert.Equal("say \"hello\"\tand \"bye\"", entries[1].Header.Message);
        Assert.Equal(("5fee1a", ""), (first.Header.Hash, entries[1].Header.Hash)); // a log without it is fine, too

        // What excludes commits is part of their message, but not of the hash.
        Assert.Equal(2, Parse(log, filter: new Filter { Logs = new() { "5fee1a" } }).Count);
        Assert.Equal("John", Assert.Single(Parse(log, filter: new Filter { Logs = new() { "feat" } })).Header.UserName);
    }

    [Fact]
    public void Renamed_files_keep_their_history()
    {
        var log = Log(
            Commit("change", "src/Final.cs"),
            Commit("rename", Renamed("New.cs", "src/Final.cs")),
            Commit("rename", Renamed("a/{Old} => x.cs", "New.cs")),
            Commit("init", "a/{Old} => x.cs"));

        Assert.All(Parse(log), entry => Assert.Equal(new[] { "src/Final.cs" }, Paths(entry)));
    }

    [Fact]
    public void A_new_file_can_reuse_the_name_of_a_renamed_one()
    {
        var log = Log(
            Commit("change the new file", "File.cs"),
            Commit("move the first one and start anew", Renamed("File.cs", "Moved.cs"), "File.cs"),
            Commit("init", "File.cs"));

        Assert.Equal(
            new[] { new[] { "File.cs" }, new[] { "Moved.cs", "File.cs" }, new[] { "Moved.cs" } },
            Parse(log).Select(Paths));
    }

    [Fact]
    public void Applies_file_filter_with_negation()
    {
        var log = Log(Commit("init", "src/a/File.cs", "src/b/Other.cs", "readme.md"));

        var entries = Parse(log, filter: new Filter { Files = new() { "**/*.cs", "!**/b/**" } });

        Assert.Equal(new[] { "src/a/File.cs" }, Paths(Assert.Single(entries)));
    }

    [Fact]
    public void Log_exclusion_matches_header_only_not_paths()
    {
        var log = Log(
            Commit("prettier formatting", "Excluded.cs"),
            Commit("normal change", "src/prettier.config.cs"));

        var entries = Parse(log, filter: new Filter { Logs = new() { "prettier" } });

        Assert.Equal(new[] { "src/prettier.config.cs" }, Paths(Assert.Single(entries)));
    }

    [Fact]
    public void Excluded_commits_do_not_affect_others()
    {
        var log = Log(
            Commit("Merge branch 'a'"), // no files, so the next header follows directly
            Commit("feature\twith a tab", "New.cs"),
            Commit("Merge branch 'b'", Renamed("Old.cs", "New.cs")),
            Commit("init", "Old.cs"));

        var entries = Parse(log, filter: new Filter { Logs = new() { "Merge" } });

        Assert.Equal(new[] { new[] { "New.cs" }, new[] { "New.cs" } }, entries.Select(Paths));
    }

    [Theory]
    [InlineData(2, 2)] // a merge is a commit, too
    [InlineData(5, 3)]
    [InlineData(0, 3)]
    [InlineData(null, 3)]
    public void Honors_commit_limit(int? limit, int expected)
    {
        var log = Log(Commit("Merge branch 'a'"), Commit("second", "A.cs"), Commit("first", "A.cs"));

        Assert.Equal(expected, Parse(log, new Limits { LimitCommits = limit }).Count);
    }

    [Theory]
    [InlineData(1, 1)]
    [InlineData(0, 2)]
    [InlineData(null, 2)]
    [InlineData(int.MaxValue, 2)]
    public void Honors_month_limit(int? limit, int expected)
    {
        var log = Log(
            Commit("new", "A.cs").Replace("2024-01-01", $"{DateTime.UtcNow:yyyy-MM-dd}"),
            Commit("old", "A.cs"));

        Assert.Equal(expected, Parse(log, new Limits { LimitMonths = limit }).Count);
    }

    /// <summary>The same cases with a real repository, from Git's output to the result.</summary>
    [Fact]
    public void Hotspots_cover_the_whole_history_of_every_file()
    {
        using var repo = new TempGitRepo();
        foreach (var file in new[] { "Old.cs", "src/Übung.cs", "src/{id}/Page 1.cs", "src/a/Deep.cs" })
            repo.Write(file, $"class C\n{{\n    // {file}\n}}\n");
        repo.Commit("init");
        repo.Git("checkout", "-q", "-b", "feature");
        repo.Write("Größe.cs", "class Size { }");
        repo.Commit("feature");
        repo.Git("checkout", "-q", "-");
        repo.Git("mv", "Old.cs", "New.cs");
        repo.Git("mv", "src/Übung.cs", "src/Ärger.cs");
        repo.Git("mv", "src/a/Deep.cs", "src/Deep.cs");
        repo.Commit("chore: move files");
        repo.Write("New.cs", "class Changed { }");
        repo.Commit("change");
        repo.Git("merge", "-q", "--no-ff", "-m", "Merge branch 'feature'", "feature");
        repo.Write(".detective/dotnet/config.json",
            """{ "filter": { "files": ["**/*.cs"], "logs": ["Merge", "chore:"] } }""");

        var hotspots = new DetectiveEngine(new AnalysisOptions { Path = repo.Path })
            .Hotspots(new HotspotCriteria { MinScore = -1 }).Hotspots;

        Assert.Equal(
            new[] { ("Größe.cs", 1), ("New.cs", 2), ("src/Deep.cs", 1), ("src/{id}/Page 1.cs", 1), ("src/Ärger.cs", 1) },
            hotspots.Select(h => (h.FileName, h.Commits)).OrderBy(h => h.FileName, StringComparer.Ordinal));
        Assert.All(hotspots, h => Assert.Equal(1, h.Complexity)); // -1 when the file is not found
    }

    [Theory]
    [InlineData("i18n.logOutputEncoding", "UTF-16")]
    [InlineData("log.showRoot", "false")]
    [InlineData("log.diffMerges", "off")]
    [InlineData("log.showSignature", "true")]
    [InlineData("color.ui", "always")]
    public void Settings_of_the_user_do_not_change_the_log(string name, string value)
    {
        using var repo = TempGitRepo.WithTwoProjects();
        repo.Git("checkout", "-q", "-b", "feature");
        repo.Write("A/One.cs", "class One { int size; }");
        repo.Commit("Fix für die Größe");
        repo.Git("checkout", "-q", "-");
        repo.Git("merge", "-q", "--no-ff", "-m", "merge", "feature");
        using var other = new TempGitRepo();
        other.Change("begin", ("C/Three.cs", "class Three { }"));
        repo.Merge(other);
        // Any signature will do: this one makes Git fail as soon as it looks at it.
        repo.Write("signed", repo.Git("cat-file", "commit", "HEAD").Replace("\n\n", "\ngpgsig x\n\n"));
        repo.Git("update-ref", "HEAD", repo.Git("hash-object", "-t", "commit", "-w", "signed").Trim());
        using var clone = repo.ShallowClone(3); // cuts off the commit of the branch, but has the first ones of both repositories

        foreach (var each in new[] { repo, clone })
        {
            var git = new GitLogProvider(each.Path);
            var logs = Logs(git);
            Assert.Contains("Fix für die Größe", logs[0]);

            each.Git("config", name, value);

            Assert.Equal(logs, Logs(git));
        }

        // What the trend analysis asks for comes last.
        static string[] Logs(GitLogProvider git) =>
        [
            git.GetLog(forceRefresh: true), git.GetMainLine("HEAD"), git.GetMainLine("HEAD", "--raw", "--no-abbrev"),
            git.GetCommits("HEAD", after: null), string.Join("\n", git.GetMainLineCommits()), string.Join("\n", git.GetFiles("HEAD")),
            $"{git.GetDateOfCutOff()}",
        ];
    }

    [Fact]
    public void An_error_names_the_command_that_failed()
    {
        using var repo = TempGitRepo.WithTwoProjects();

        var error = Assert.Throws<InvalidOperationException>(() => new GitLogProvider(repo.Path).GetMainLine("missing"));

        Assert.StartsWith("git log failed: ", error.Message);
    }

    // ---- The format of GitLogProvider ---------------------------------------

    internal static string Log(params string[] commits) => string.Join('\0', commits);

    internal static string Commit(string subject, params string[] files) =>
        $"\"Dev <d@x.io>,2024-01-01T00:00:00+00:00\t{subject}\"" +
        (files.Length == 0 ? "" : "\n" + string.Concat(files.Select(file => $"1\t0\t{file}\0")));

    internal static string Renamed(string from, string to) => $"\0{from}\0{to}";

    private static List<LogEntry> Parse(string log, Limits? limits = null, Filter? filter = null)
    {
        var entries = new List<LogEntry>();
        GitLogParser.Parse(log, entries.Add, new ParseOptions { Limits = limits ?? Limits.None, Filter = filter });
        return entries;
    }

    private static string[] Paths(LogEntry entry) => entry.Body.Select(b => b.Path).ToArray();
}
