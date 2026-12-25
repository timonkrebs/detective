using Detective.Core;
using Detective.Core.Analysis;
using Detective.Core.Model;
using System.Collections.Concurrent;
using System.Text.Json;

var builder = WebApplication.CreateBuilder(args);

// Listen on :3334 by default — the port apps/frontend/proxy.conf.json already targets.
builder.WebHost.UseUrls(Environment.GetEnvironmentVariable("ASPNETCORE_URLS") ?? "http://localhost:3334");

builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen();
builder.Services.AddCors(o => o.AddDefaultPolicy(p =>
    p.WithOrigins("http://localhost:4300").AllowAnyHeader().AllowAnyMethod()));

var app = builder.Build();

// The repo this API analyzes. Defaults to the one around the CWD (like the original
// Node backend); override per-request with ?path= or globally with DETECTIVE_REPO.
// The engine refuses folders outside of git, so a request cannot create files just anywhere.
var defaultRepo = Environment.GetEnvironmentVariable("DETECTIVE_REPO") ?? Directory.GetCurrentDirectory();
var engines = new ConcurrentDictionary<string, DetectiveEngine>();
DetectiveEngine EngineFor(HttpRequest req)
{
    var path = req.Query["path"].ToString();
    var key = string.IsNullOrWhiteSpace(path) ? defaultRepo : Path.GetFullPath(path);
    return engines.GetOrAdd(key, p => new DetectiveEngine(new AnalysisOptions { Path = p }));
}

static int? Positive(HttpRequest req, string name) => int.TryParse(req.Query[name], out var n) && n > 0 ? n : null;

static Limits LimitsFrom(HttpRequest req) =>
    new() { LimitCommits = Positive(req, "limitCommits"), LimitMonths = Positive(req, "limitMonths") };

static int MinTogetherFrom(HttpRequest req) => Positive(req, "minTogether") ?? HiddenCouplingAnalyzer.DefaultMinTogether;

static int MinFixesFrom(HttpRequest req) => Positive(req, "minFixes") ?? BugfixHotspotAnalyzer.DefaultMinFixes;

static HotspotCriteria CriteriaFrom(HttpRequest req) => new()
{
    MinScore = int.TryParse(req.Query["minScore"], out var s) ? s : -1,
    Module = req.Query["module"].ToString(),
    Metric = Enum.TryParse<ComplexityMetric>(req.Query["metric"], ignoreCase: true, out var m)
        ? m : ComplexityMetric.McCabe,
};

// Wrap a synchronous analysis so a bad repo path / git error becomes a clean 500.
// The Angular app shows the "message" of an error response to the user.
IResult Run<T>(HttpRequest req, Func<DetectiveEngine, T> analysis)
{
    try { return Results.Ok(analysis(EngineFor(req))); }
    catch (Exception e) { return Results.Json(new { message = e.Message }, statusCode: 500); }
}

app.UseCors();
app.UseSwagger();
app.UseSwaggerUI();

// ---- Config -----------------------------------------------------------------
app.MapGet("/api/config", (HttpRequest req) => Run(req, e => e.Config));
app.MapPost("/api/config", (HttpRequest req, Config config) =>
    Run(req, e => { e.SaveConfig(config); return new { }; }));

// ---- Status & cache ---------------------------------------------------------
// The Angular app has pages for the hidden coupling and the bugfix hotspots, but shows them only if the
// backend offers these analyses: the original one does not.
app.MapGet("/api/status", (HttpRequest req) =>
    Run(req, e => new { commits = e.CommitCount(), hiddenCoupling = true, bugfixHotspots = true }));
app.MapGet("/api/cache/log", (HttpRequest req) => Run(req, e => new { isStale = e.IsStale() }));
app.MapMethods("/api/cache/log/update", new[] { "GET", "POST" },
    (HttpRequest req) => Run(req, e => { e.FillCache(); return new { }; }));

// ---- Analyses (1:1 with the engine) -----------------------------------------
app.MapGet("/api/modules", (HttpRequest req) => Run(req, e => e.ModuleInfo()));
app.MapGet("/api/folders", (HttpRequest req) => Run(req, e => e.Folders()));
app.MapGet("/api/coupling", (HttpRequest req) => Run(req, e => e.Coupling()));
app.MapGet("/api/change-coupling", (HttpRequest req) => Run(req, e => e.ChangeCoupling(LimitsFrom(req))));
app.MapGet("/api/hidden-coupling", (HttpRequest req) => Run(req, e => e.HiddenCoupling(MinTogetherFrom(req), LimitsFrom(req))));
app.MapGet("/api/team-alignment", (HttpRequest req) =>
    Run(req, e => e.TeamAlignment(req.Query["byUser"] == "true", LimitsFrom(req))));
app.MapGet("/api/hotspots", (HttpRequest req) => Run(req, e => e.Hotspots(CriteriaFrom(req), LimitsFrom(req))));
app.MapGet("/api/hotspots/aggregated", (HttpRequest req) =>
    Run(req, e => e.AggregatedHotspots(CriteriaFrom(req), LimitsFrom(req))));
app.MapGet("/api/bugfix-hotspots", (HttpRequest req) =>
    Run(req, e => e.BugfixHotspots(MinFixesFrom(req), req.Query["module"].ToString(), LimitsFrom(req))));
app.MapGet("/api/code", (HttpRequest req) => Run(req, e => e.CodeMetrics()));

// ---- Not ported: trend analysis and its x-ray dialog ------------------------
// The trend page listens to an event stream and shows the message of an "error" event.
var noTrendAnalysis = JsonSerializer.Serialize(new
{
    type = "error",
    message = "Trend analysis is not available in the .NET version of Detective.",
    progress = 0,
});
app.MapGet("/api/trend-analysis/stream", () => Results.Text($"data: {noTrendAnalysis}\n\n", "text/event-stream"))
    .ExcludeFromDescription();

// Otherwise the fallback below would answer unknown API calls with the Angular app and status 200.
app.Map("/api/{**rest}", (HttpRequest req) => Results.Json(
        new { message = $"{req.Path} is not available in the .NET version of Detective." }, statusCode: 404))
    .ExcludeFromDescription();

// ---- SPA hosting (prod): serve the built Angular app from wwwroot -----------
app.UseDefaultFiles();
app.UseStaticFiles();
app.MapFallbackToFile("index.html");

app.Run();

// Lets the tests start the API.
public partial class Program;
