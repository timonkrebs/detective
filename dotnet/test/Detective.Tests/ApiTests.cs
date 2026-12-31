using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;

namespace Detective.Tests;

/// <summary>What the Angular app relies on beyond the analyses themselves.</summary>
public class ApiTests : IClassFixture<WebApplicationFactory<Program>>
{
    private readonly HttpClient _client;

    public ApiTests(WebApplicationFactory<Program> api) => _client = api.CreateClient();

    [Fact]
    public async Task Selecting_a_folder_applies_without_a_restart()
    {
        using var repo = TempGitRepo.WithTwoProjects();
        var folders = await Get("folders", repo.Path);
        Assert.Equal(new[] { "A", "B" }, folders.EnumerateArray().Select(f => f.GetProperty("path").GetString()));
        Assert.Equal(new[] { "A", "B" }, Strings(await Get("coupling", repo.Path), "dimensions"));
        Assert.Single((await Get("hidden-coupling", repo.Path, "&minTogether=1")).EnumerateArray());

        // The folder tree sends the whole config back, including the "focus" only the app knows.
        var response = await _client.PostAsJsonAsync(Url("config", repo.Path), new { scopes = new[] { "B" }, focus = "B" });
        response.EnsureSuccessStatusCode();

        Assert.Equal(new[] { "B" }, Strings(await Get("coupling", repo.Path), "dimensions"));
        Assert.Empty((await Get("hidden-coupling", repo.Path, "&minTogether=1")).EnumerateArray());
        Assert.Equal("B", (await Get("config", repo.Path)).GetProperty("focus").GetString());
    }

    [Fact]
    public async Task The_folder_tree_has_a_module_that_only_the_configuration_knows()
    {
        using var repo = TempGitRepo.WithTwoProjects();
        await _client.PostAsJsonAsync(Url("config", repo.Path), new { scopes = new[] { "." } });

        var folders = await Get("folders", repo.Path);
        Assert.Equal(new[] { ".", "A", "B" }, folders.EnumerateArray().Select(f => f.GetProperty("path").GetString()));
    }

    [Fact]
    public async Task Hidden_coupling_takes_a_minimum_number_of_commits()
    {
        using var repo = TempGitRepo.WithTwoProjects();

        Assert.Empty((await Get("hidden-coupling", repo.Path)).EnumerateArray());

        var pair = Assert.Single((await Get("hidden-coupling", repo.Path, "&minTogether=1")).EnumerateArray());
        Assert.Equal("""{"fileA":"A/One.cs","fileB":"B/Two.cs","together":1,"commits":1,"percent":100}""", pair.GetRawText());
    }

    [Fact]
    public async Task Bugfix_hotspots_name_the_fixes_and_take_a_minimum_number_of_them()
    {
        using var repo = TempGitRepo.WithTwoProjects();
        repo.Write("A/One.cs", "class One { int next; }");
        repo.Git("commit", "-q", "-a", "-m", "Fix \"next\"", "--date", "2025-01-31T12:00:00+0100");

        Assert.Empty((await Get("bugfix-hotspots", repo.Path)).EnumerateArray());
        Assert.Empty((await Get("bugfix-hotspots", repo.Path, "&minFixes=1&module=B")).EnumerateArray());

        var hotspot = Assert.Single((await Get("bugfix-hotspots", repo.Path, "&minFixes=1")).EnumerateArray());
        var commit = repo.Git("rev-parse", "HEAD").Trim();
        Assert.Equal(
            $$"""{"fileName":"A/One.cs","commits":2,"fixes":[{"date":"2025-01-31T12:00:00+01:00","commit":"{{commit}}","message":"Fix \"next\""}],"percent":50}""",
            hotspot.GetRawText());

        hotspot = Assert.Single((await Get("bugfix-hotspots", repo.Path, "&minFixes=1&limitCommits=1")).EnumerateArray());
        Assert.Equal(1, hotspot.GetProperty("commits").GetInt32());

        File.Delete(Path.Combine(repo.Path, "A/One.cs"));
        Assert.Empty((await Get("bugfix-hotspots", repo.Path, "&minFixes=1")).EnumerateArray());
    }

    [Fact]
    public async Task The_status_offers_the_pages_that_only_this_backend_has()
    {
        using var repo = TempGitRepo.WithTwoProjects();

        Assert.Equal(
            """{"commits":"1","hiddenCoupling":true,"bugfixHotspots":true,"xRay":false,"note":null}""", (await Get("status", repo.Path)).GetRawText());
    }

