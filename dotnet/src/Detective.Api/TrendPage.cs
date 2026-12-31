using System.Runtime.CompilerServices;
using Detective.Core;
using Detective.Core.Model;

namespace Detective.Api;

/// <summary>What the page "Trend Analysis" of the Angular app expects: the shapes of <c>trend-analysis-result.ts</c>.</summary>
public sealed record TrendPage(List<TrendPage.File> Files, TrendPage.Totals Summary)
{
    public sealed record File(
        string FilePath, int ChangeFrequency, double AverageComplexity, int AverageSize, int TotalChanges, bool IsNew,
        List<Commit> Commits, List<ComplexityPoint> ComplexityTrend, List<SizePoint> SizeTrend);

    public sealed record Commit(
        string CommitHash, DateTime Date, string Author, string Message, int LinesAdded, int LinesRemoved, int TotalLines, int Complexity);

    /// <param name="Number">Puts the commits of several files in order: some have the same date, and not every clock is right.</param>
    public sealed record ComplexityPoint(string Commit, DateTime Date, int Number, int Complexity);

    public sealed record SizePoint(string Commit, DateTime Date, int Lines);

    public sealed record Totals(int CommitsAnalyzed, int FilesAnalyzed);

    /// <summary>A message about the progress; the last one brings the result or says what went wrong.</summary>
    public sealed record Event(string Type, string Message, int Progress, TrendPage? Data = null);

    public static TrendPage From(TrendResult result) => new(
        result.Files.OrderBy(file => file.FileName, StringComparer.Ordinal).Select(file => ToFile(file, result)).ToList(),
        new Totals(result.Commits, result.Files.Count(file => file.Changes.Count > 0)));

    private static File ToFile(FileTrend file, TrendResult result)
    {
        var commits = file.Changes.ConvertAll(change => new Commit(
            Short(change.Commit), change.Date.UtcDateTime, change.Author, change.Message,
            change.LinesAdded, change.LinesRemoved, change.State.Lines, change.State.Complexity));

        var points = file.Changes.ConvertAll(change => (Commit: Short(change.Commit), Date: change.Date.UtcDateTime, change.Number, change.State));
        // The page compares the last point with the first one, and a single change has to be visible as well.
        if (points.Count > 0 && file.Added == null && result.StartCommit != null)
            points.Insert(0, ("start", result.Start.UtcDateTime, 0, file.Start));

        var states = file.Changes.Count > 0 ? file.Changes.ConvertAll(change => change.State) : [file.Now];
        return new File(
            file.FileName, file.Changes.Count,
            Math.Round(states.Average(state => state.Complexity), 1), (int)Math.Round(states.Average(state => state.Lines)),
            file.Changes.Sum(change => change.LinesAdded + change.LinesRemoved),
            file.Added != null,
            commits,
            points.ConvertAll(point => new ComplexityPoint(point.Commit, point.Date, point.Number, point.State.Complexity)),
            points.ConvertAll(point => new SizePoint(point.Commit, point.Date, point.State.Lines)));
    }

    private static string Short(string commit) => commit[..8];

    /// <summary>Runs the analysis and tells several times per second how far it is.</summary>
    public static async IAsyncEnumerable<Event> Stream(
        Func<DetectiveEngine> engine, Limits limits, [EnumeratorCancellation] CancellationToken cancel)
    {
        var progress = (Measured: 0, Total: 0);
        yield return new Event("progress", "Reading the history ...", 0);
        var analysis = Task.Run(() => engine().TrendsOfAllFiles(
            limits, (measured, total) => progress = (measured, total), cancel), cancel);
        while (await Task.WhenAny(analysis, Task.Delay(200, cancel)) != analysis)
        {
            cancel.ThrowIfCancellationRequested();
            var (measured, total) = progress;
            if (total > 0) yield return new Event("progress", $"Measured {measured} of {total} versions of files", 100 * measured / total);
        }

        cancel.ThrowIfCancellationRequested();
        yield return analysis.Exception?.InnerException is { } error
            ? new Event("error", error.Message, 0)
            : new Event("final_result", analysis.Result.DescribePeriod(), 100, From(analysis.Result));
    }
}
