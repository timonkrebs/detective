using System.Globalization;

namespace Detective.Core.Model;

/// <summary>Complexity metric used when scoring hotspots.</summary>
public enum ComplexityMetric
{
    /// <summary>McCabe cyclomatic complexity of C# and TypeScript.</summary>
    McCabe,
    /// <summary>Raw line count.</summary>
    Length
}

// ---- Coupling as a list, for display ----------------------------------------

/// <summary>Two modules and how strongly they are coupled.</summary>
public sealed record CouplingPair(string ModuleA, string ModuleB, int Count)
{
    /// <summary>Every coupled pair of a matrix, the strongest first.</summary>
    internal static List<CouplingPair> From(int[][] matrix, List<string> modules) =>
        (from a in Enumerable.Range(0, modules.Count)
         from b in Enumerable.Range(0, modules.Count)
         where a != b && matrix[a][b] > 0
         orderby matrix[a][b] descending
         select new CouplingPair(modules[a], modules[b], matrix[a][b])).ToList();
}

// ---- Coupling (static, dependency based) -----------------------------------

public sealed class CouplingResult
{
    public List<string> Groups { get; set; } = new();
    public List<string> Dimensions { get; set; } = new();
    public List<int> FileCount { get; set; } = new();
    public List<int> Cohesion { get; set; } = new();
    public int[][] Matrix { get; set; } = Array.Empty<int[]>();

    /// <summary>Module A uses module B; counts each use of one file by another.</summary>
    public List<CouplingPair> Pairs() => CouplingPair.From(Matrix, Dimensions);
}

// ---- Change coupling (temporal, git based) ---------------------------------

public sealed class ChangeCouplingResult
{
    public int[][] Matrix { get; set; } = Array.Empty<int[]>();
    public List<string> Dimensions { get; set; } = new();
    public List<string> Groups { get; set; } = new();
    public List<int> SumOfCoupling { get; set; } = new();
    public List<int> FileCount { get; set; } = new();
    public List<int> Cohesion { get; set; } = new();

    /// <summary>Counts the commits that changed both modules.</summary>
    public List<CouplingPair> Pairs() => CouplingPair.From(Matrix, Dimensions);
}

// ---- Hidden coupling (temporal, but not static) ----------------------------

/// <summary>Two files that keep changing together although neither uses the other.</summary>
/// <param name="Together">Commits that changed both files.</param>
/// <param name="Commits">Commits that changed at least one of them.</param>
public sealed record HiddenCoupling(string FileA, string FileB, int Together, int Commits)
{
    public int Percent => (int)Math.Round(100.0 * Together / Commits);
}

// ---- Bugfix hotspots (files that needed many fixes) ------------------------

/// <summary>A commit that fixed a bug.</summary>
/// <param name="Message">The subject of the commit.</param>
public sealed record Bugfix(DateTimeOffset Date, string Commit, string Message);

/// <summary>A file in which bugs were fixed again and again.</summary>
/// <param name="Commits">All commits that changed the file.</param>
/// <param name="Fixes">Those of them that fixed a bug, the latest first.</param>
public sealed record BugfixHotspot(string FileName, int Commits, List<Bugfix> Fixes)
{
    public int Percent => (int)Math.Round(100.0 * Fixes.Count / Commits);
}

// ---- Trends (complexity and size over time) --------------------------------

/// <summary>How complex and how long a file was at some time.</summary>
public sealed record FileState(int Complexity, int Lines);

/// <summary>A commit that changed a file, and what the file was like afterwards.</summary>
/// <param name="Number">Which one of the considered commits it is; the first one is 1.</param>
/// <param name="Date">When the commit came to the main line.</param>
/// <param name="Author">In a merge, the authors of the merged commits that changed the file.</param>
/// <param name="Message">The subject of the commit. In a merge, the title of the pull request or the merged commits.</param>
/// <param name="Rise">By how much this commit alone made the file more complex.</param>
public sealed record FileVersion(
    int Number, string Commit, DateTimeOffset Date, string Author, string Message, int LinesAdded, int LinesRemoved, FileState State, int Rise);

/// <summary>How a file developed.</summary>
/// <param name="Added">
/// When one of the commits added the file; null if it was there before. That the history begins does not make a file new.
/// </param>
/// <param name="Start">Before the first of the changes. A new file starts with its first version: it did not grow by being added.</param>
/// <param name="Now">In the latest commit.</param>
/// <param name="Changes">In the order they were made.</param>
public sealed record FileTrend(string FileName, DateTimeOffset? Added, FileState Start, FileState Now, List<FileVersion> Changes)
{
    /// <summary>By how much the complexity rose; negative if the file became simpler.</summary>
    public int Rise => Now.Complexity - Start.Complexity;
}

