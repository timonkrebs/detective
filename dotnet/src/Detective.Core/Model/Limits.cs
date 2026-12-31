namespace Detective.Core.Model;

/// <summary>
/// Bounds the slice of git history an analysis looks at. Mirrors the original
/// TypeScript <c>Limits</c> type (commit count and/or a time window in months).
/// Without a value, or with 0, there is no limit. Only the trend analysis looks at the last 100
/// commits when there is no value at all.
/// </summary>
public sealed record Limits
{
    public int? LimitCommits { get; init; }
    public int? LimitMonths { get; init; }

    public static readonly Limits None = new();

    /// <summary>What <see cref="LimitMonths"/> means right now; without it, everything is later.</summary>
    public DateTimeOffset Since => LimitMonths is int months and > 0
        ? DateTimeOffset.Now.AddMonths(-Math.Min(months, 12_000)) // there are no dates before the year 1
        : DateTimeOffset.UnixEpoch;
}