    [Fact]
    public async Task The_status_says_that_a_shallow_clone_lacks_earlier_changes()
    {
        using var repo = TempGitRepo.WithTwoProjects();
        repo.Change("change", ("A/One.cs", "class One { int x; }"));
        using var clone = repo.ShallowClone(1);

        Assert.StartsWith("This clone is shallow", (await Get("status", clone.Path)).GetProperty("note").GetString());
    }

    [Fact]
    public async Task The_trend_has_the_shape_the_page_expects()
    {
        using var repo = RepoWithTrend(out var latest);

        var trend = await Get("trend-analysis", repo.Path, "&maxCommits=1");

        // The page keeps the order of the files, sorts the points by their numbers, and compares the last one with the first one.
        Assert.Equal(
            $$$"""
              {"files":[{"filePath":"A.cs","changeFrequency":0,"averageComplexity":1,"averageSize":2,"totalChanges":0,"isNew":false,"commits":[],"complexityTrend":[],"sizeTrend":[]},{"filePath":"B.cs","changeFrequency":1,"averageComplexity":3,"averageSize":4,"totalChanges":5,"isNew":false,"commits":[{"commitHash":"{{{latest}}}","date":"2025-01-31T11:00:00Z","author":"Test User","message":"Add \"rules\"","linesAdded":4,"linesRemoved":1,"totalLines":4,"complexity":3}],"complexityTrend":[{"commit":"start","date":"2025-01-01T11:00:00Z","number":0,"complexity":1},{"commit":"{{{latest}}}","date":"2025-01-31T11:00:00Z","number":1,"complexity":3}],"sizeTrend":[{"commit":"start","date":"2025-01-01T11:00:00Z","lines":1},{"commit":"{{{latest}}}","date":"2025-01-31T11:00:00Z","lines":4}]},{"filePath":"C.cs","changeFrequency":1,"averageComplexity":1,"averageSize":1,"totalChanges":1,"isNew":true,"commits":[{"commitHash":"{{{latest}}}","date":"2025-01-31T11:00:00Z","author":"Test User","message":"Add \"rules\"","linesAdded":1,"linesRemoved":0,"totalLines":1,"complexity":1}],"complexityTrend":[{"commit":"{{{latest}}}","date":"2025-01-31T11:00:00Z","number":1,"complexity":1}],"sizeTrend":[{"commit":"{{{latest}}}","date":"2025-01-31T11:00:00Z","lines":1}]}],"summary":{"commitsAnalyzed":1,"filesAnalyzed":2}}
              """,
            trend.GetRawText());

        Assert.Equal(trend.GetRawText(), (await Get("trend-analysis", repo.Path, "&limitCommits=1")).GetRawText());
        Assert.Equal(
            new[] { "2025-01-01T11:00:00Z", "2025-01-31T11:00:00Z" },
            (await Get("trend-analysis", repo.Path)).GetProperty("files")[1].GetProperty("sizeTrend").EnumerateArray().Select(point => point.GetProperty("date").GetString()));
    }

    [Fact]
    public async Task Only_zero_stands_for_the_whole_history_of_the_trend()
    {
        using var repo = RepoWithTrend(out _);
        for (var i = 0; i < 99; i++) repo.Git("commit", "-q", "--allow-empty", "-m", "empty");

        foreach (var (parameters, expected) in new[]
                 {
                     ("", 100), ("&maxCommits=0", 101), ("&limitCommits=0", 101), ("&maxCommits=7&limitCommits=0", 7), ("&maxCommits=-1", 100), ("&maxCommits=all", 100),
                 })
            Assert.Equal(expected, (await Get("trend-analysis", repo.Path, parameters)).GetProperty("summary").GetProperty("commitsAnalyzed").GetInt32());
    }

    [Fact]
    public async Task The_trend_page_is_told_about_the_progress_and_the_result()
    {
        using var repo = RepoWithTrend(out _);

        var events = await Events("trend-analysis/stream", repo.Path, "&maxCommits=1");

        Assert.True(events.Count >= 2);
        Assert.All(events.SkipLast(1), progress => Assert.Equal("progress", progress.GetProperty("type").GetString()));
        Assert.Equal((0, "Reading the history ..."), (events[0].GetProperty("progress").GetInt32(), events[0].GetProperty("message").GetString()));
        Assert.Equal("final_result", events[^1].GetProperty("type").GetString());
        Assert.Equal(100, events[^1].GetProperty("progress").GetInt32());
        Assert.StartsWith("1 commit on the main line since ", events[^1].GetProperty("message").GetString());
        Assert.Equal((await Get("trend-analysis", repo.Path, "&maxCommits=1")).GetRawText(), events[^1].GetProperty("data").GetRawText());
    }

