using System.Runtime.CompilerServices;
using Detective.Core;
using Detective.Core.Model;
using MemoizR;

namespace Detective.ViewModels;

/// <summary>
/// The application's reactive store, built on <b>MemoizR</b> — the .NET analogue
/// of the Angular front end's <c>@ngrx/signals</c> stores.
///
/// <para>The reactive graph:</para>
/// <list type="bullet">
///   <item><b>Signals</b> (inputs): repo path, limits, hotspot min-score, metric,
///   team-by-user, and a refresh token.</item>
///   <item><b>MemoizR</b> (memoized/derived): one per analysis. They depend only on
///   the signals they read, so e.g. moving the min-score slider recomputes
///   <see cref="Hotspots"/> only — coupling and team alignment are untouched.</item>
///   <item><b>Bindable properties</b>: after every input change <see cref="UpdateAsync"/>
///   asks the memos in turn and shows what they return.</item>
/// </list>
/// </summary>
public sealed class DetectiveViewModel : ObservableObject
{
    private const string NoPath = "Enter a repository path and click Analyze.";

    private readonly MemoFactory _f;

    // ---- Signals (inputs) --------------------------------------------------
    private readonly Signal<string> _repoPath;
    private readonly Signal<Limits> _limits;
    private readonly Signal<int> _minScore;
    private readonly Signal<ComplexityMetric> _metric;
    private readonly Signal<bool> _byUser;
    private readonly Signal<int> _refresh;

    // ---- MemoizR (derived analyses) ---------------------------------------
    private readonly MemoizR<Outcome<DetectiveEngine>> _engine;
    private readonly MemoizR<Outcome<CouplingResult>> _coupling;
    private readonly MemoizR<Outcome<ChangeCouplingResult>> _changeCoupling;
    private readonly MemoizR<Outcome<HotspotResult>> _hotspots;
    private readonly MemoizR<Outcome<TeamAlignmentResult>> _team;
    private readonly MemoizR<Outcome<List<CodeMetrics>>> _code;

    public DetectiveViewModel()
    {
        // Unique context key => each store instance is an isolated reactive graph.
        _f = new MemoFactory("detective-" + Guid.NewGuid().ToString("N"));

        _repoPath = _f.CreateSignal(nameof(_repoPath), string.Empty);
        _limits = _f.CreateSignal(nameof(_limits), Limits.None);
        _minScore = _f.CreateSignal(nameof(_minScore), 0);
        _metric = _f.CreateSignal(nameof(_metric), ComplexityMetric.McCabe);
        _byUser = _f.CreateSignal(nameof(_byUser), false);
        _refresh = _f.CreateSignal(nameof(_refresh), 0);

        // A fresh engine whenever the path changes or a refresh is requested.
        _engine = _f.CreateMemoizR(nameof(_engine), async () =>
        {
            await _refresh.Get();
            var path = await _repoPath.Get();
            return await RunAsync(() => Open(path));
        });

        _coupling = _f.CreateMemoizR(nameof(_coupling), async () =>
        {
            var e = await _engine.Get();
            return await RunAsync(() => e.Value!.Coupling());
        });

        _changeCoupling = _f.CreateMemoizR(nameof(_changeCoupling), async () =>
        {
            var e = await _engine.Get();
            var limits = await _limits.Get();
            return await RunAsync(() => e.Value!.ChangeCoupling(limits));
        });

        _hotspots = _f.CreateMemoizR(nameof(_hotspots), async () =>
        {
            var e = await _engine.Get();
            var limits = await _limits.Get();
            var criteria = new HotspotCriteria { MinScore = await _minScore.Get(), Metric = await _metric.Get() };
            return await RunAsync(() => e.Value!.Hotspots(criteria, limits));
        });

        _team = _f.CreateMemoizR(nameof(_team), async () =>
        {
            var e = await _engine.Get();
            var limits = await _limits.Get();
            var byUser = await _byUser.Get();
            return await RunAsync(() => e.Value!.TeamAlignment(byUser, limits));
        });

        _code = _f.CreateMemoizR(nameof(_code), async () =>
        {
            var e = await _engine.Get();
            return await RunAsync(() => e.Value!.CodeMetrics());
        });

        AnalyzeCommand = new AsyncRelayCommand(AnalyzeAsync, () => !Busy);
    }

