using System.Diagnostics;
using Detective.Core;
using Detective.Core.Model;
using Detective.ViewModels;
using Xunit;

namespace Detective.Tests;

public class EngineViewModelTests
{
    /// <summary>A two-module C# repo where Service.cs changes twice (a hotspot).</summary>
    private static TempGitRepo BuildSampleRepo()
    {
        var repo = new TempGitRepo();
        repo.Write("ProjA/ProjA.csproj", """
            <Project Sdk="Microsoft.NET.Sdk">
              <ItemGroup><ProjectReference Include="..\ProjB\ProjB.csproj" /></ItemGroup>
            </Project>
            """);
        repo.Write("ProjB/ProjB.csproj", "<Project Sdk=\"Microsoft.NET.Sdk\" />");
        repo.Write("ProjB/Helper.cs", "namespace ProjB; public class Helper { public int Bump(int i) => i + 1; }");
        repo.Write("ProjA/Service.cs", "namespace ProjA; public class Service { public int Calc(int x) => x; }");
        repo.Commit("init ProjA");

        // Second commit touches BOTH modules -> temporal coupling, and grows Service.cs complexity.
        repo.Write("ProjA/Service.cs", """
            namespace ProjA;
            using ProjB;
            public class Service
            {
                public int Calc(int x)
                {
                    var h = new Helper();
                    if (x > 0 && x < 100) { for (int i = 0; i < x; i++) { if (i % 2 == 0) x += h.Bump(i); } }
                    else if (x < 0) { x = -x; }
                    return x > 50 ? x : 0;
                }
            }
            """);
        repo.Commit("feature touching ProjA and ProjB");
        return repo;
    }

    [Fact]
    public void Engine_analyzes_dotnet_repository()
    {
        using var repo = BuildSampleRepo();
        var engine = new DetectiveEngine(new AnalysisOptions { Path = repo.Path });

        Assert.Equal(new[] { "ProjA", "ProjB" }, engine.Config.Scopes.ToArray());

        // Static coupling: ProjA depends on ProjB (Service uses Helper).
        var coupling = engine.Coupling();
        Assert.Equal(1, coupling.Matrix[0][1]);

        // Temporal coupling: the two modules changed together at least once.
        var change = engine.ChangeCoupling();
        Assert.True(change.Matrix[0][1] >= 1);

        // Hotspots: Service.cs changed twice and has real complexity.
        var hotspots = engine.Hotspots(new HotspotCriteria { Metric = ComplexityMetric.McCabe });
        var service = hotspots.Hotspots.Single(h => h.FileName == "ProjA/Service.cs");
        Assert.Equal(2, service.Commits);
        Assert.True(service.Complexity > 1);

        Assert.NotEmpty(engine.CodeMetrics());
    }

    [Fact]
    public void Aggregated_hotspot_count_is_total_scored_files()
    {
        using var repo = BuildSampleRepo();
        var engine = new DetectiveEngine(new AnalysisOptions { Path = repo.Path });

        var result = engine.AggregatedHotspots(new HotspotCriteria { Metric = ComplexityMetric.McCabe });

        Assert.NotEmpty(result.Aggregated);
        foreach (var row in result.Aggregated)
            Assert.Equal(row.CountOk + row.CountWarning + row.CountHotspot, row.Count);
    }

    [Fact]
    public async Task ViewModel_reactively_populates_and_recomputes()
    {
        using var repo = BuildSampleRepo();
        var vm = new DetectiveViewModel { RepoPathInput = repo.Path };

        await vm.AnalyzeAsync();

        Assert.Equal("Done — 2 modules, 2 hotspots.", vm.Status);
        Assert.Equal(2, vm.Modules.Count);
        Assert.Equal(2, vm.Coupling.Dimensions.Count);
        Assert.Equal(2, vm.Hotspots.Hotspots.Count);
        Assert.Equal(new CouplingPair("ProjA", "ProjB", 1), Assert.Single(vm.CouplingPairs));
        Assert.Equal(new CouplingPair("ProjA", "ProjB", 1), Assert.Single(vm.ChangeCouplingPairs));
        Assert.NotEmpty(vm.Code);

        // Live input: raising the min-score recomputes ONLY hotspots, reactively.
        var coupling = vm.Coupling;
        vm.MinScoreInput = 100_000;
        await WaitUntil(() => vm.Status == "Done — 2 modules, 0 hotspots.");
        Assert.Empty(vm.Hotspots.Hotspots);
        Assert.Same(coupling, vm.Coupling);
    }

    [Fact]
    public async Task ViewModel_applies_the_limits_as_they_are_entered()
    {
        using var repo = BuildSampleRepo();
        repo.Git("commit", "-q", "--amend", "--no-edit", "--date", "2001-01-01T00:00:00Z");
        var vm = new DetectiveViewModel { RepoPathInput = repo.Path };
        await vm.AnalyzeAsync();
        Assert.Equal(new[] { 2, 1 }, Commits());

        vm.LimitCommits = 1;
        await WaitUntil(() => Commits().SequenceEqual(new[] { 1 }));
        vm.LimitCommits = null;
        await WaitUntil(() => Commits().SequenceEqual(new[] { 2, 1 }));
        vm.LimitMonths = 12;
        await WaitUntil(() => Commits().SequenceEqual(new[] { 1, 1 }));

        int[] Commits() => vm.Hotspots.Hotspots.Select(h => h.Commits).ToArray();
    }

