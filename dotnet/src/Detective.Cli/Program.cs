using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.Json;
using Detective.Core;
using Detective.Core.Analysis;
using Detective.Core.Model;
using Detective.Mcp;

var stopped = new ManualResetEventSlim();
using var interrupted = PosixSignalRegistration.Create(PosixSignal.SIGINT, Stop); // Ctrl+C
using var terminated = PosixSignalRegistration.Create(PosixSignal.SIGTERM, Stop);
using var closed = PosixSignalRegistration.Create(PosixSignal.SIGHUP, Stop); // the window

try
{
    var options = CliOptions.Parse(args);
    if (options.ShowHelp) CliOptions.PrintUsage();
    else if (options.Mcp) await ServeAssistant(options);
    else if (options.Check != string.Empty) return Check(options);
    else Analyze(options);
    return 0;
}
catch (Exception e)
{
    // Ctrl+C also ends Git. That it failed can be known before the signal arrives here, but is not what went wrong.
    if (!stopped.Wait(100)) Console.Error.WriteLine(GitHub.IsRunning ? GitHub.Annotation("error", e.Message) : $"error: {e.Message}");
    return 1;
}
finally
{
    // The signal is about to end the program. From that, the shell knows that it has to stop a script as well.
    if (stopped.IsSet) Thread.Sleep(2000);
}

void Stop(PosixSignalContext signal)
{
    stopped.Set();
    DetectiveEngine.StopAll();
}

static async Task ServeAssistant(CliOptions options)
{
    // Assistants commit what they find in the working tree: it must not contain any new files.
    var repository = new AnalysisOptions { Path = options.Path, DemoMode = options.Demo, ReadOnly = true };
    Console.Error.WriteLine($"Detective .NET — MCP server for {repository.ResolvedPath}, waiting for a client on the standard input");
    await DetectiveMcp.RunAsync(repository);
}

static int Check(CliOptions options)
{
    var engine = new DetectiveEngine(new AnalysisOptions { Path = options.Path, ReadOnly = true }); // a new file would be a change, too
    var result = engine.Check(options.Check, options.Limits);

    Console.Error.WriteLine($"Detective .NET — comparing {engine.RepoPath} with {result.Base[..7]} on {options.Check}");
    WriteNote(engine.NoteOnHistory());
    WriteNote(result.NoteOnCode());

    var writer = new ResultWriter(options.Json);
    writer.Check(result);
    writer.Finish();
    return result.NewViolations.Count > 0 ? 2 : 0;
}

static void Analyze(CliOptions options)
{
    var engine = new DetectiveEngine(new AnalysisOptions { Path = options.Path, DemoMode = options.Demo });

    Console.Error.WriteLine($"Detective .NET — analyzing {engine.RepoPath}");
    Console.Error.WriteLine($"Modules (scopes): {engine.Config.Scopes.Count}");

    if (options.FillCache)
    {
        Console.Error.WriteLine("Filling git log cache ...");
        engine.FillCache();
    }

    if (options.Analysis is not ("coupling" or "code")) WriteNote(engine.NoteOnHistory()); // these two do not look at it

    var limits = options.Limits;
    var criteria = new HotspotCriteria { Module = options.Module, MinScore = options.MinScore, Metric = options.Metric };
    var writer = new ResultWriter(options.Json);
    bool Wanted(string analysis) => options.Analysis == analysis || options.Analysis == "all";

    if (Wanted("coupling")) writer.Coupling(engine.Coupling());
    if (Wanted("change-coupling")) writer.ChangeCoupling(engine.ChangeCoupling(limits));
    if (Wanted("hidden-coupling")) writer.HiddenCoupling(engine.HiddenCoupling(options.MinTogether, limits));
    if (Wanted("team-alignment")) writer.TeamAlignment(engine.TeamAlignment(options.ByUser, limits));
    if (Wanted("hotspots")) writer.Hotspots(engine.Hotspots(criteria, limits));
    if (Wanted("bugfix-hotspots")) writer.BugfixHotspots(engine.BugfixHotspots(options.MinFixes, options.Module, limits));
    if (Wanted("trend-analysis")) writer.TrendAnalysis(engine.Trends(options.Module, limits));
    if (Wanted("code")) writer.Code(engine.CodeMetrics());
    writer.Finish();
}

// Without the whole history, few or no results do not mean that everything is fine.
static void WriteNote(string? note)
{
    if (note != null) Console.Error.WriteLine($"note: {note}");
}