    /// <summary>What an analysis returned, or why it failed.</summary>
    private sealed record Outcome<T>(T? Value, string? Error) where T : class;

    /// <summary>
    /// Runs an analysis on a worker thread. A failure becomes part of the result, because
    /// after an exception MemoizR 0.1.4 goes on to answer with the previous value.
    /// </summary>
    private static async Task<Outcome<T>> RunAsync<T>(Func<T> analysis) where T : class
    {
        try { return new(await Task.Run(analysis), null); }
        catch (Exception e) { return new(null, e.Message); }
    }

    private static DetectiveEngine Open(string? path)
    {
        if (string.IsNullOrEmpty(path)) throw new InvalidOperationException(NoPath);
        var engine = new DetectiveEngine(new AnalysisOptions { Path = path });
        return engine.IsRepo() ? engine : throw new InvalidOperationException($"'{path}' is not a git repository.");
    }

    // ---- Bindable inputs ---------------------------------------------------

    private string _repoPathInput = string.Empty;
    public string RepoPathInput
    {
        get => _repoPathInput;
        set => SetField(ref _repoPathInput, value);
    }

    private int? _limitCommits;
    public int? LimitCommits
    {
        get => _limitCommits;
        set => SetField(ref _limitCommits, value);
    }

    private int? _limitMonths;
    public int? LimitMonths
    {
        get => _limitMonths;
        set => SetField(ref _limitMonths, value);
    }

    private int _minScoreInput;
    /// <summary>Live input: changing it recomputes only the hotspot analysis.</summary>
    public int MinScoreInput
    {
        get => _minScoreInput;
        set { if (SetField(ref _minScoreInput, value)) _ = UpdateAsync(() => _minScore.Set(MinScoreInput)); }
    }

    private bool _useLengthMetric;
    public bool UseLengthMetric
    {
        get => _useLengthMetric;
        set
        {
            if (SetField(ref _useLengthMetric, value))
                _ = UpdateAsync(() => _metric.Set(UseLengthMetric ? ComplexityMetric.Length : ComplexityMetric.McCabe));
        }
    }

    private bool _byUserInput;
    /// <summary>Live input: changing it recomputes only the team alignment.</summary>
    public bool ByUserInput
    {
        get => _byUserInput;
        set { if (SetField(ref _byUserInput, value)) _ = UpdateAsync(() => _byUser.Set(ByUserInput)); }
    }

    // ---- Bindable outputs --------------------------------------------------

    private CouplingResult _couplingResult = new();
    public CouplingResult Coupling
    {
        get => _couplingResult;
        private set
        {
            if (!SetField(ref _couplingResult, value)) return;
            OnPropertyChanged(nameof(CouplingRows));
            OnPropertyChanged(nameof(Modules));
        }
    }

    private ChangeCouplingResult _changeCouplingResult = new();
    public ChangeCouplingResult ChangeCoupling
    {
        get => _changeCouplingResult;
        private set { if (SetField(ref _changeCouplingResult, value)) OnPropertyChanged(nameof(ChangeCouplingPairs)); }
    }

    private HotspotResult _hotspotResult = new();
    public HotspotResult Hotspots { get => _hotspotResult; private set => SetField(ref _hotspotResult, value); }

    private TeamAlignmentResult _teamResult = new();
    public TeamAlignmentResult TeamAlignment
    {
        get => _teamResult;
        private set { if (SetField(ref _teamResult, value)) OnPropertyChanged(nameof(TeamRows)); }
    }

    // ---- Grid-friendly projections (derived from the results above) --------

    public IReadOnlyList<ModuleStat> CouplingRows
    {
        get
        {
            var c = Coupling;
            var rows = new List<ModuleStat>();
            for (var i = 0; i < c.Dimensions.Count; i++)
                rows.Add(new ModuleStat(
                    c.Dimensions[i],
                    i < c.FileCount.Count ? c.FileCount[i] : 0,
                    i < c.Cohesion.Count ? c.Cohesion[i] : 0));
            return rows;
        }
    }

    public IReadOnlyList<CouplingPair> ChangeCouplingPairs
    {
        get
        {
            var r = ChangeCoupling;
            var pairs = new List<CouplingPair>();
            for (var i = 0; i < r.Dimensions.Count; i++)
                for (var j = i + 1; j < r.Dimensions.Count; j++)
                    if (r.Matrix[i][j] > 0)
                        pairs.Add(new CouplingPair(r.Dimensions[i], r.Dimensions[j], r.Matrix[i][j]));
            return pairs.OrderByDescending(p => p.Count).ToList();
        }
    }

