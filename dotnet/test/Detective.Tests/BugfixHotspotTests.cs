using Detective.Core.Analysis;
using Detective.Core.Model;
using static Detective.Tests.GitLogParserTests;

namespace Detective.Tests;

public class BugfixHotspotTests
{
    [Fact]
    public void Finds_files_that_needed_many_fixes()
    {
        var log = Log(
            Commit("Fix crash", "Map.cs", "Other.cs"),
            Commit("Sort the entries", "Map.cs"),
            Commit("Fix wrong result", "Map.cs"),
            Commit("init", "Map.cs", "Other.cs"));

        var hotspot = Assert.Single(Calc(log, minFixes: 2));

        Assert.Equal(("Map.cs", 4, 50), (hotspot.FileName, hotspot.Commits, hotspot.Percent));
        var date = new DateTimeOffset(2024, 1, 1, 0, 0, 0, TimeSpan.Zero);
        Assert.Equal(new[] { new Bugfix(date, "", "Fix crash"), new Bugfix(date, "", "Fix wrong result") }, hotspot.Fixes);
        Assert.Empty(Calc(log, minFixes: 3));
    }

    [Theory]
    [InlineData("Fix race condition (#132)")]
    [InlineData("fixed error handling")]
    [InlineData("A few BUGFIXES")]
    [InlineData("Hotfix/docker file permissions")]
    [InlineData("[Bug-Fix] The last page is skipped")]
    [InlineData("More bugs")]
    [InlineData("fix(api)!: the test client waits forever")]
    [InlineData("Search: fixing the \"last\" one")]
    [InlineData("Fix crash in the new feature: paging")]
    [InlineData("Fix tests and the order of the pages")]
    [InlineData("Paging and tests fixed")]
    [InlineData("Merged PR 12: Fix crash")]
    public void Recognizes_a_fix_by_its_message(string message) =>
        Assert.Equal(message, Assert.Single(Calc(Log(Commit(message, "Map.cs")), minFixes: 1)).Fixes.Single().Message);

    [Theory]
    [InlineData("Add a prefix, a suffix and fixtures")]
    [InlineData("Debug bug_report")]
    [InlineData("test: fix the tests")]
    [InlineData("Refactor!: fixed namespaces")]
    [InlineData("feat(api): paging; fix the number of pages")]
    [InlineData("Revert \"Fix race condition (#132)\" (#133)")]
    [InlineData("revert: fix race condition")]
    [InlineData("Fix the failing unit tests")]
    [InlineData("Another build fix. (#12)")]
    [InlineData("Compile errors fixed")]
    [InlineData("Merged PR 12: test: fix the tests")]
    [InlineData("Merged PR 13: Revert \"Fix crash\"")]
    [InlineData("Merged PR 14: Fix tests")]
    public void Other_commits_do_not_count(string message) =>
        Assert.Empty(Calc(Log(Commit(message, "Map.cs")), minFixes: 1));

    [Fact]
    public void The_type_of_a_conventional_commit_decides()
    {
        var types = "fix feat feature doc docs test tests chore build ci style refactor perf revert hotfix".Split(' ');
        var log = Log(types.Select(type => Commit($"{type}: fix it", $"{type}.cs")).ToArray());

        Assert.Equal(new[] { "fix.cs", "hotfix.cs" }, Calc(log, minFixes: 1).Select(hotspot => hotspot.FileName));
    }

    [Fact]
    public void The_largest_share_comes_first_and_then_the_larger_number()
    {
        var log = Log(new[]
        {
            Repeat(2, "Fix", "Few.cs"),
            Repeat(1, "change", "Few.cs"),
            Repeat(4, "Fix", "Often.cs", "All.cs"),
            Repeat(2, "change", "Often.cs"),
            Repeat(5, "Fix", "Rarely.cs"),
            Repeat(10, "change", "Rarely.cs"),
        }.SelectMany(commits => commits).ToArray());

        Assert.Equal(
            new[] { ("All.cs", 100, 4), ("Often.cs", 67, 4), ("Few.cs", 67, 2), ("Rarely.cs", 33, 5) },
            Calc(log, minFixes: 1).Select(hotspot => (hotspot.FileName, hotspot.Percent, hotspot.Fixes.Count)));

        static IEnumerable<string> Repeat(int times, string subject, params string[] files) =>
            Enumerable.Repeat(Commit(subject, files), times);
    }

