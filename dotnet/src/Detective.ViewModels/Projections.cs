using Detective.Core.Model;

namespace Detective.ViewModels;

/// <summary>Flat, grid-friendly projections of the analysis results for the UI.</summary>
public sealed record ModuleStat(string Module, int FileCount, int Cohesion);

public sealed record TeamModuleRow(string Module, string Team, int Changes);

/// <param name="Line">
/// How complex the file was after each of the commits: from (0, 0), before the first one and no complexity
/// at all, to (1, 1), the latest one and the highest complexity of this file.
/// </param>
/// <param name="Steps">The latest change first.</param>
public sealed record TrendRow(FileTrend Trend, IReadOnlyList<(double X, double Y)> Line, IReadOnlyList<TrendStep> Steps)
{
    /// <param name="commits">How many commits were considered, also those that did not change this file.</param>
    public static TrendRow From(FileTrend trend, double commits)
    {
        double highest = trend.Changes.Select(change => change.State.Complexity)
            .Append(trend.Start.Complexity).Append(trend.Now.Complexity).Append(1).Max();

        var line = new List<(double X, double Y)>();
        if (trend.Added == null) line.Add((0, trend.Start.Complexity / highest));
        var steps = new List<TrendStep>();
        foreach (var change in trend.Changes)
        {
            // Nothing happened to the file between two of its changes, so there are steps and no slopes.
            if (line.Count > 0) line.Add((change.Number / commits, line[^1].Y));
            line.Add((change.Number / commits, change.State.Complexity / highest));
            int? difference = trend.Added != null && steps.Count == 0 ? null : change.Rise;
            steps.Insert(0, new TrendStep(change.Date, change.State.Complexity, difference, change.Message));
        }
        line.Add((1, trend.Now.Complexity / highest));
        return new TrendRow(trend, line, steps);
    }
}

/// <summary>What a commit did to the complexity of a file.</summary>
/// <param name="Difference">Null if the commit added the file.</param>
public sealed record TrendStep(DateTimeOffset Date, int Complexity, int? Difference, string Message);
