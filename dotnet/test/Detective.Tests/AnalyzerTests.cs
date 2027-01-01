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

    [Fact]
    public void Code_in_every_branch_of_a_condition_counts()
    {
        const string code = """
            class C
            {
            #if NET && !DEBUG
                void M(bool a, bool b, bool c) { if (a && b && c) return; }
            #elif OLD
                struct S { void M(bool a) { while (a) if (a) return; } }
            #else
                void N() { }
            #endif
            #if NET
                [Fast]
            #endif
                void Shared(bool a)
                {
                    if (a)
                    {
            #if DEBUG
                        Log();
            #endif
                    }
                }
            }
            """;
        var m = CSharpComplexityAnalyzer.FileMetrics(code, "C.cs");

        Assert.Equal(7, m.CyclomaticComplexity); // 1 + if, two && + while, if + if
        Assert.Equal(m.CyclomaticComplexity, CSharpComplexityAnalyzer.CyclomaticComplexity(code));
        Assert.Equal(4, m.MethodCount);
        Assert.Equal(2, m.TypeCount);
        Assert.Equal(2, m.MaxNestingDepth);
        Assert.Equal(11, m.MaxMethodLength); // Shared with its attribute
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
        Assert.True(g.IsMatch("a/line\nbreak/C.cs")); // Linux allows that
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

    /// <summary>For example a project in the repository root, and one inside the folder of another.</summary>
    [Fact]
    public void Files_belong_to_the_module_of_the_closest_folder()
    {
        var deps = new Dictionary<string, List<string>>
        {
            ["Program.cs"] = new() { "Models/Item.cs", "Lib/A.cs" },
            ["Models/Item.cs"] = new(),
            ["Lib/A.cs"] = new(),
            ["Lib/Tests/ATests.cs"] = new() { "Lib/A.cs" },
        };
        var log = "\"Dev <d@x.io>,2024-01-01T00:00:00+00:00\tinit\"\n" + string.Concat(deps.Keys.Select(file => $"1\t0\t{file}\0"));
        var config = new Config { Scopes = new() { ".", "Lib", "Lib/Tests" } };

        var coupling = CouplingAnalyzer.Calc(deps, config);
        Assert.Equal(new[] { 2, 1, 1 }, coupling.FileCount);
        Assert.Equal(new[] { new[] { 1, 1, 0 }, new[] { 0, 0, 0 }, new[] { 0, 1, 0 } }, coupling.Matrix);

        Assert.Equal(new[] { 2, 2, 2 }, ChangeCouplingAnalyzer.Calc(log, config, Limits.None).SumOfCoupling);

        var alignment = TeamAlignmentAnalyzer.Calc(log, config, Limits.None, byUser: true, demoMode: false);
        Assert.Equal(new[] { 2, 1, 1 }, config.Scopes.Select(scope => alignment.Modules[scope].Changes.Values.Sum()));

        var hotspots = new HotspotAnalyzer(Path.GetTempPath(), exists: _ => false);
        var aggregated = hotspots.AggregateHotspots(log, config, new HotspotCriteria { MinScore = -1 }, Limits.None);
        Assert.Equal(config.Scopes, aggregated.Aggregated.Select(module => module.Module).Order());
        Assert.Equal(new[] { "Models/Item.cs", "Program.cs" }, FilesOf("."));
        Assert.Equal(new[] { "Lib/A.cs" }, FilesOf("Lib"));
        Assert.Equal(new[] { "Lib/A.cs" }, FilesOf("./Lib")); // how the Angular app asks for it
        Assert.Equal(new[] { "Models/Item.cs" }, FilesOf("Models")); // any folder, not only modules
        Assert.Equal(4, FilesOf("").Count());

        IEnumerable<string> FilesOf(string module) => hotspots
            .FindHotspotFiles(log, config, new HotspotCriteria { MinScore = -1, Module = module }, Limits.None)
            .Hotspots.Select(hotspot => hotspot.FileName).Order(StringComparer.Ordinal);
    }

    [Fact]
    public void A_hotspot_that_took_over_the_name_of_another_file_counts_once_per_commit()
    {
        var log = GitLogParserTests.Log(
            GitLogParserTests.Commit("the new one takes over the name", GitLogParserTests.Renamed("NewMap.cs", "Map.cs")),
            GitLogParserTests.Commit("remove the old one", "Map.cs"),
            GitLogParserTests.Commit("change both", "Map.cs", "NewMap.cs"));
        var config = new Config { Scopes = new() { "." } };

        var hotspot = Assert.Single(new HotspotAnalyzer(Path.GetTempPath(), exists: _ => false)
            .FindHotspotFiles(log, config, new HotspotCriteria { MinScore = -99 }, Limits.None).Hotspots);
        Assert.Equal(("Map.cs", 3, 4), (hotspot.FileName, hotspot.Commits, hotspot.ChangedLines));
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
    public void Folder_tree_offers_the_root_when_it_has_files_of_its_own()
    {
        var folders = FolderTree.Build(new[] { "src/app/F.cs", "Program.cs" });

        Assert.Equal(new[] { ".", "src" }, folders.Select(folder => folder.Path));
        Assert.Equal(".", Assert.Single(FolderTree.Build(new[] { "Program.cs" })).Path);
    }

    [Fact]
    public void Folder_tree_offers_every_module()
    {
        var files = new[] { "client/src/main.ts", "client/src/app/orders/order.ts" };

        Assert.Equal("client", Assert.Single(FolderTree.Build(files, "client", "client/src/app/orders")).Path);
        Assert.Equal(new[] { ".", "client" }, FolderTree.Build(files, ".").Select(folder => folder.Path));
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