    [Fact]
    public void Large_commits_are_no_fixes()
    {
        var others = Enumerable.Range(1, 29).Select(i => $"Other{i}.cs").ToArray();
        var log = Log(
            Commit("Fix the code style", others.Concat(new[] { "Map.cs", "Reduce.cs" }).ToArray()),
            Commit("Fix the order", others.Append("Map.cs").ToArray()));

        var hotspot = Calc(log, minFixes: 1).Single(hotspot => hotspot.FileName == "Map.cs");
        Assert.Equal(("Fix the order", 2), (hotspot.Fixes.Single().Message, hotspot.Commits));
    }

    [Fact]
    public void Only_the_files_of_today_count_under_their_current_name()
    {
        var log = Log(
            Commit("Fix it again", "Map.cs", "Deleted.cs", "app.ts"),
            Commit("rename", Renamed("Old.cs", "Map.cs")),
            Commit("Fix it", "Old.cs"));

        var hotspot = Assert.Single(Calc(log, minFixes: 1));
        Assert.Equal(("Map.cs", 2, 3), (hotspot.FileName, hotspot.Fixes.Count, hotspot.Commits));
    }

    [Fact]
    public void A_file_that_took_over_the_name_of_another_counts_once_per_commit()
    {
        var log = Log(
            Commit("the new one takes over the name", Renamed("NewMap.cs", "Map.cs")),
            Commit("remove the old one", "Map.cs"),
            Commit("Fix both", "Map.cs", "NewMap.cs"));

        var hotspot = Assert.Single(Calc(log, minFixes: 1));
        Assert.Equal((1, 3), (hotspot.Fixes.Count, hotspot.Commits));
    }

    [Fact]
    public void Limits_and_filters_apply()
    {
        var log = Log(
            Commit("Fix it", "Map.cs"),
            Commit("Fix [skip ci]", "Map.cs"),
            Commit("Fix the first version", "Map.cs"));
        var config = new Config { Filter = { Logs = { "[skip ci]" } } };

        Assert.Equal(2, Assert.Single(Calc(log, minFixes: 1, config)).Commits);
        Assert.Equal(1, Assert.Single(Calc(log, minFixes: 1, config, new Limits { LimitCommits = 2 })).Commits);
    }

    [Theory]
    [InlineData("", "Api/Db/Order.cs Api/Order.cs Web/Page.cs")]
    [InlineData("Api", "Api/Db/Order.cs Api/Order.cs")]
    [InlineData("Api/Db", "Api/Db/Order.cs")]
    [InlineData(@".\Api\Db\", "Api/Db/Order.cs")]
    [InlineData("Tests", "Tests/OrderTests.cs")]
    public void Files_in_no_module_only_count_if_somebody_asks_for_their_folder(string module, string expected)
    {
        var log = Log(Commit("Fix it", "Api/Db/Order.cs", "Api/Order.cs", "Tests/OrderTests.cs", "Web/Page.cs"));
        var config = new Config { Scopes = { "Api", "Web" } };

        Assert.Equal(expected, string.Join(' ', Calc(log, minFixes: 1, config, module: module).Select(hotspot => hotspot.FileName)));
    }

    private static List<BugfixHotspot> Calc(
        string log, int minFixes, Config? config = null, Limits? limits = null, string module = "")
    {
        config ??= new Config();
        if (config.Scopes.Count == 0) config.Scopes.Add(".");
        return BugfixHotspotAnalyzer.Calc(
            log, config, minFixes, module, limits ?? Limits.None, exists: file => file != "Deleted.cs");
    }
}