/// <summary>Parsed command-line options.</summary>
internal sealed class CliOptions
{
    public string Path = string.Empty;
    public string Analysis = "all";
    public string Check = string.Empty;
    public bool Mcp;
    public int? LimitCommits;
    public int LimitMonths;
    public int MinScore;
    public int MinTogether = HiddenCouplingAnalyzer.DefaultMinTogether;
    public int MinFixes = BugfixHotspotAnalyzer.DefaultMinFixes;
    public ComplexityMetric Metric = ComplexityMetric.McCabe;
    public string Module = string.Empty;
    public bool ByUser;
    public bool Json;
    public bool Demo;
    public bool FillCache;
    public bool ShowHelp;

    public Limits Limits => new() { LimitCommits = LimitCommits, LimitMonths = LimitMonths };

    public static CliOptions Parse(string[] args)
    {
        var o = new CliOptions();
        for (var i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--path" or "-p": o.Path = Value(args, ref i); break;
                case "--analysis" or "-a":
                    o.Analysis = OneOf(args, ref i, "coupling", "change-coupling", "hidden-coupling", "hotspots", "bugfix-hotspots",
                        "team-alignment", "trend-analysis", "code", "all");
                    break;
                case "--check" or "-c":
                    o.Check = Value(args, ref i);
                    if (o.Check.Length == 0) throw new ArgumentException("--check needs a value"); // the variable of a script is empty
                    break;
                case "--mcp": o.Mcp = true; break;
                case "--limit-commits": o.LimitCommits = Number(args, ref i, min: 0); break;
                case "--limit-months": o.LimitMonths = Number(args, ref i, min: 0); break;
                case "--min-score": o.MinScore = Number(args, ref i, min: -1); break;
                case "--min-together": o.MinTogether = Number(args, ref i, min: 1); break;
                case "--min-fixes": o.MinFixes = Number(args, ref i, min: 1); break;
                case "--metric": o.Metric = Enum.Parse<ComplexityMetric>(OneOf(args, ref i, Enum.GetNames<ComplexityMetric>())); break;
                case "--module" or "-m": o.Module = Value(args, ref i); break;
                case "--by-user": o.ByUser = true; break;
                case "--json": o.Json = true; break;
                case "--demo": o.Demo = true; break;
                case "--fill-cache": o.FillCache = true; break;
                case "--help" or "-h": o.ShowHelp = true; break;
                case var path when o.Path == string.Empty && !path.StartsWith('-'): o.Path = path; break;
                default: throw new ArgumentException($"unknown argument '{args[i]}', see --help");
            }
        }
        // The assistant decides about everything else in each of its questions.
        if (o.Mcp && !o.ShowHelp && args.FirstOrDefault(arg => arg.StartsWith('-') && arg is not ("--mcp" or "--path" or "-p" or "--demo")) is { } other)
            throw new ArgumentException($"{other} has no effect together with --mcp");
        return o;
    }

    private static string Value(string[] args, ref int i)
    {
        var option = args[i++];
        return i < args.Length && !args[i].StartsWith("--") ? args[i] : throw new ArgumentException($"{option} needs a value");
    }

    private static int Number(string[] args, ref int i, int min)
    {
        var (option, value) = (args[i], Value(args, ref i));
        return int.TryParse(value, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var number) && number >= min
            ? number
            : throw new ArgumentException($"{option} needs a whole number from {min} on, not '{value}'");
    }

    private static string OneOf(string[] args, ref int i, params string[] choices)
    {
        var (option, value) = (args[i], Value(args, ref i));
        return choices.FirstOrDefault(choice => choice.Equals(value, StringComparison.OrdinalIgnoreCase))
               ?? throw new ArgumentException($"{option} must be one of {string.Join(", ", choices)}, not '{value}'");
    }

    public static void PrintUsage()
    {
        Console.WriteLine(
            """
            Detective .NET — forensic code analysis for .NET and Angular repositories.

            Usage: detective [--path <dir>] [--analysis <name> | --check <branch> | --mcp] [options]

              -p, --path <dir>        Repository to analyze (default: current dir)
              -a, --analysis <name>   coupling | change-coupling | hidden-coupling |
                                      hotspots | bugfix-hotspots | team-alignment |
                                      trend-analysis | code | all (default: all)
              -c, --check <branch>    Check what changed since the current branch left
                                      <branch>, such as origin/main, instead: were
                                      files forgotten that nearly always change along,
                                      do new dependencies break a rule? If so, the
                                      exit code is 2. Includes uncommitted changes.
                  --mcp               Serve an AI assistant, such as Claude Code or
                                      Codex, on the standard input and output. Only
                                      --path and --demo go with it.
                  --limit-commits <n> Only consider the most recent <n> commits
                                      (default: 0, that is all; trend analysis
                                      without any limit: 100)
                  --limit-months <n>  Only consider commits from the last <n> months
                  --min-score <n>     Hotspot score threshold (default: 0;
                                      -1 includes files that no longer exist)
                  --min-together <n>  Hidden coupling threshold: commits that changed
                                      both files (default: 5)
                  --min-fixes <n>     Bugfix hotspot threshold: commits that fixed a
                                      bug in the file (default: 3)
                  --metric <m>        McCabe | Length  (hotspot complexity)
              -m, --module <scope>    Restrict both kinds of hotspots and the trend
                                      analysis to a module, or to any other folder
                                      with everything in it. With /** at the end of
                                      a module, the ones inside of it count, too.
                  --by-user           Team alignment broken down by user
                  --demo              Anonymize authors with demo users
                  --fill-cache        Force-refresh the git log cache
                  --json              Emit JSON instead of tables; with "all", one
                                      object with the result of each analysis
              -h, --help              Show this help
            """);
    }
}

