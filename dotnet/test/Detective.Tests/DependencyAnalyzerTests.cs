using System.Diagnostics;
using Detective.Core.Roslyn;

namespace Detective.Tests;

public class DependencyAnalyzerTests
{
    private const string PlainProject = "<Project Sdk=\"Microsoft.NET.Sdk\" />";

    [Fact]
    public void Only_files_whose_types_are_used_count()
    {
        var deps = Analyze(
            ("A/A.csproj", References(@"..\B\B.csproj")),
            ("A/Uses.cs", "using B; class Uses { Helper helper; }"),
            ("A/ImportsOnly.cs", "using B; class ImportsOnly { }"),
            ("B/B.csproj", PlainProject),
            ("B/Helper.cs", "namespace B; public class Helper { }"),
            ("B/Other.cs", "namespace B; public class Other { }"));

        Assert.Equal(new[] { "B/Helper.cs" }, deps["A/Uses.cs"]);
        Assert.Empty(deps["A/ImportsOnly.cs"]);
    }

    [Fact]
    public void Types_of_the_same_name_belong_to_the_referenced_project()
    {
        var deps = Analyze(
            ("App1/App1.csproj", References(@"..\Lib1\Lib1.csproj")),
            ("App1/Main.cs", "using Shared; class Main { Counter counter; }"),
            ("App2/App2.csproj", References(@"..\Lib2\Lib2.csproj")),
            ("App2/Main.cs", "using Shared; class Main { Counter counter; }"),
            ("Lib1/Lib1.csproj", PlainProject),
            ("Lib1/Counter.cs", "namespace Shared; public class Counter { }"),
            ("Lib2/Lib2.csproj", PlainProject),
            ("Lib2/Counter.cs", "namespace Shared; public class Counter { }"),
            // Same namespace, but nobody references this project.
            ("Lib3/Lib3.csproj", PlainProject),
            ("Lib3/Counter.cs", "namespace Shared; public class Counter { }"));

        Assert.Equal(new[] { "Lib1/Counter.cs" }, deps["App1/Main.cs"]);
        Assert.Equal(new[] { "Lib2/Counter.cs" }, deps["App2/Main.cs"]);
    }

    [Fact]
    public void Members_count_even_when_their_type_is_not_named()
    {
        var deps = Analyze(
            ("A/A.csproj", PlainProject),
            ("A/Caller.cs", "class Caller { int M(Factory f) => f.Create().Size.Twice(); }"),
            ("A/Factory.cs", "class Factory { public Product Create() => new(); }"),
            ("A/Product.cs", "class Product { public int Size => 1; }"),
            ("A/Extensions.cs", "static class Extensions { public static int Twice(this int i) => 2 * i; }"));

        Assert.Equal(new[] { "A/Extensions.cs", "A/Factory.cs", "A/Product.cs" }, deps["A/Caller.cs"]);
    }

    [Fact]
    public void Members_of_extension_blocks_count()
    {
        var deps = Analyze(
            ("A/A.csproj", PlainProject),
            ("A/Caller.cs", "class Caller { bool M(string s) => s.IsBlank; }"),
            ("A/Extensions.cs", "static class Extensions { extension(string s) { public bool IsBlank => s.Trim() == \"\"; } }"));

        Assert.Equal(new[] { "A/Extensions.cs" }, deps["A/Caller.cs"]);
    }

    [Fact]
    public void References_are_transitive_and_can_come_from_build_props()
    {
        var deps = Analyze(
            ("Directory.Build.props", """
                <Project>
                  <ItemGroup>
                    <ProjectReference Include="$(MSBuildThisFileDirectory)Common\Common.csproj" Condition="'$(MSBuildProjectName)' != 'Common'" />
                    <Using Include="Common" />
                  </ItemGroup>
                </Project>
                """),
            ("Common/Common.csproj", PlainProject),
            ("Common/Log.cs", "namespace Common; public class Log { }"),
            ("App/App.csproj", References("$(SolutionDir)Middle/Middle.csproj")),
            ("App/Main.cs", "class Main { Log log; Base.Model model; }"),
            ("Middle/Middle.csproj", References(@"..\Base\Base.csproj")),
            ("Base/Base.csproj", PlainProject),
            ("Base/Model.cs", "namespace Base; public class Model { }"));

        Assert.Equal(new[] { "Base/Model.cs", "Common/Log.cs" }, deps["App/Main.cs"]);
    }

