using Detective.Core.Analysis;
using Detective.Core.Model;
using static Detective.Tests.GitLogParserTests;

namespace Detective.Tests;

public class HiddenCouplingTests
{
    [Fact]
    public void Finds_files_that_change_together_without_using_each_other()
    {
        var log = Log(
            Commit("fix both", "Map.cs", "Reduce.cs", "Other.cs"),
            Commit("fix only one", "Map.cs"),
            Commit("fix both", "Map.cs", "Reduce.cs"),
            Commit("init", "Map.cs", "Reduce.cs"));

        var pair = Assert.Single(Calc(log, minTogether: 3));

        Assert.Equal(new HiddenCoupling("Map.cs", "Reduce.cs", Together: 3, Commits: 4), pair);
        Assert.Equal(75, pair.Percent);
        Assert.Empty(Calc(log, minTogether: 4));
    }

    [Theory]
    [InlineData("Map.cs", "Reduce.cs")]
    [InlineData("Reduce.cs", "Map.cs")]
    public void Files_are_not_hidden_when_one_uses_the_other(string user, string used)
    {
        var log = Log(Commit("init", "Map.cs", "Reduce.cs"));
        var deps = new Dictionary<string, List<string>> { ["Map.cs"] = new(), ["Reduce.cs"] = new() };
        deps[user].Add(used);

        Assert.Empty(HiddenCouplingAnalyzer.Calc(log, deps, new Config { Scopes = { "." } }, minTogether: 1, Limits.None));
    }

    [Fact]
    public void The_largest_share_comes_first_and_a_small_one_does_not_count()
    {
        var log = Log(new[]
        {
            Repeat(4, "Map.cs", "Reduce.cs"),
            Repeat(2, "Map.cs", "Other.cs"),
            Repeat(8, "Other.cs"), // 2 of 14 commits with Map.cs
            Repeat(2, "One.cs", "Two.cs"),
        }.SelectMany(commits => commits).ToArray());

        Assert.Equal(
            new[] { ("One.cs", 100), ("Map.cs", 67) },
            Calc(log, minTogether: 2).Select(pair => (pair.FileA, pair.Percent)));

        static IEnumerable<string> Repeat(int times, params string[] files) =>
            Enumerable.Repeat(Commit("change", files), times);
    }

    [Fact]
    public void Large_commits_do_not_count()
    {
        var others = Enumerable.Range(1, 28).Select(i => $"Deleted{i}.cs");
        var log = Log(
            Commit("new code style", others.Concat(new[] { "Map.cs", "Reduce.cs", "Other.cs" }).ToArray()),
            Commit("feature", others.Concat(new[] { "Map.cs", "Reduce.cs" }).ToArray()));

        Assert.Equal(new HiddenCoupling("Map.cs", "Reduce.cs", 1, 1), Assert.Single(Calc(log, minTogether: 1)));
    }

    [Fact]
    public void Only_the_files_of_today_count_under_their_current_name()
    {
        var log = Log(
            Commit("change", "Map.cs", "Deleted.cs", "app.ts"),
            Commit("rename", Renamed("Old.cs", "Map.cs"), "Reduce.cs"),
            Commit("init", "Old.cs", "Reduce.cs"));

        var config = new Config { Filter = { Files = { "**/*.cs", "**/*.ts" } } };
        Assert.Equal(new HiddenCoupling("Map.cs", "Reduce.cs", 2, 3), Assert.Single(Calc(log, minTogether: 1, config)));
    }

    [Fact]
    public void A_file_that_took_over_the_name_of_another_counts_once_per_commit()
    {
        var log = Log(
            Commit("the new one takes over the name", Renamed("NewMap.cs", "Map.cs")),
            Commit("remove the old one", "Map.cs"),
            Commit("change both", "Map.cs", "NewMap.cs", "Reduce.cs"),
            Commit("change both", "Map.cs", "NewMap.cs", "Reduce.cs"));

        Assert.Equal(new HiddenCoupling("Map.cs", "Reduce.cs", 2, 4), Assert.Single(Calc(log, minTogether: 1)));
    }

    [Fact]
    public void Limits_and_filters_apply()
    {
        var log = Log(
            Commit("fix", "Map.cs", "Reduce.cs"),
            Commit("format", "Map.cs", "Reduce.cs"),
            Commit("init", "Map.cs", "Reduce.cs"));
        var config = new Config { Filter = { Logs = { "format" } } };

        Assert.Equal(2, Assert.Single(Calc(log, minTogether: 1, config)).Together);
        Assert.Equal(1, Assert.Single(Calc(log, minTogether: 1, config, new Limits { LimitCommits = 2 })).Together);
    }

    [Fact]
    public void Only_files_in_a_module_count()
    {
        var files = new[] { "Api/Order.cs", "App/OrderPage.cs", "Tests/OrderTests.cs" };
        var deps = files.ToDictionary(file => file, _ => new List<string>());
        IEnumerable<string> Pairs(params string[] scopes) => HiddenCouplingAnalyzer
            .Calc(Log(Commit("init", files)), deps, new Config { Scopes = scopes.ToList() }, minTogether: 1, Limits.None)
            .Select(pair => $"{pair.FileA} {pair.FileB}");

        Assert.Equal(3, Pairs("Api", "App", "Tests").Count());
        Assert.Equal(new[] { "Api/Order.cs App/OrderPage.cs" }, Pairs("Api", "App"));
        Assert.Empty(Pairs("Api"));
        Assert.Empty(Pairs());
    }

    private static List<HiddenCoupling> Calc(string log, int minTogether, Config? config = null, Limits? limits = null)
    {
        config ??= new Config();
        config.Scopes = new List<string> { "." };
        var deps = "Map.cs Reduce.cs Other.cs One.cs Two.cs".Split(' ').ToDictionary(file => file, _ => new List<string>());
        return HiddenCouplingAnalyzer.Calc(log, deps, config, minTogether, limits ?? Limits.None);
    }
}
