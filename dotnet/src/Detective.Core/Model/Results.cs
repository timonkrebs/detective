namespace Detective.Core.Model;

/// <summary>Complexity metric used when scoring hotspots.</summary>
public enum ComplexityMetric
{
    /// <summary>McCabe cyclomatic complexity (computed with Roslyn for C#).</summary>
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