    public IReadOnlyList<TeamModuleRow> TeamRows
    {
        get
        {
            var rows = new List<TeamModuleRow>();
            foreach (var (module, details) in TeamAlignment.Modules)
                foreach (var (team, changes) in details.Changes.OrderByDescending(c => c.Value))
                    rows.Add(new TeamModuleRow(module, team, changes));
            return rows;
        }
    }

    private List<CodeMetrics> _codeResult = new();
    public List<CodeMetrics> Code { get => _codeResult; private set => SetField(ref _codeResult, value); }

    public IReadOnlyList<string> Modules => Coupling.Dimensions;

    private string _status = NoPath;
    public string Status { get => _status; private set => SetField(ref _status, value); }

    private bool _busy;
    public bool Busy
    {
        get => _busy;
        private set { if (SetField(ref _busy, value)) AnalyzeCommand.RaiseCanExecuteChanged(); }
    }

    public AsyncRelayCommand AnalyzeCommand { get; }

    // ---- Driving the graph -------------------------------------------------

    /// <summary>Push the current inputs into the signals and await the results.</summary>
    public async Task AnalyzeAsync()
    {
        Busy = true;
        Status = $"Analyzing {RepoPathInput} ...";
        await UpdateAsync(async () =>
        {
            await _limits.Set(new Limits { LimitCommits = LimitCommits, LimitMonths = LimitMonths });
            await _repoPath.Set(RepoPathInput.Trim());
            await _refresh.Set(await _refresh.Get() + 1);
        });
        Busy = false;
    }

    private readonly SemaphoreSlim _gate = new(1, 1);

    /// <summary>
    /// Changes signals and shows the new results. One update at a time, and within it one memo
    /// after the other: MemoizR 0.1.4 loses input changes and dependencies when memos are
    /// evaluated in parallel, which is also why this does not use its reactions.
    /// </summary>
    private async Task UpdateAsync(Func<Task> setInputs)
    {
        await _gate.WaitAsync();
        try
        {
            ForceNewScope(ContextOf(_f));
            var scope = ContextOf(_f).ReactionScope;
            await setInputs();
            await ShowResultsAsync();
            GC.KeepAlive(scope);
        }
        catch (Exception e)
        {
            Status = "Error: " + e.Message;
        }
        finally
        {
            _gate.Release();
        }
    }

    // The scope records what a memo reads. MemoizR 0.1.4 and 0.1.6 only reference it weakly: after
    // a garbage collection during an analysis, the memo no longer notices when its inputs change.
    // Fixed on MemoizR's main branch; with the next release, the scope and these two can go.
    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "get_Context")]
    private static extern Context ContextOf(MemoFactory factory);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "ForceNewScope")]
    private static extern double ForceNewScope(Context context);

    /// <summary>Asks every memo for its result; only those whose inputs changed run again.</summary>
    private async Task ShowResultsAsync()
    {
        if ((await _engine.Get()).Error is { } error)
        {
            Hotspots = new();
            ChangeCoupling = new();
            TeamAlignment = new();
            Code = new();
            Coupling = new();
            Status = error;
            return;
        }

        var failures = new List<(string Tab, string Error)>();
        T ResultOf<T>(string tab, Outcome<T> outcome) where T : class, new()
        {
            if (outcome.Error != null) failures.Add((tab, outcome.Error));
            return outcome.Value ?? new T();
        }

        // Every tab is filled as soon as its result is there, so the slowest one comes last.
        Hotspots = ResultOf("Hotspots", await _hotspots.Get());
        ChangeCoupling = ResultOf("Change Coupling", await _changeCoupling.Get());
        TeamAlignment = ResultOf("Team Alignment", await _team.Get());
        Code = ResultOf("Code", await _code.Get());
        Coupling = ResultOf("Coupling", await _coupling.Get());

        Status = failures.Count == 0
            ? $"Done — {Modules.Count} modules, {Hotspots.Hotspots.Count} hotspots."
            : string.Join(" ", failures.GroupBy(f => f.Error, f => f.Tab)
                .Select(tabs => $"{string.Join(", ", tabs)} failed: {tabs.Key}"));
    }
}