    [Fact]
    public async Task ViewModel_shows_hidden_coupling_from_the_chosen_number_of_commits_on()
    {
        using var repo = TempGitRepo.WithTwoProjects();
        for (var i = 2; i <= 4; i++)
        {
            repo.Write("A/One.cs", $"class One {{ int version = {i}; }}");
            repo.Write("B/Two.cs", $"class Two {{ int version = {i}; }}");
            repo.Commit("change both");
        }
        var vm = new DetectiveViewModel { RepoPathInput = repo.Path };
        await vm.AnalyzeAsync();
        Assert.Empty(vm.HiddenCoupling);
        var hotspots = vm.Hotspots;

        vm.MinTogetherInput = 4;
        await WaitUntil(() => vm.HiddenCoupling.Count == 1);
        Assert.Equal(new HiddenCoupling("A/One.cs", "B/Two.cs", Together: 4, Commits: 4), vm.HiddenCoupling[0]);
        Assert.Same(hotspots, vm.Hotspots);

        vm.LimitCommits = 3;
        await WaitUntil(() => vm.HiddenCoupling.Count == 0);
    }

    [Fact]
    public async Task ViewModel_shows_bugfix_hotspots_from_the_chosen_number_of_fixes_on()
    {
        using var repo = TempGitRepo.WithTwoProjects();
        repo.Write("A/One.cs", "class One { int next; }");
        repo.Commit("Fix it");
        var vm = new DetectiveViewModel { RepoPathInput = repo.Path };
        await vm.AnalyzeAsync();
        Assert.Empty(vm.BugfixHotspots);
        var hotspots = vm.Hotspots;

        vm.MinFixesInput = 1;
        await WaitUntil(() => vm.BugfixHotspots is [{ FileName: "A/One.cs", Fixes: [{ Message: "Fix it" }], Commits: 2 }]);
        Assert.Same(hotspots, vm.Hotspots);

        vm.LimitCommits = 1;
        await WaitUntil(() => vm.BugfixHotspots is [{ Commits: 1 }]);

        vm.RepoPathInput = Path.Combine(repo.Path, "missing");
        await vm.AnalyzeAsync();
        Assert.Empty(vm.BugfixHotspots);
    }