public sealed class TrendResult
{
    /// <summary>How many commits of the main line were considered.</summary>
    public int Commits { get; set; }
    /// <summary>The last commit before them; null if there is none.</summary>
    public string? StartCommit { get; set; }
    /// <summary>The time of <see cref="StartCommit"/> or, without it, of the first commit.</summary>
    public DateTimeOffset Start { get; set; }
    /// <summary>True when there should be more commits, but a shallow clone does not know them.</summary>
    public bool IsHistoryIncomplete { get; set; }
    public List<FileTrend> Files { get; set; } = new();

    /// <summary>Such as "100 commits on the main line since 2024-04-30".</summary>
    public string DescribePeriod() =>
        $"{Commits} {(Commits == 1 ? "commit" : "commits")} on the main line since {ToDay(Start)}" +
        (IsHistoryIncomplete ? "; this shallow clone has no older ones" : "");

    /// <summary>Such as "2024-04-30", also if the language of the system comes with another calendar.</summary>
    public static string ToDay(DateTimeOffset date) => date.LocalDateTime.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
}

// ---- What is worth knowing about a file before changing it -----------------

public sealed record CommitInfo(string Hash, DateTimeOffset Date, string Message);

/// <summary>A file that often changed along with one of those somebody asks about.</summary>
/// <param name="With">That one; if there are several, the one with the strongest signs that both belong together.</param>
/// <param name="Together">Commits that changed both files.</param>
/// <param name="Commits">
/// The latest commits that changed <paramref name="With"/>, since the other file was added. Those that changed very
/// many files do not count.
/// </param>
/// <param name="Latest">The latest commit that changed both files.</param>
/// <param name="Strength">
/// The share of <paramref name="Together"/> in <paramref name="Commits"/>, from 0 to 1. Commits of many files count
/// less, and a share of only a few commits is rated lower than the same one of many.
/// </param>
public sealed record Companion(string FileName, string With, int Together, int Commits, CommitInfo Latest, double Strength);

/// <summary>An earlier commit that changed some of the files somebody asks about.</summary>
/// <param name="Common">How many of these files it changed. A new file counts if it added a similar one.</param>
/// <param name="AlsoAdded">What else it added and is still there. What has most to do with these files comes first.</param>
/// <param name="AlsoChanged">The same for what else it changed.</param>
public sealed record RelatedCommit(CommitInfo Commit, int Common, List<string> AlsoAdded, List<string> AlsoChanged);

public sealed class FileReport
{
    /// <summary>Relative to the root of the repository, or as it was asked for if it is not clear which file that is.</summary>
    public string FileName { get; set; } = string.Empty;
    /// <summary>Why something about the file is not known; null if everything is.</summary>
    public string? Note { get; set; }
    /// <summary>Null when the file is in none.</summary>
    public string? Module { get; set; }
    /// <summary>Commits that changed the file; null when it is not in git.</summary>
    public int? Commits { get; set; }
    /// <summary>Those of them that changed so many files that they say nothing about this one and others.</summary>
    public int LargeCommits { get; set; }
    /// <summary>The date of the latest commit that changed the file.</summary>
    public DateTimeOffset? LastChange { get; set; }
    /// <summary>The latest first.</summary>
    public List<Bugfix> Fixes { get; set; } = new();
    /// <summary>What it is like in the working tree; null for a language without analysis.</summary>
    public int? Complexity { get; set; }
    /// <summary>Null when it did not change in the considered commits.</summary>
    public FileTrend? Trend { get; set; }
    /// <summary>Rules because of which it must not use some other files.</summary>
    public List<DependencyRule> Rules { get; set; } = new();
}

public sealed class InspectionResult
{
    public List<FileReport> Files { get; set; } = new();
    /// <summary>Why something about several of the files is not known; null if everything is.</summary>
    public string? Note { get; set; }
    /// <summary>Other files that may have to change, too: those with the strongest signs come first.</summary>
    public List<Companion> Companions { get; set; } = new();
    /// <summary>Commits that may have been about something similar: the one that changed most of the files comes first.</summary>
    public List<RelatedCommit> RelatedCommits { get; set; } = new();
    /// <summary>The commits the trends are about; null without any file that is analyzed.</summary>
    public TrendResult? Trends { get; set; }
}