/// <summary>Renders analysis results as either JSON or compact tables.</summary>
internal sealed class ResultWriter
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };
    private readonly bool _json;
    private readonly Dictionary<string, object> _results = new();

    public ResultWriter(bool json) => _json = json;

    /// <summary>Starts a table, or keeps the result for the JSON document and returns false.</summary>
    private bool Table(string name, string title, object result)
    {
        if (_json)
        {
            _results.Add(name, result);
            return false;
        }
        Console.WriteLine();
        Console.WriteLine($"== {title} ==");
        return true;
    }

    public void Finish()
    {
        if (_json) Console.WriteLine(JsonSerializer.Serialize(_results.Count == 1 ? _results.Values.Single() : _results, Json));
    }

    public void Coupling(CouplingResult r)
    {
        if (!Table("Coupling", "Coupling (static dependencies)", r)) return;
        for (var i = 0; i < r.Dimensions.Count; i++)
            Console.WriteLine($"  {Pad(r.Dimensions[i], r.Dimensions)} files={r.FileCount[i],-4} cohesion={r.Cohesion[i]}%");
        Console.WriteLine();
        var pairs = r.Pairs();
        foreach (var (a, b, n) in pairs)
            Console.WriteLine($"  {n,4}×  {a}  ->  {b}");
        if (pairs.Count == 0) Console.WriteLine("  (no module uses another one)");
    }

    public void ChangeCoupling(ChangeCouplingResult r)
    {
        if (!Table("ChangeCoupling", "Change coupling (temporal)", r)) return;
        var pairs = r.Pairs();
        foreach (var (a, b, n) in pairs.Take(20))
            Console.WriteLine($"  {n,4}×  {a}  <->  {b}");
        if (pairs.Count == 0) Console.WriteLine("  (no modules changed together)");
    }

    public void HiddenCoupling(List<HiddenCoupling> pairs)
    {
        if (!Table("HiddenCoupling", "Hidden coupling (changed together, but neither uses the other)", pairs)) return;
        foreach (var pair in pairs.Take(20))
            Console.WriteLine($"  {pair.Percent,3}%  {pair.Together,4} of {pair.Commits,-4} commits  {pair.FileA}  <->  {pair.FileB}");
        if (pairs.Count == 0) Console.WriteLine("  (none)");
    }

    public void Check(CheckResult r)
    {
        if (!Table("Check", "Possibly forgotten (changed file  ->  file that nearly always changes along)", r)) return;
        foreach (var hint in r.MissingFiles)
            Console.WriteLine($"  {hint.Percent,3}%  {hint.Together,4} of {hint.Changes,-4} changes  {hint.ChangedFile}  ->  {hint.File}");
        if (r.MissingFiles.Count == 0) Console.WriteLine("  (none)");

        Console.WriteLine();
        Console.WriteLine("== New forbidden dependencies ==");
        foreach (var violation in r.NewViolations)
            Console.WriteLine($"  {violation.File}  ->  {violation.UsedFile}  (rule: {violation.Rule})");
        if (r.NewViolations.Count == 0) Console.WriteLine(r.Rules > 0 ? "  (none)" : "  (the configuration has no rules)");
        if (r.OldViolations.Count > 0) Console.WriteLine($"  (older ones, which do not count: {r.OldViolations.Count})");

        if (!GitHub.IsRunning) return;
        foreach (var hint in r.MissingFiles)
            Console.WriteLine(GitHub.Annotation(
                "warning", $"{hint.Together} of {hint.Changes} earlier changes to this file also changed {hint.File}. Was it forgotten?", hint.ChangedFile));
        foreach (var violation in r.NewViolations)
            Console.WriteLine(GitHub.Annotation(
                "error", $"This file must not use {violation.UsedFile} (rule: {violation.Rule}).", violation.File));
    }

    public void TeamAlignment(TeamAlignmentResult r)
    {
        if (!Table("TeamAlignment", "Team alignment", r)) return;
        Console.WriteLine($"  teams: {string.Join(", ", r.Teams)}");
        foreach (var (module, details) in r.Modules)
        {
            if (details.Changes.Count == 0) continue;
            var top = details.Changes.OrderByDescending(c => c.Value).Take(3)
                .Select(c => $"{c.Key}={c.Value}");
            Console.WriteLine($"  {Pad(module, r.Modules.Keys)} {string.Join("  ", top)}");
        }
    }

    public void Hotspots(HotspotResult r)
    {
        if (!Table("Hotspots", "Hotspots (churn × complexity)", r)) return;
        Console.WriteLine($"  {"score",6}  {"commits",7}  {"cmplx",5}  file");
        foreach (var h in r.Hotspots.Take(25))
            Console.WriteLine($"  {h.Score,6}  {h.Commits,7}  {h.Complexity,5}  {h.FileName}");
        if (r.Hotspots.Count == 0) Console.WriteLine("  (none)");
    }

    public void BugfixHotspots(List<BugfixHotspot> files)
    {
        if (!Table("BugfixHotspots", "Bugfix hotspots (a large share of the changes fixed a bug)", files)) return;
        foreach (var file in files.Take(25))
            Console.WriteLine($"  {file.Percent,3}%  {file.Fixes.Count,4} of {file.Commits,-4} commits  {file.FileName}");
        if (files.Count == 0) Console.WriteLine("  (none)");
    }

    public void TrendAnalysis(TrendResult r)
    {
        if (!Table("TrendAnalysis", $"Trend analysis ({r.DescribePeriod()})", r)) return;
        var rising = r.Files.Where(file => file.Rise > 0).Take(25).ToList();
        Console.WriteLine($"  {"rise",5}  {"complexity",15}  {"lines",12}  {"changes",7}  file");
        Console.WriteLine($"  {"",5}  {"",15}  {"",12}  {"",7}  and the change that contributed most");
        foreach (var file in rising)
        {
            Console.WriteLine($"  {Signed(file.Rise),5}  {(file.Added == null ? "" : "new"),3} {file.Start.Complexity,3} -> {file.Now.Complexity,-4}  " +
                              $"{file.Start.Lines,4} -> {file.Now.Lines,-4}  {file.Changes.Count,7}  {file.FileName}");
            var step = file.Changes.MaxBy(change => change.Rise)!;
            Console.WriteLine($"  {"",45}  {Signed(step.Rise)} on {TrendResult.ToDay(step.Date)}: {step.Message}");
        }
        if (rising.Count == 0) Console.WriteLine("  (no file became more complex)");

        var others = r.Files.Where(file => file.Added != null).Except(rising).OrderByDescending(file => file.Now.Complexity).ToList();
        if (others.Count == 0) return;
        Console.WriteLine();
        Console.WriteLine($"  {"new",10}  {"complexity",10}  {"lines",5}  other new file");
        foreach (var file in others.Take(10))
            Console.WriteLine($"  {TrendResult.ToDay(file.Added!.Value)}  {file.Now.Complexity,10}  {file.Now.Lines,5}  {file.FileName}");
    }

    private static string Signed(int number) => number.ToString("+0;-0;0");

    public void Code(List<CodeMetrics> metrics)
    {
        if (!Table("Code", "Code metrics (Roslyn x-ray)", metrics)) return;
        Console.WriteLine($"  {"cmplx",5}  {"lines",5}  {"methods",7}  {"nest",4}  file");
        foreach (var m in metrics.Take(25))
            Console.WriteLine($"  {m.CyclomaticComplexity,5}  {m.Lines,5}  {m.MethodCount,7}  {m.MaxNestingDepth,4}  {m.FilePath}");
        if (metrics.Count == 0) Console.WriteLine("  (no C# files)");
    }

    /// <summary>Folders of an Angular application can have long names.</summary>
    private static string Pad(string module, IEnumerable<string> modules) => module.PadRight(modules.Max(m => Math.Max(m.Length, 40)));
}

/// <summary>GitHub Actions shows messages in this format on the pull request, next to the file they are about.</summary>
internal static class GitHub
{
    public static bool IsRunning => Environment.GetEnvironmentVariable("GITHUB_ACTIONS") == "true";

    public static string Annotation(string level, string message, string? file = null) =>
        $"::{level}{(file == null ? "" : " file=" + Escape(file).Replace(":", "%3A").Replace(",", "%2C"))}::{Escape(message)}";

    private static string Escape(string text) => text.Replace("%", "%25").Replace("\r", "%0D").Replace("\n", "%0A");
}