    [Fact]
    public async Task ViewModel_shows_how_files_became_more_complex()
    {
        using var repo = BuildSampleRepo();
        var vm = new DetectiveViewModel { RepoPathInput = repo.Path };
        Assert.Equal((0, ""), (vm.TrendRows.Count, vm.TrendPeriod));
        var states = new List<string>();
        vm.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(vm.Status)) states.Add(vm.Status); };
        await vm.AnalyzeAsync();

        Assert.Equal(new[] { "Working on Hidden Coupling ...", "Working on Trend Analysis ...", vm.Status }, states.TakeLast(3));
        Assert.StartsWith("2 commits on the main line since ", vm.TrendPeriod);
        Assert.Equal(new[] { "ProjA/Service.cs", "ProjB/Helper.cs" }, vm.TrendRows.Select(row => row.Trend.FileName));
        Assert.Equal(new[] { "feature touching ProjA and ProjB", "init ProjA" }, vm.TrendRows[0].Steps.Select(step => step.Message));
        var trends = vm.Trends;
        vm.MinScoreInput = 100_000;
        await WaitUntil(() => vm.Status == "Done — 2 modules, 0 hotspots.");
        Assert.Same(trends, vm.Trends);

        var changed = new List<string?>();
        vm.PropertyChanged += (_, e) => changed.Add(e.PropertyName);
        vm.LimitCommits = 1;
        await WaitUntil(() => vm.TrendPeriod.StartsWith("1 commit on the main line since "));
        Assert.Equal("ProjA/Service.cs", Assert.Single(vm.TrendRows).Trend.FileName);
        Assert.Contains(nameof(vm.TrendRows), changed);
        Assert.Contains(nameof(vm.TrendPeriod), changed);

        vm.RepoPathInput = Path.Combine(repo.Path, "missing");
        await vm.AnalyzeAsync();
        Assert.Equal((0, ""), (vm.TrendRows.Count, vm.TrendPeriod));
    }

    [Fact]
    public void The_line_of_a_trend_has_steps_at_the_commits()
    {
        var (day, start) = (DateTimeOffset.UnixEpoch, new FileState(2, 10));
        FileVersion Version(int number, int complexity, int rise) =>
            new(number, "", day.AddDays(number), "", $"commit {number}", 0, 0, new FileState(complexity, 10), rise);

        var old = TrendRow.From(new FileTrend("Old.cs", null, start, new(1, 10), [Version(2, 4, 2), Version(3, 1, -3)]), commits: 4);
        Assert.Equal(new[] { (0, .5), (.5, .5), (.5, 1), (.75, 1), (.75, .25), (1, .25) }, old.Line);
        Assert.Equal(new[] { new TrendStep(day.AddDays(3), 1, -3, "commit 3"), new TrendStep(day.AddDays(2), 4, 2, "commit 2") }, old.Steps);

        var simplified = TrendRow.From(new FileTrend("Simplified.cs", null, new(8, 10), new(4, 10), [Version(2, 4, -4)]), commits: 4);
        Assert.Equal(new[] { (0, 1), (.5, 1), (.5, .5), (1, .5) }, simplified.Line);

        // A new file has no line before the commit that added it, and it did not grow by being added.
        var added = TrendRow.From(new FileTrend("New.cs", day, start, new(8, 10), [Version(1, 2, 0), Version(3, 8, 6)]), commits: 4);
        Assert.Equal(new[] { (.25, .25), (.75, .25), (.75, 1), (1, 1) }, added.Line);
        Assert.Equal(new int?[] { 6, null }, added.Steps.Select(step => step.Difference));
    }

    [Fact]
    public async Task ViewModel_shows_the_real_authors()
    {
        using var repo = BuildSampleRepo();
        var vm = new DetectiveViewModel { RepoPathInput = repo.Path };
        await vm.AnalyzeAsync();

        vm.ByUserInput = true;

        await WaitUntil(() => vm.TeamRows.Count == 2 && vm.TeamRows.All(row => row.Team == "Test User"));
    }

    /// <summary>MemoizR loses track of a memo's inputs when a garbage collection hits its evaluation.</summary>
    [Fact]
    public async Task ViewModel_follows_its_inputs_despite_garbage_collections()
    {
        using var repo = BuildSampleRepo();
        using var stop = new CancellationTokenSource();
        var collector = Task.Run(() =>
        {
            // The pause lets the other threads run: every update still sees several collections.
            while (!stop.IsCancellationRequested) { GC.Collect(); Thread.Sleep(1); }
        });
        try
        {
            var vm = new DetectiveViewModel { RepoPathInput = repo.Path };
            await vm.AnalyzeAsync();

            for (var i = 0; i < 5; i++)
            {
                vm.MinScoreInput = 100_000;
                await WaitUntil(() => vm.Hotspots.Hotspots.Count == 0);
                vm.MinScoreInput = 0;
                await WaitUntil(() => vm.Hotspots.Hotspots.Count == 2);
            }
        }
        finally
        {
            stop.Cancel();
            await collector;
        }
    }

    [Fact]
    public async Task ViewModel_says_that_a_shallow_clone_lacks_earlier_changes()
    {
        using var repo = BuildSampleRepo();
        using var clone = repo.ShallowClone(1);
        var vm = new DetectiveViewModel { RepoPathInput = clone.Path };

        await vm.AnalyzeAsync();

        Assert.StartsWith("Done — 2 modules, 0 hotspots. This clone is shallow: it lacks changes up to ", vm.Status);
    }

    [Fact]
    public async Task ViewModel_reports_failures_and_recovers_from_them()
    {
        using var good = BuildSampleRepo();
        using var noCommits = new TempGitRepo();
        noCommits.Write("ProjC/ProjC.csproj", "<Project Sdk=\"Microsoft.NET.Sdk\" />");
        noCommits.Write("ProjC/Only.cs", "class Only { }");
        using var brokenConfig = BuildSampleRepo();
        brokenConfig.Write(".detective/dotnet/config.json", "{ \"scopes\": [");
        var missing = Path.Combine(good.Path, "missing", "folder");
        var vm = new DetectiveViewModel();

        for (var i = 0; i < 2; i++)
        {
            await Analyze(good.Path);
            Assert.Equal("Done — 2 modules, 2 hotspots.", vm.Status);
            Assert.NotEmpty(vm.TeamRows);
            Assert.NotEmpty(vm.ChangeCouplingPairs);

            // The static analyses do not need the git log.
            await Analyze(noCommits.Path);
            Assert.StartsWith(
                "Hotspots, Bugfix Hotspots, Change Coupling, Team Alignment, Hidden Coupling, Trend Analysis failed: git log failed: ", vm.Status);
            Assert.Empty(vm.Hotspots.Hotspots);
            Assert.Equal((0, ""), (vm.TrendRows.Count, vm.TrendPeriod));
            Assert.Empty(vm.TeamRows);
            Assert.Equal(new[] { "ProjC" }, vm.Modules);

            await Analyze(brokenConfig.Path);
            Assert.Contains("config.json is not a valid configuration", vm.Status);
            Assert.Empty(vm.Modules);
            Assert.Empty(vm.Code);

            await Analyze(missing);
            Assert.Equal($"'{missing}' is not a git repository.", vm.Status);
        }

        Task Analyze(string path)
        {
            vm.RepoPathInput = path;
            return vm.AnalyzeAsync();
        }
    }

    private static async Task WaitUntil(Func<bool> condition)
    {
        var sw = Stopwatch.StartNew();
        while (!condition())
        {
            Assert.True(sw.ElapsedMilliseconds < 15000, "The expected state was not reached in time.");
            await Task.Delay(20);
        }
    }
}