    [Fact]
    public void References_that_only_order_the_build_do_not_count()
    {
        var deps = Analyze(
            ("App/App.csproj", """
                <Project><ItemGroup>
                  <ProjectReference Include="..\Tool\Tool.csproj" ReferenceOutputAssembly="false" />
                </ItemGroup></Project>
                """),
            ("App/Main.cs", "class Main { Tool.Runner runner; }"),
            ("Tool/Tool.csproj", PlainProject),
            ("Tool/Runner.cs", "namespace Tool; public class Runner { }"));

        Assert.Empty(deps["App/Main.cs"]);
    }

    [Fact]
    public void Linked_files_are_compiled_into_every_project_that_includes_them()
    {
        var deps = Analyze(
            ("Shared/Guard.cs", "class Guard { Settings settings; }"),
            ("A/A.csproj", """<Project><ItemGroup><Compile Include="..\Shared\*.cs" /></ItemGroup></Project>"""),
            ("A/Settings.cs", "class Settings { Guard guard; }"),
            ("B/B.csproj", """<Project><ItemGroup><Compile Include="..\Shared\*.cs" /></ItemGroup></Project>"""),
            ("B/Settings.cs", "class Settings { Guard guard; }"));

        Assert.Equal(new[] { "Shared/Guard.cs" }, deps["A/Settings.cs"]);
        Assert.Equal(new[] { "Shared/Guard.cs" }, deps["B/Settings.cs"]);
        Assert.Equal(new[] { "A/Settings.cs", "B/Settings.cs" }, deps["Shared/Guard.cs"]);
    }

    [Fact]
    public void Circular_references_do_not_hang()
    {
        var deps = Analyze(
            ("A/A.csproj", References(@"..\B\B.csproj")),
            ("A/One.cs", "public class One { }"),
            ("B/B.csproj", References(@"..\A\A.csproj")),
            ("B/Two.cs", "public class Two { }"));

        Assert.Equal(new[] { "A/One.cs", "B/Two.cs" }, deps.Keys.Order());
    }

    [Fact]
    public void Works_without_project_files_and_with_a_project_in_the_root()
    {
        var files = new[]
        {
            ("Main.cs", "class Main { Lib.Helper helper; }"),
            ("Lib/Helper.cs", "namespace Lib; class Helper { }"),
        };

        Assert.Equal(new[] { "Lib/Helper.cs" }, Analyze(files)["Main.cs"]);
        Assert.Equal(new[] { "Lib/Helper.cs" }, Analyze(files.Append(("App.csproj", PlainProject)).ToArray())["Main.cs"]);
    }