// ---- Check of a change, such as a pull request -----------------------------

/// <summary>A file that nearly always changes along with a changed one, but not this time.</summary>
/// <param name="ChangedFile">The changed file that points to it.</param>
/// <param name="Together">Earlier changes to both files.</param>
/// <param name="Changes">Earlier changes to <paramref name="ChangedFile"/>.</param>
public sealed record MissingFile(string File, string ChangedFile, int Together, int Changes)
{
    public int Percent => (int)Math.Round(100.0 * Together / Changes);
}

/// <summary>A file uses another one although a rule forbids it.</summary>
public sealed record ForbiddenDependency(string File, string UsedFile, DependencyRule Rule);

public sealed class CheckResult
{
    /// <summary>The commit the changes are compared with.</summary>
    public string Base { get; set; } = string.Empty;
    /// <summary>How many files are different, also those that are new and not in git yet.</summary>
    public int ChangedFiles { get; set; }
    /// <summary>Those of them that the configuration does not cover, so the check knows nothing about them.</summary>
    public int UncheckedFiles { get; set; }
    /// <summary>True if a shallow clone lacks earlier commits of the current branch.</summary>
    public bool IsHistoryIncomplete { get; set; }
    /// <summary>True if there are rules, but a sparse checkout leaves out code.</summary>
    public bool IsCodeIncomplete { get; set; }
    public List<MissingFile> MissingFiles { get; set; } = new();
    /// <summary>How many rules the dependencies had to follow.</summary>
    public int Rules { get; set; }
    public List<ForbiddenDependency> NewViolations { get; set; } = new();
    /// <summary>Those that were there before the change.</summary>
    public List<ForbiddenDependency> OldViolations { get; set; } = new();

    /// <summary>What the rules could not find; null if nothing stood in their way.</summary>
    public string? NoteOnCode() => !IsCodeIncomplete ? null
        : "This is a sparse checkout: forbidden dependencies on files that it leaves out are not found.";
}

// ---- Hotspots --------------------------------------------------------------

public sealed class HotspotCriteria
{
    public string Module { get; set; } = string.Empty;
    public int MinScore { get; set; }
    public ComplexityMetric Metric { get; set; } = ComplexityMetric.McCabe;
}

public sealed class FlatHotspot
{
    public string FileName { get; set; } = string.Empty;
    public int Commits { get; set; }
    public int ChangedLines { get; set; }
    public int Complexity { get; set; }
    public int Score { get; set; }
}

public sealed class HotspotResult
{
    public List<FlatHotspot> Hotspots { get; set; } = new();
}

public sealed class AggregatedHotspot
{
    public string Parent { get; set; } = string.Empty;
    public string Module { get; set; } = string.Empty;
    /// <summary>Total scored files in the module (= Ok + Warning + Hotspot).</summary>
    public int Count { get; set; }
    public int CountWarning { get; set; }
    public int CountHotspot { get; set; }
    public int CountOk { get; set; }
}

public sealed class AggregatedHotspotsResult
{
    public List<AggregatedHotspot> Aggregated { get; set; } = new();
    public double MinScore { get; set; }
    public double MaxScore { get; set; }
    public double WarningBoundary { get; set; }
    public double HotspotBoundary { get; set; }
}

// ---- Team alignment --------------------------------------------------------

public sealed class ModuleDetails
{
    public Dictionary<string, int> Changes { get; set; } = new();
}

public sealed class TeamAlignmentResult
{
    public Dictionary<string, ModuleDetails> Modules { get; set; } = new();
    public List<string> Teams { get; set; } = new();
}

// ---- Module info -----------------------------------------------------------

public sealed class ModuleInfo
{
    /// <summary>File count per scope (parallel to <c>Config.Scopes</c>).</summary>
    public List<int> FileCount { get; set; } = new();
}

// ---- Folders ---------------------------------------------------------------

public sealed class Folder
{
    public string Name { get; set; } = string.Empty;
    public string Path { get; set; } = string.Empty;
    public List<Folder> Folders { get; set; } = new();
}

// ---- Code metrics (Roslyn x-ray) -------------------------------------------

public sealed class CodeMetrics
{
    public string FilePath { get; set; } = string.Empty;
    public int Lines { get; set; }
    public int CyclomaticComplexity { get; set; }
    public int MethodCount { get; set; }
    public int TypeCount { get; set; }
    public int MaxNestingDepth { get; set; }
    public int MaxMethodLength { get; set; }
}
