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
        Assert.Equal(
            """{"fileName":"A/One.cs","commits":2,"fixes":[{"date":"2025-01-31T12:00:00+01:00","message":"Fix \"next\""}],"percent":50}""",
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

        Assert.Equal("""{"commits":"1","hiddenCoupling":true,"bugfixHotspots":true}""", (await Get("status", repo.Path)).GetRawText());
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
                         "bugfix-hotspots", "code" })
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

        var trend = await _client.GetAsync("/api/trend-analysis/stream?maxCommits=100");
        Assert.Equal("text/event-stream", trend.Content.Headers.ContentType?.MediaType);
        var events = await trend.Content.ReadAsStringAsync();
        Assert.StartsWith("data: ", events);
        Assert.EndsWith("\n\n", events);
        var error = JsonDocument.Parse(events["data: ".Length..]).RootElement;
        Assert.Equal("error", error.GetProperty("type").GetString());
        Assert.Contains("not available", error.GetProperty("message").GetString());
    }

    private static string Url(string route, string repo) => $"/api/{route}?path={Uri.EscapeDataString(repo)}";

    private Task<JsonElement> Get(string route, string repo, string parameters = "") =>
        _client.GetFromJsonAsync<JsonElement>(Url(route, repo) + parameters);

    private static async Task<string?> MessageOf(HttpResponseMessage response) =>
        (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("message").GetString();

    private static IEnumerable<string?> Strings(JsonElement element, string property) =>
        element.GetProperty(property).EnumerateArray().Select(e => e.GetString());
}