    /// <summary>Names in field initializers are looked up in a different way than in method bodies.</summary>
    [Fact]
    public void Field_initializers_give_the_same_dependencies_as_method_bodies()
    {
        var expressions = new[]
        {
            "new Row { Value = Kinds.First }", "new Row(Factory.Create(1))", "new N.Row(value: 1)", "global::N.Kinds.First",
            "N.Factory.Create(1).With(x => x).Value", "Factory.Create(1)?.With(x => x)?.Value", "(Func<int, Row>)Factory.Create",
            "new Box<Row>(new Row())", "Factory.Wrap<Row>(null)", "Box<Row>.Size", "typeof(Row)", "nameof(Kinds.First)", "(Row)null",
            "default(Row)", "Factory.Any as Row", "Factory.Any is Row { Value: 1 } row", "(Func<Row, int>)((Row r) => r.Value)",
            "(Func<int>)(() => { var row = Factory.Create(1); return row.Value; })", "from row in new[] { new Row() } select row.Value",
            "Kinds.First switch { Kinds.First => new Row(), _ => null }", "new { Kind = N.Kinds.First }", "(a: new Row(), b: 1)",
            "Unknown.Call(new Row(), Kinds.First)", "new Unknown.Type(new Row())", "$\"{Kinds.First}\"",
        };
        const string usings = "using System; using System.Linq; using N;";
        var files = expressions.SelectMany((e, i) => new[]
        {
            ($"A/Field{i}.cs", $"{usings} class Field{i} {{ static readonly object[] All = {{ {e} }}; object One {{ get; }} = {e}; }}"),
            ($"A/Method{i}.cs", $"{usings} class Method{i} {{ object[] All() => new object[] {{ {e} }}; object One() {{ return {e}; }} }}"),
        });

        var deps = Analyze(files
            .Append(("A/A.csproj", PlainProject))
            .Append(("A/Row.cs", "namespace N; public class Row { public Row(int value = 0) { } public int Value; public Row With(System.Func<Row, Row> f) => this; }"))
            .Append(("A/Kinds.cs", "namespace N; public static class Kinds { public const int First = 1; }"))
            .Append(("A/Box.cs", "namespace N; public class Box<T> { public Box(T item) { } public const int Size = 1; }"))
            .Append(("A/Factory.cs", "namespace N; public static class Factory { public static object Any; public static Row Create(int i) => null; public static T Wrap<T>(T t) => t; }"))
            .ToArray());

        for (var i = 0; i < expressions.Length; i++)
        {
            Assert.NotEmpty(deps[$"A/Method{i}.cs"]);
            Assert.True(deps[$"A/Method{i}.cs"].SequenceEqual(deps[$"A/Field{i}.cs"]), expressions[i]);
        }
    }

    [Fact]
    public void Large_tables_in_fields_do_not_slow_down_the_analysis()
    {
        var rows = string.Join(", ", Enumerable.Range(0, 2000).Select(i => $"new Row(typeof(Row), Row.Create({i}))"));
        var watch = Stopwatch.StartNew();

        var deps = Analyze(
            ("A/A.csproj", PlainProject),
            ("A/Table.cs", $"class Table {{ static readonly Row[] Rows = {{ {rows} }}; }}"),
            ("A/Row.cs", "class Row { public Row(object a, object b) { } public static Row Create(int i) => null; }"));

        Assert.Equal(new[] { "A/Row.cs" }, deps["A/Table.cs"]);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(15), $"took {watch.Elapsed}");
    }

    [Fact]
    public void Excluded_files_are_not_reported_but_code_using_them_still_resolves()
    {
        var deps = Analyze(new[] { "**/*.cs", "!**/*.g.cs" },
            ("A/A.csproj", PlainProject),
            ("A/Caller.cs", "class Caller { int M(Generated g) => g.Product.Size; }"),
            ("A/Generated.g.cs", "class Generated { public Product Product => new(); }"),
            ("A/Product.cs", "class Product { public int Size => 1; }"));

        Assert.Equal(new[] { "A/Product.cs" }, deps["A/Caller.cs"]);
        Assert.DoesNotContain("A/Generated.g.cs", deps.Keys);
    }

    [Fact]
    public void Build_output_and_npm_packages_are_ignored()
    {
        var deps = Analyze(
            ("A/A.csproj", PlainProject),
            ("A/Main.cs", "class Main { }"),
            ("A/obj/Debug/Main.g.cs", "class Generated { }"),
            ("A/bin/Copy.cs", "class Copy { }"),
            ("web/node_modules/pkg/Sample.cs", "class Sample { }"),
            (".config/Script.cs", "class Script { }"));

        Assert.Equal(new[] { "A/Main.cs" }, deps.Keys);
    }

    private static string References(string project) =>
        $"""<Project Sdk="Microsoft.NET.Sdk"><ItemGroup><ProjectReference Include="{project}" /></ItemGroup></Project>""";

    private static Dictionary<string, List<string>> Analyze(params (string Path, string Content)[] files) =>
        Analyze(new[] { "**/*.cs" }, files);

    private static Dictionary<string, List<string>> Analyze(string[] fileGlobs, params (string Path, string Content)[] files)
    {
        using var repo = new TempGitRepo();
        foreach (var (path, content) in files) repo.Write(path, content);
        return RoslynDependencyAnalyzer.BuildDeps(repo.Path, fileGlobs);
    }
}