    [Fact]
    public async Task The_trend_page_is_told_what_went_wrong()
    {
        using var repo = new TempGitRepo();
        var missing = Path.Combine(repo.Path, "missing");

        foreach (var (path, expected) in new[] { (missing, $"'{missing}' is not a git repository."), (repo.Path, "git log failed: ") })
        {
            var error = (await Events("trend-analysis/stream", path))[^1];
            Assert.Equal("error", error.GetProperty("type").GetString());
            Assert.StartsWith(expected, error.GetProperty("message").GetString());
        }
    }

    /// <summary>One month after the first commit, B.cs changed and C.cs was added.</summary>
    private static TempGitRepo RepoWithTrend(out string latest)
    {
        var repo = new TempGitRepo();
        repo.Write("A.cs", "class A { }\n");
        repo.Write("B.cs", "class B { }");
        repo.Commit("init", new DateTimeOffset(2025, 1, 1, 12, 0, 0, TimeSpan.FromHours(1)));
        repo.Write("B.cs", "class B\n{\n    bool Of(int a) => a > 0 && a < 9 ? true : false;\n}");
        repo.Write("C.cs", "class C { }");
        repo.Commit("Add \"rules\"", new DateTimeOffset(2025, 1, 31, 3, 0, 0, TimeSpan.FromHours(-8)));
        latest = repo.Git("rev-parse", "HEAD")[..8];
        return repo;
    }

    /// <summary>The page only listens to events without a name.</summary>
    private async Task<List<JsonElement>> Events(string route, string repo, string parameters = "")
    {
        var response = await _client.GetAsync(Url(route, repo) + parameters);
        Assert.Equal((HttpStatusCode.OK, "text/event-stream"), (response.StatusCode, response.Content.Headers.ContentType?.MediaType));
        var text = await response.Content.ReadAsStringAsync();
        Assert.EndsWith("\n\n", text);
        return text.Split("\n\n", StringSplitOptions.RemoveEmptyEntries).Select(message =>
        {
            Assert.StartsWith("data: ", message);
            return JsonDocument.Parse(message["data: ".Length..]).RootElement;
        }).ToList();
    }

    [Fact]
    public async Task Errors_have_a_message_the_app_can_show()
    {
        using var repo = TempGitRepo.WithTwoProjects();
        repo.Write(".detective/dotnet/config.json", "{");

        var response = await _client.GetAsync(Url("coupling", repo.Path));

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.Contains("not a valid configuration", await MessageOf(response));
    }

    [Fact]
    public async Task Requests_leave_nothing_behind_outside_of_git()
    {
        var folder = Directory.CreateTempSubdirectory("det-test-");
        try
        {
            foreach (var route in new[] { "config", "status", "cache/log", "cache/log/update", "modules", "folders", "coupling",
                         "change-coupling", "hidden-coupling", "team-alignment", "hotspots", "hotspots/aggregated",
                         "bugfix-hotspots", "trend-analysis", "code" })
            {
                foreach (var path in new[] { folder.FullName, Path.Combine(folder.FullName, "missing") })
                {
                    var response = await _client.GetAsync(Url(route, path));
                    Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
                    Assert.Equal($"'{path}' is not a git repository.", await MessageOf(response));
                }
            }
            await _client.PostAsJsonAsync(Url("config", folder.FullName), new { scopes = new[] { "A" } });

            Assert.Empty(folder.GetFileSystemInfos());
        }
        finally { folder.Delete(recursive: true); }
    }

    [Fact]
    public async Task What_is_not_ported_says_so()
    {
        var xRay = await _client.GetAsync("/api/x-ray?file=A/One.cs");
        Assert.Equal(HttpStatusCode.NotFound, xRay.StatusCode);
        Assert.Contains("/api/x-ray is not available", await MessageOf(xRay));
    }

    private static string Url(string route, string repo) => $"/api/{route}?path={Uri.EscapeDataString(repo)}";

    private Task<JsonElement> Get(string route, string repo, string parameters = "") =>
        _client.GetFromJsonAsync<JsonElement>(Url(route, repo) + parameters);

    private static async Task<string?> MessageOf(HttpResponseMessage response) =>
        (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("message").GetString();

    private static IEnumerable<string?> Strings(JsonElement element, string property) =>
        element.GetProperty(property).EnumerateArray().Select(e => e.GetString());
}
