using Detective.Core.Analysis;
using Detective.Core.Infrastructure;
using Detective.Core.Model;
using Detective.Core.Roslyn;
using Xunit;

namespace Detective.Tests;

public class AnalyzerTests
{
    [Fact]
    public void Cyclomatic_complexity_counts_decision_points()
    {
        const string code = """
            class C
            {
                int M(int x)
                {
                    if (x > 0 && x < 10)
                    {
                        for (int i = 0; i < x; i++) { }
                    }
                    return x;
                }
            }
            """;
        // base 1 + if + && + for = 4
        Assert.Equal(4, CSharpComplexityAnalyzer.CyclomaticComplexity(code));
    }

    [Fact]
    public void File_metrics_report_methods_and_types()
    {
        const string code = """
            namespace N;
            class A { void M1() { } void M2() { } }
            class B { }
            """;
        var m = CSharpComplexityAnalyzer.FileMetrics(code, "N/A.cs");
        Assert.Equal(2, m.TypeCount);
        Assert.Equal(2, m.MethodCount);
    }

    [Fact]
    public void Extension_blocks_are_not_types_of_their_own()
    {
        const string code = """
            static class Extensions
            {
                extension(string text)
                {
                    bool IsBlank => text.Trim() == "";
                    string Twice() => text + text;
                }
            }
            """;
        var m = CSharpComplexityAnalyzer.FileMetrics(code, "Extensions.cs");
        Assert.Equal(1, m.TypeCount);
        Assert.Equal(1, m.MethodCount);
    }

    [Theory]
    [InlineData(0, "return;")]
    [InlineData(1, "if (a) return;")]
    [InlineData(2, "if (a) if (b) return;")]
    [InlineData(2, "if (a) { { if (b) { return; } } }")]
    [InlineData(1, "if (a) return; else if (b) return; else return;")]
    [InlineData(2, "if (a) return; else { if (b) return; }")]
    [InlineData(2, "while (a) switch (n) { case 1: return; }")]
    [InlineData(2, "try { } catch { foreach (var (x, y) in pairs) M(); }")]
    [InlineData(2, "using (x) using (y) lock (z) M();")]
    [InlineData(3, "for (;;) do { void Local() { if (a) M(); } } while (b);")]
    public void Nesting_depth_counts_control_statements(int expected, string statements) =>
        Assert.Equal(expected, CSharpComplexityAnalyzer.FileMetrics($"class C {{ void M() {{ {statements} }} }}", "C.cs").MaxNestingDepth);

    [Fact]
    public void Glob_matcher_includes_positive_and_excludes_negative()
    {
        var g = new GlobMatcher(new[] { "**/*.cs", "!**/*.g.cs" });
        Assert.True(g.IsMatch("a/b/C.cs"));
        Assert.False(g.IsMatch("a/b/C.g.cs"));
        Assert.False(g.IsMatch("a/b/C.ts"));
    }

    [Theory]
    [InlineData("**/*.{cs,ts}", "a/B.cs a/b.ts", "a/b.css a/b.{cs,ts}")]
    [InlineData("{src,test}/**/*.cs", "src/A.cs test/a/B.cs", "docs/A.cs")]
    [InlineData("src/{a,b{1,2}}/*.cs", "src/a/X.cs src/b1/X.cs src/b2/X.cs", "src/b/X.cs src/b12/X.cs")]
    [InlineData("a{,.g}.cs", "a.cs a.g.cs", "a.x.cs")]
    [InlineData("**/{id}/*.cs", "src/{id}/A.cs", "src/id/A.cs")] // a folder of that name, nothing to choose from
    public void Glob_matcher_supports_alternatives(string glob, string matching, string others)
    {
        var positive = new GlobMatcher(new[] { glob });
        var negative = new GlobMatcher(new[] { "!" + glob });
        Assert.All(matching.Split(' '), path => Assert.True(positive.IsMatch(path) && !negative.IsMatch(path), path));
        Assert.All(others.Split(' '), path => Assert.True(!positive.IsMatch(path) && negative.IsMatch(path), path));
    }

    [Fact]
    public void Coupling_builds_module_matrix_from_deps()
    {
        var deps = new Dictionary<string, List<string>>
        {
            ["src/a/F1.cs"] = new() { "src/b/G.cs" },
            ["src/a/F2.cs"] = new(),
            ["src/b/G.cs"] = new(),
        };
        var config = new Config { Scopes = new() { "src/a", "src/b" } };

        var r = CouplingAnalyzer.Calc(deps, config);

        Assert.Equal(2, r.FileCount[0]); // two files under src/a
        Assert.Equal(1, r.FileCount[1]); // one under src/b
        Assert.Equal(1, r.Matrix[0][1]); // a -> b: one import
        Assert.Equal(0, r.Matrix[1][0]); // b -> a: none
    }

    [Fact]
    public void Coupling_does_not_mix_up_modules_with_a_common_prefix()
    {
        var deps = new Dictionary<string, List<string>>
        {
            ["src/Lib/A.cs"] = new(),
            ["src/Lib.Tests/ATests.cs"] = new() { "src/Lib/A.cs" },
        };
        var config = new Config { Scopes = new() { "src/Lib", "src/Lib.Tests" } };

        var r = CouplingAnalyzer.Calc(deps, config);

        Assert.Equal(new[] { 1, 1 }, r.FileCount);
        Assert.Equal(new[] { 0, 0 }, r.Matrix[0]);
        Assert.Equal(new[] { 1, 0 }, r.Matrix[1]);
    }

    [Fact]
    public void Cohesion_counts_files_that_use_each_other_once()
    {
        var deps = new Dictionary<string, List<string>>
        {
            ["src/a/F1.cs"] = new() { "src/a/F2.cs" },
            ["src/a/F2.cs"] = new() { "src/a/F1.cs" },
            ["src/b/G1.cs"] = new() { "src/b/G2.cs" },
            ["src/b/G2.cs"] = new(),
            ["src/b/G3.cs"] = new() { "src/a/F1.cs" },
        };
        var config = new Config { Scopes = new() { "src/a", "src/b" } };

        Assert.Equal(new[] { 100, 33 }, CouplingAnalyzer.Calc(deps, config).Cohesion);
    }

    [Fact]
    public void Folder_tree_starts_where_it_branches()
    {
        var folders = FolderTree.Build(new[] { "src/app/b/x/F.cs", "src/app/a/G.cs", "src/app/b/H.cs", "src/app/I.cs" });

        var app = Assert.Single(folders);
        Assert.Equal(("app", "src/app"), (app.Name, app.Path));
        Assert.Equal(new[] { "src/app/a", "src/app/b" }, app.Folders.Select(f => f.Path));
        Assert.Equal(new[] { "src/app/b/x" }, app.Folders[1].Folders.Select(f => f.Path));
    }

    [Fact]
    public void Change_coupling_links_modules_changed_together()
    {
        const string log =
            "\"Dev <d@x.io>,2024-01-01T00:00:00+00:00\tinit\"\n" +
            "1\t0\tsrc/a/File.cs\0" +
            "1\t0\tsrc/b/File.cs\0";
        var config = new Config { Scopes = new() { "src/a", "src/b" } };

        var r = ChangeCouplingAnalyzer.Calc(log, config, Limits.None);

        Assert.Equal(1, r.Matrix[0][1]);
        Assert.Equal(1, r.SumOfCoupling[0]);
        Assert.Equal(1, r.SumOfCoupling[1]);
    }
}
