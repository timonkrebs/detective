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
    public void The_parts_of_a_type_belong_together()
    {
        var deps = Analyze(
            ("A/Order.cs", "namespace Shop; partial class Order { int id; }"),
            ("A/Order.Price.cs", "namespace Shop; partial class Order { int price; }"),
            ("A/Order.History.cs", "namespace History; partial class Order { }"));

        Assert.Equal(new[] { "A/Order.Price.cs" }, deps["A/Order.cs"]);
        Assert.Equal(new[] { "A/Order.cs" }, deps["A/Order.Price.cs"]);
        Assert.Empty(deps["A/Order.History.cs"]);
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

    [Theory]
    [InlineData("object M(Factory f) => f.Create()[0];")]
    [InlineData("object M(Factory f) => f?.Create()?[0];")]
    [InlineData("object M(Factory f) => f.Create()[0] = 1;")]
    [InlineData("Factory M() => new() { Table = { [0] = 1 } };")]
    [InlineData("void M(Factory f) => f.Use(new());")]
    [InlineData("object M(Factory f) => f.Create() + 1;")]
    [InlineData("object M(Factory f) => -f.Create();")]
    [InlineData("void M(Factory f) => f.Table++;")]
    [InlineData("void M(Factory f) => f.Table += 1;")]
    [InlineData("static object field = Factory.Default[0];")]
    [InlineData("int M(Factory f) => (int)f.Create();")]
    [InlineData("string M(Factory f) => f.Create();")]
    [InlineData("static string field = Factory.Default;")]
    [InlineData("void M(Factory f) { foreach (var i in f.Create()) { } }")]
    [InlineData("void M(Factory f) { var (a, b) = f.Create(); }")]
    [InlineData("bool M(Factory f) => f.Create() is (1, 2);")]
    [InlineData("async void M(Factory f) => await f.Create();")]
    [InlineData("object M(Factory f) => from i in f.Create() where i > 0 select i;")]
    [InlineData("object M(Factory f) => from i in f.Create() select i + 1;")]
    [InlineData("Factory M() => new() { Table = { 1 } };")]
    public void Members_without_a_name_count(string member)
    {
        var deps = Analyze(
            ("A/A.csproj", PlainProject),
            ("A/Caller.cs", $"class Caller {{ {member} }}"),
            ("A/Factory.cs", "class Factory { public static Table Default; public Table Table; public Table Create() => null; public void Use(Table t) { } }"),
            ("A/Table.cs", """
                class Table : System.Collections.Generic.List<int>
                {
                    public new object this[int i] { get => i; set { } }
                    public static Table operator +(Table t, int i) => t;
                    public static Table operator -(Table t) => t;
                    public static Table operator ++(Table t) => t;
                    public static explicit operator int(Table t) => 0;
                    public static implicit operator string(Table t) => "";
                    public new Enumerator GetEnumerator() => default;
                    public new void Add(int i) { }
                    public void Deconstruct(out int a, out int b) => a = b = 0;
                    public System.Runtime.CompilerServices.TaskAwaiter GetAwaiter() => default;
                    public Table Where(System.Func<int, bool> f) => this;
                    public Table Select(System.Func<int, int> f) => this;
                }
                """));

        Assert.Equal(new[] { "A/Factory.cs", "A/Table.cs" }, deps["A/Caller.cs"]);
    }

    [Fact]
    public void Built_in_operators_and_arrays_add_no_dependency()
    {
        var deps = Analyze(
            ("A/A.csproj", PlainProject),
            ("A/Caller.cs", "class Caller { bool M(Row a) => a.Kind == a.Kinds[0]; }"),
            ("A/Row.cs", "class Row { public Kind Kind; public Kind[] Kinds; }"),
            ("A/Kind.cs", "enum Kind { }"));

        Assert.Equal(new[] { "A/Row.cs" }, deps["A/Caller.cs"]);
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
                <Project Sdk="Microsoft.NET.Sdk"><ItemGroup>
                  <ProjectReference Include="..\Tool\Tool.csproj" ReferenceOutputAssembly="false" />
                </ItemGroup></Project>
                """),
            ("App/Main.cs", "class Main { Tool.Runner runner; }"),
            ("Tool/Tool.csproj", PlainProject),
            ("Tool/Runner.cs", "namespace Tool; public class Runner { }"));

        Assert.Empty(deps["App/Main.cs"]);
    }

    [Theory]
    [InlineData("""<ItemGroup><Compile Include="..\Shared\*.cs" /></ItemGroup>""")]
    [InlineData("""<Import Project="..\Shared\Shared.projitems" Label="Shared" />""")]
    [InlineData("""<Import Project="$(RepoRoot)Shared\Shared.projitems" Condition="'$(X)' == ''" />""")]
    public void Linked_files_are_compiled_into_every_project_that_includes_them(string include)
    {
        var project = $"""<Project Sdk="Microsoft.NET.Sdk">{include}</Project>""";
        var deps = Analyze(
            ("Shared/Shared.projitems", """<Project><ItemGroup><Compile Include="$(MSBuildThisFileDirectory)Guard.cs" /></ItemGroup></Project>"""),
            ("Shared/Guard.cs", "class Guard { Settings settings; }"),
            ("A/A.csproj", project),
            ("A/Settings.cs", "class Settings { Guard guard; }"),
            ("B/B.csproj", project),
            ("B/Settings.cs", "class Settings { Guard guard; }"),
            ("C/C.csproj", PlainProject),
            ("C/Settings.cs", "public class Settings { }"));

        Assert.Equal(new[] { "Shared/Guard.cs" }, deps["A/Settings.cs"]);
        Assert.Equal(new[] { "Shared/Guard.cs" }, deps["B/Settings.cs"]);
        Assert.Equal(new[] { "A/Settings.cs", "B/Settings.cs" }, deps["Shared/Guard.cs"]);
    }

    [Fact]
    public void Imported_files_count_as_part_of_the_project()
    {
        var deps = Analyze(
            ("build/Common.targets", """
                <Project>
                  <Import Project="Common.targets" />
                  <PropertyGroup><DefineConstants>$(DefineConstants);FEATURE</DefineConstants></PropertyGroup>
                  <ItemGroup><Compile Remove="Old\**" /></ItemGroup>
                </Project>
                """),
            ("A/A.csproj", """
                <Project Sdk="Microsoft.NET.Sdk">
                  <Import Project="..\build\Common.targets" Condition="Exists('..\build\Common.targets')" />
                </Project>
                """),
            ("A/Main.cs", "class Main {\n#if FEATURE\nFeature feature;\n#endif\n}"),
            ("A/Feature.cs", "class Feature { }"),
            ("A/Old/Feature.cs", "class Feature { }"));

        Assert.Equal(new[] { "A/Feature.cs" }, deps["A/Main.cs"]);
        Assert.Equal(2, deps.Count);
    }

    [Theory]
    [InlineData("Other.props", false)]
    [InlineData(@"..\Directory.Build.props", true)]
    [InlineData("$([MSBuild]::GetPathOfFileAbove('Directory.Build.props', '$(MSBuildThisFileDirectory)../'))", true)]
    [InlineData("$([MSBuild]::GetPathOfFileAbove($(MSBuildThisFile), $(MSBuildThisFileDirectory)..))", true)]
    [InlineData(@"$([MSBuild]::GetDirectoryNameOfFileAbove($(MSBuildThisFileDirectory).., Directory.Build.props))\Directory.Build.props", true)]
    public void Only_the_closest_build_props_count_unless_they_import_others(string import, bool readsOther)
    {
        var deps = Analyze(
            ("Directory.Build.props", """<Project><ItemGroup><Using Include="Common" /></ItemGroup></Project>"""),
            ("src/Directory.Build.props", $"""<Project><Import Project="{import}" /></Project>"""),
            ("src/A/A.csproj", PlainProject),
            ("src/A/Main.cs", "class Main { Log log; }"),
            ("src/A/Log.cs", "namespace Common; class Log { }"));

        Assert.Equal(readsOther ? new[] { "src/A/Log.cs" } : Array.Empty<string>(), deps["src/A/Main.cs"]);
    }

    [Fact]
    public void Files_a_project_excludes_do_not_count()
    {
        var deps = Analyze(
            // Read before the files in the folder are added, so this has no effect.
            ("Directory.Build.props", """<Project><ItemGroup><Compile Remove="Store.cs" /></ItemGroup></Project>"""),
            ("Directory.Build.targets", """<Project><ItemGroup><Compile Remove="**\*.old.cs" /></ItemGroup></Project>"""),
            ("A/A.csproj", """
                <Project Sdk="Microsoft.NET.Sdk">
                  <ItemGroup>
                    <Compile Remove="legacy\**;Draft.cs" />
                    <Compile Include="Legacy\Kept.cs" />
                    <Compile Include="..\Shared\*.cs" Exclude="..\Shared\Other.cs" />
                  </ItemGroup>
                  <ItemGroup Condition="'$(TargetFramework)' == 'net48'">
                    <Compile Remove="Modern.cs" />
                  </ItemGroup>
                </Project>
                """),
            ("A/Main.cs", "class Main { Store store; Kept kept; Modern modern; Linked linked; }"),
            ("A/Store.cs", "class Store { }"),
            ("A/Store.old.cs", "class Store { }"),
            ("A/Modern.cs", "class Modern { }"),
            ("A/Draft.cs", "class Store { }"),
            ("A/Legacy/Store.cs", "class Store { Main main; }"),
            ("A/Legacy/Kept.cs", "class Kept { }"),
            ("Shared/Linked.cs", "class Linked { }"),
            ("Shared/Other.cs", "class Linked { }"));

        Assert.Equal(new[] { "A/Legacy/Kept.cs", "A/Modern.cs", "A/Store.cs", "Shared/Linked.cs" }, deps["A/Main.cs"]);
        // Shared/Other.cs belongs to no project at all, like files in a repo without projects.
        Assert.Equal(
            new[] { "A/Legacy/Kept.cs", "A/Main.cs", "A/Modern.cs", "A/Store.cs", "Shared/Linked.cs", "Shared/Other.cs" },
            deps.Keys.Order(StringComparer.Ordinal));
    }

    [Theory]
    [InlineData("""<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><EnableDefaultCompileItems>false</EnableDefaultCompileItems></PropertyGroup>{0}</Project>""", false)]
    [InlineData("""<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><EnableDefaultItems>False</EnableDefaultItems></PropertyGroup>{0}</Project>""", false)]
    [InlineData("""<Project ToolsVersion="4.0" xmlns="http://schemas.microsoft.com/developer/msbuild/2003">{0}</Project>""", false)] // before the SDKs
    [InlineData("""<Project><Import Project="Sdk.props" Sdk="Microsoft.NET.Sdk" />{0}</Project>""", true)]
    [InlineData("""<Project><Sdk Name="Microsoft.NET.Sdk" />{0}</Project>""", true)]
    [InlineData("""<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup Condition="$(X)"><EnableDefaultItems>false</EnableDefaultItems></PropertyGroup>{0}</Project>""", true)]
    [InlineData("""<Project ToolsVersion="4.0"><Import Project="Files.projitems" /></Project>""", true)] // the list is elsewhere
    public void Projects_can_list_their_files(string project, bool compilesAll)
    {
        const string list = """<ItemGroup><Compile Include="main.cs;Parts\*.cs" Exclude="Parts\Old.cs" /></ItemGroup>""";
        var deps = Analyze(
            ("A/A.csproj", project.Replace("{0}", list)),
            ("A/Main.cs", "class Main { Part part; }"),
            ("A/Parts/Part.cs", "class Part { }"),
            ("A/Parts/Old.cs", "class Old { }"),
            ("A/Unlisted.cs", "class Part { }"));

        Assert.Equal(compilesAll ? 4 : 2, deps.Count);
        Assert.Equal(compilesAll ? new[] { "A/Parts/Part.cs", "A/Unlisted.cs" } : new[] { "A/Parts/Part.cs" }, deps["A/Main.cs"]);
    }

    [Fact]
    public void Files_excluded_from_one_project_can_belong_to_another()
    {
        var deps = Analyze(
            ("A/A.csproj", """<Project Sdk="Microsoft.NET.Sdk"><ItemGroup><Compile Remove="Tests\**;Fake.cs" /></ItemGroup></Project>"""),
            ("A/One.cs", "public class One { }"),
            ("A/Fake.cs", "class Fake { One one; }"),
            ("A/Tests/Tests.csproj", """
                <Project Sdk="Microsoft.NET.Sdk"><ItemGroup>
                  <ProjectReference Include="..\A.csproj" />
                  <Compile Include="..\Fake.cs" />
                </ItemGroup></Project>
                """),
            ("A/Tests/OneTests.cs", "class OneTests { One one; Fake fake; }"));

        Assert.Equal(new[] { "A/Fake.cs", "A/One.cs" }, deps["A/Tests/OneTests.cs"]);
        Assert.Equal(new[] { "A/One.cs" }, deps["A/Fake.cs"]);
    }

    [Theory]
    [InlineData("<TargetFramework>net8.0</TargetFramework>", "Core Net8OrLater Slow")]
    [InlineData("<TargetFramework>net6.0-windows</TargetFramework>", "Core Slow Windows")]
    [InlineData("<TargetFramework>net6.0-windows10.0.19041.0</TargetFramework>", "Core Slow Windows Windows10")]
    [InlineData("<TargetFramework>net6.0-android</TargetFramework>", "Android33OrLater Core Slow")]
    [InlineData("<TargetFramework>net6.0-android31.0</TargetFramework>", "Core Slow")]
    [InlineData("<TargetFramework>uap10.0</TargetFramework>", "Slow Uwp")]
    [InlineData("<TargetFramework>netstandard2.0</TargetFramework>", "Slow Standard")]
    [InlineData("<TargetFrameworks>net48;net8.0</TargetFrameworks>", "Core Framework Net8OrLater Slow")]
    [InlineData("<TargetFramework>net6.0</TargetFramework><DefineConstants>$(DefineConstants);FAST</DefineConstants>", "Core Fast")]
    [InlineData("<TargetFramework>net6.0</TargetFramework><DefineConstants Condition=\"$(X)\">$(DefineConstants);FAST</DefineConstants>", "Core Fast Slow")]
    // Old project files: constants for each configuration, none for the framework.
    [InlineData("<TargetFrameworkVersion>v4.8</TargetFrameworkVersion><DefineConstants>OLD,FAST TRACE</DefineConstants>", "Fast")]
    [InlineData("<TargetFrameworkVersion>v4.8</TargetFrameworkVersion><DefineConstants Condition=\"$(X)\">FAST</DefineConstants>", "Fast Slow")]
    // Unknown frameworks could be any.
    [InlineData("<TargetFrameworks>$(LibraryFrameworks)</TargetFrameworks>", "Core Framework Net8OrLater Slow Standard")]
    [InlineData("", "Core Framework Net8OrLater Slow Standard")]
    public void Conditional_code_counts_when_the_project_defines_its_symbols(string properties, string used)
    {
        const string code = """
            class Main
            {
            #if NETCOREAPP
                Core core;
            #elif NETFRAMEWORK
                Framework framework;
            #elif NETSTANDARD
                Standard standard;
            #endif
            #if NET8_0_OR_GREATER
                Net8OrLater net8OrLater;
            #endif
            #if WINDOWS
                Windows windows;
            #endif
            #if WINDOWS10_0_17763_0_OR_GREATER && !WINDOWS10_0_22000_0_OR_GREATER
                Windows10 windows10;
            #endif
            #if ANDROID33_0_OR_GREATER
                Android33OrLater android33OrLater;
            #endif
            #if UAP
                Uwp uwp;
            #endif
            #if FAST
                Fast fast;
            #else
                Slow slow;
            #endif
            #if NEVER
                Never never;
            #endif
            }
            """;
        var types = "Core Framework Standard Net8OrLater Windows Windows10 Android33OrLater Uwp Fast Slow Never".Split(' ');

        var deps = Analyze(types.Select(type => ($"A/{type}.cs", $"class {type} {{ }}"))
            .Append(("A/A.csproj", $"<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup>{properties}</PropertyGroup></Project>"))
            .Append(("A/Main.cs", code)).ToArray());

        Assert.Equal(used, string.Join(' ', deps["A/Main.cs"].Select(Path.GetFileNameWithoutExtension)));
    }

    [Fact]
    public void Code_for_any_framework_and_configuration_counts()
    {
        var deps = Analyze(
            ("Lib/Lib.csproj", "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><TargetFrameworks>net8.0;net48</TargetFrameworks></PropertyGroup></Project>"),
            ("Lib/Clock.cs", "#if NETFRAMEWORK\npublic class Clock { }\n#endif"),
            ("Lib/Timer.cs", "#if NET\npublic class Timer { }\n#else\npublic class Timer { Clock clock; }\n#endif"),
            ("App/App.csproj", References(@"..\Lib\Lib.csproj")),
            ("App/Main.cs", "class Main {\n#if DEBUG\nClock clock;\n#else\nTimer timer;\n#endif\n}"));

        Assert.Equal(new[] { "Lib/Clock.cs", "Lib/Timer.cs" }, deps["App/Main.cs"]);
        Assert.Equal(new[] { "Lib/Clock.cs" }, deps["Lib/Timer.cs"]);
    }

    [Fact]
    public void Types_of_every_branch_are_visible_in_other_files_and_projects()
    {
        const string api = """
            #if NET8_0_OR_GREATER
            public class Modern { }
            public delegate void ModernHandler();
            #else
            public class Legacy { public Shared Next; }
            public delegate void LegacyHandler();
            #endif
            """;
        const string adapter = """
            #if NET8_0_OR_GREATER
            class Adapter { Modern modern; }
            #else
            class Adapter { int Size(Legacy legacy) => legacy.Next.Size; }
            #endif
            """;
        var deps = Analyze(
            ("Lib/Lib.csproj", "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><TargetFrameworks>net8.0;net48</TargetFrameworks></PropertyGroup></Project>"),
            ("Lib/Api.cs", api),
            ("Lib/Shared.cs", "public class Shared { public int Size; }"),
            ("Lib/Adapter.cs", adapter),
            ("Lib/Polyfill.cs", "#if NET48\nclass Polyfill { Legacy legacy; }\n#endif"),
            ("App/App.csproj", References(@"..\Lib\Lib.csproj")),
            ("App/New.cs", "class New { Modern modern; }"),
            ("App/NewHandler.cs", "class NewHandler { ModernHandler handler; }"),
            ("App/Old.cs", "class Old { Legacy legacy; }"),
            ("App/OldHandler.cs", "class OldHandler { LegacyHandler handler; }"));

        Assert.Equal(new[] { "Lib/Api.cs", "Lib/Shared.cs" }, deps["Lib/Adapter.cs"]);
        foreach (var file in deps.Keys.Where(file => file.StartsWith("App/") || file == "Lib/Polyfill.cs"))
            Assert.Equal(new[] { "Lib/Api.cs" }, deps[file]);
    }

    [Theory]
    [InlineData("<TargetFramework>net10.0</TargetFramework>", "Net80")]
    [InlineData("<TargetFramework>net10.0-windows</TargetFramework>", "Windows")]
    [InlineData("<TargetFramework>net6.0</TargetFramework>", "Standard21")] // net8.0 is too new
    [InlineData("<TargetFramework>netcoreapp2.1</TargetFramework>", "Standard20")]
    [InlineData("<TargetFramework>netstandard2.0</TargetFramework>", "Standard20")]
    [InlineData("<TargetFramework>net48</TargetFramework>", "Net48")]
    [InlineData("<TargetFramework>net472</TargetFramework>", "Net40")]
    [InlineData("<TargetFrameworks>net48;net8.0</TargetFrameworks>", "Net48", "Net80")]
    [InlineData("<TargetFramework>uap10.0</TargetFramework>", "Uwp")]
    [InlineData("<TargetFramework>monoandroid10.0</TargetFramework>", "Standard20")]
    // Old project files
    [InlineData("<TargetFrameworkVersion>v4.8</TargetFrameworkVersion>", "Net48")]
    [InlineData("<TargetFrameworkVersion>v4.7.2</TargetFrameworkVersion>", "Net40")]
    public void Projects_see_the_build_of_a_reference_that_fits_their_framework(string framework, params string[] expected)
    {
        const string factory = """
            public class Factory
            {
            #if NET48_OR_GREATER
                public Net48 Create() => null;
            #elif NETFRAMEWORK
                public Net40 Create() => null;
            #elif NETSTANDARD2_1_OR_GREATER
                public Standard21 Create() => null;
            #elif NETSTANDARD
                public Standard20 Create() => null;
            #elif WINDOWS
                public Windows Create() => null;
            #elif NET
                public Net80 Create() => null;
            #elif UAP
                public Uwp Create() => null;
            #endif
            }
            """;
        var types = "Net40 Net48 Net80 Standard20 Standard21 Uwp Windows".Split(' ');
        var deps = Analyze(types.Select(type => ($"Lib/{type}.cs", $"public class {type} {{ public int Size; }}")).Concat(new[]
        {
            ("Lib/Lib.csproj", "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><TargetFrameworks>net8.0;net8.0-windows;netstandard2.1;netstandard2.0;net48;net40;uap10.0</TargetFrameworks></PropertyGroup></Project>"),
            ("Lib/Factory.cs", factory),
            // This project sees another build of the factory, but passes on the one its own users see.
            ("Middle/Middle.csproj", "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><TargetFramework>netstandard2.0</TargetFramework></PropertyGroup><ItemGroup><ProjectReference Include=\"..\\Lib\\Lib.csproj\" /></ItemGroup></Project>"),
            ("Middle/Provider.cs", "public class Provider { public Factory Value; }"),
            ("App/App.csproj", $"<Project><PropertyGroup>{framework}</PropertyGroup><ItemGroup><ProjectReference Include=\"..\\Middle\\Middle.csproj\" /></ItemGroup></Project>"),
            ("App/Main.cs", "class Main { int Size(Provider provider) => provider.Value.Create().Size; }"),
        }).ToArray());

        Assert.Equal(expected.Select(type => $"Lib/{type}.cs").Prepend("Lib/Factory.cs").Append("Middle/Provider.cs"), deps["App/Main.cs"]);
    }

    [Theory]
    [InlineData("partial class Factory { public Old Create(int size) => null; }", "", "provider.Factory.Create(1).Size")]
    [InlineData("partial class Factory { public Old this[int i] => null; }", "partial class Factory { public New this[int i] => null; }", "provider.Factory[0].Size")]
    [InlineData("class Derived : Old { }", "class Derived : New { }", "provider.GetDerived().Size")]
    [InlineData("global using Item = Old;", "global using Item = New;", "provider.GetItem().Size")]
    public void Code_without_if_counts_for_every_framework_as_well(string framework, string core, string use)
    {
        const string provider = """
            public class Provider
            {
                public Factory Factory;
                public Derived GetDerived() => null;
                public Item GetItem() => null;
            }
            public partial class Factory { public New Create(int size, int height = 0) => null; }
            """;
        const string project = "<PropertyGroup><TargetFrameworks>net8.0;net48</TargetFrameworks></PropertyGroup>";
        var deps = Analyze(
            ("Lib/Lib.csproj", $"<Project Sdk=\"Microsoft.NET.Sdk\">{project}</Project>"),
            ("Lib/Provider.cs", provider),
            ("Lib/Conditional.cs", $"#if NETFRAMEWORK\n{framework}\n#else\n{core}\n#endif"),
            ("Lib/Old.cs", "public class Old { public int Size; }"),
            ("Lib/New.cs", "public class New { public int Size; }"),
            ("App/App.csproj", $"<Project Sdk=\"Microsoft.NET.Sdk\">{project}<ItemGroup><ProjectReference Include=\"..\\Lib\\Lib.csproj\" /></ItemGroup></Project>"),
            ("App/Main.cs", $"class Main {{ int Get(Provider provider) => {use}; }}"));

        Assert.Equal(new[] { "Lib/New.cs", "Lib/Old.cs" }, deps["App/Main.cs"].Where(file => file is "Lib/New.cs" or "Lib/Old.cs"));
    }

    [Theory]
    [InlineData("#if NET\nusing Core;\n#else\nusing Framework;\n#endif\nclass Main { void Run() { Item item = null; } }")]
    [InlineData("class Main { void Run(Provider provider) { var item = provider.Item; } }")]
    public void The_same_code_can_mean_something_else_for_another_framework(string main)
    {
        var deps = Analyze(
            ("A/A.csproj", "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><TargetFrameworks>net8.0;net48</TargetFrameworks></PropertyGroup></Project>"),
            ("A/Item.Core.cs", "namespace Core; class Item { }"),
            ("A/Item.Framework.cs", "namespace Framework; class Item { }"),
            ("A/Provider.cs", "#if NET\nusing Core;\n#else\nusing Framework;\n#endif\nclass Provider { public Item Item; }"),
            ("A/Main.cs", main));

        Assert.Equal(new[] { "A/Item.Core.cs", "A/Item.Framework.cs" }, deps["A/Main.cs"].Where(file => file != "A/Provider.cs"));
    }

    [Fact]
    public void Code_for_a_constant_sees_every_build_of_a_reference()
    {
        const string factory = """
            public class Factory
            {
            #if NETFRAMEWORK
                public Old CreateOld() => null;
            #endif
            #if SPECIAL
                public Special CreateSpecial() => null;
            #endif
            }
            """;
        const string main = """
            class Main
            {
            #if OLD
                int Old(Factory factory) => factory.CreateOld().Size;
            #endif
                int Special(Factory factory) => factory.CreateSpecial().Size;
            }
            """;
        var deps = Analyze(
            ("Lib/Lib.csproj", """
                <Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><TargetFrameworks>net8.0;net48</TargetFrameworks></PropertyGroup>
                <PropertyGroup Condition="'$(Configuration)|$(Platform)' == 'Debug|AnyCPU'"><DefineConstants>DEBUG;TRACE;SPECIAL</DefineConstants></PropertyGroup></Project>
                """),
            ("Lib/Factory.cs", factory),
            ("Lib/Old.cs", "public class Old { public int Size; }"),
            ("Lib/Special.cs", "public class Special { public int Size; }"),
            ("App/App.csproj", """
                <Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><TargetFrameworks>net8.0;net48</TargetFrameworks></PropertyGroup>
                <PropertyGroup Condition="'$(TargetFramework)' == 'net48'"><DefineConstants>$(DefineConstants);OLD</DefineConstants></PropertyGroup>
                <ItemGroup><ProjectReference Include="..\Lib\Lib.csproj" /></ItemGroup></Project>
                """),
            ("App/Main.cs", main));

        Assert.Equal(new[] { "Lib/Factory.cs", "Lib/Old.cs", "Lib/Special.cs" }, deps["App/Main.cs"]);
    }

    [Theory]
    [InlineData("net8.0", "Lib/Clock.Core.cs")]
    [InlineData("net48", "Lib/Clock.Framework.cs", "Lib/HashCode.cs")]
    public void Types_for_other_frameworks_do_not_count_when_there_is_one_for_this(string framework, params string[] expected)
    {
        var deps = Analyze(
            ("Lib/Lib.csproj", "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><TargetFrameworks>net8.0;net48</TargetFrameworks></PropertyGroup></Project>"),
            ("Lib/Clock.Core.cs", "#if NET\npublic class Clock { }\n#endif"),
            ("Lib/Clock.Framework.cs", "#if !NET\npublic class Clock { }\n#endif"),
            ("Lib/HashCode.cs", "#if !NET\nnamespace System { public struct HashCode { } }\n#endif"),
            ("App/App.csproj", $"<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><TargetFramework>{framework}</TargetFramework></PropertyGroup><ItemGroup><ProjectReference Include=\"..\\Lib\\Lib.csproj\" /></ItemGroup></Project>"),
            ("App/Main.cs", "using System; class Main { Clock clock; HashCode hash; }"));

        Assert.Equal(expected, deps["App/Main.cs"]);
    }

    [Fact]
    public void Conditional_references_never_replace_real_ones()
    {
        // MSBuild reads the condition: only test projects get the helpers.
        const string targets = """
            <Project><ItemGroup Condition="$(MSBuildProjectName.EndsWith('Tests'))">
              <ProjectReference Include="$(MSBuildThisFileDirectory)Helpers\Helpers.csproj" />
            </ItemGroup></Project>
            """;
        var deps = Analyze(
            ("Directory.Build.targets", targets),
            ("Base/Base.csproj", PlainProject),
            ("Base/Model.cs", "public class Model { }"),
            ("Base.Tests/Base.Tests.csproj", PlainProject),
            ("Base.Tests/ModelTests.cs", "class ModelTests { Helper helper; Model model; }"),
            ("Helpers/Helpers.csproj", References(@"..\Base\Base.csproj")),
            ("Helpers/Helper.cs", "public class Helper { Model model; }"));

        Assert.Equal(new[] { "Base/Model.cs" }, deps["Helpers/Helper.cs"]);
        Assert.Equal(new[] { "Base/Model.cs", "Helpers/Helper.cs" }, deps["Base.Tests/ModelTests.cs"]);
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

    [Theory]
    [InlineData("new Row(typeof(Row), Row.Create(1))")]
    [InlineData("new(typeof(Row), Row.Default[1] + Row.Default[2])")]
    public void Large_tables_in_fields_do_not_slow_down_the_analysis(string row)
    {
        var rows = string.Join(", ", Enumerable.Repeat(row, 2000));
        var watch = Stopwatch.StartNew();

        var deps = Analyze(
            ("A/A.csproj", PlainProject),
            ("A/Table.cs", $"class Table {{ static readonly Row[] Rows = {{ {rows} }}; }}"),
            ("A/Row.cs", """
                class Row
                {
                    public Row(object a, object b) { }
                    public static Row Default;
                    public static Row Create(int i) => null;
                    public Row this[int i] => null;
                    public static Row operator +(Row a, Row b) => a;
                }
                """));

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
