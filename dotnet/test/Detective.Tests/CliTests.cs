using System.Diagnostics;
using System.Text.Json;
using Xunit;

namespace Detective.Tests;

/// <summary>Runs the command-line tool as its own process, like a user or a script does.</summary>
public class CliTests
{
    [Theory]
    [InlineData("--limit-comits 5", "unknown argument '--limit-comits'")]
    [InlineData("one two", "unknown argument 'two'")]
    [InlineData("--limit-commits abc", "--limit-commits needs a whole number from 0 on, not 'abc'")]
    [InlineData("--limit-months -1", "--limit-months needs a whole number from 0 on, not '-1'")]
    [InlineData("--min-score --json", "--min-score needs a value")]
    [InlineData("--module", "--module needs a value")]
    [InlineData("--metric 1", "--metric must be one of McCabe, Length, not '1'")]
    [InlineData("--min-together 0", "--min-together needs a whole number from 1 on, not '0'")]
    [InlineData("--analysis hotspot", "--analysis must be one of coupling, change-coupling, hidden-coupling, hotspots")]
    public void Wrong_arguments_are_reported(string arguments, string expected)
    {
        var (exitCode, output, error) = Run(arguments.Split(' '));

        Assert.Equal(1, exitCode);
        Assert.Empty(output);
        Assert.StartsWith("error: " + expected, error);
    }

    [Fact]
    public void Failed_analyses_are_reported()
    {
        using var repo = new TempGitRepo(); // without commits
        var missing = Path.Combine(repo.Path, "missing");

        var (exitCode, output, error) = Run("--path", missing, "--json");
        Assert.Equal((1, ""), (exitCode, output));
        Assert.Equal($"error: '{missing}' is not a git repository.", error.Trim());

        (exitCode, output, error) = Run("--path", repo.Path, "--json");
        Assert.Equal((1, ""), (exitCode, output));
        Assert.Contains("error: git log failed: ", error);
    }

    [Fact]
    public void Json_is_a_single_document()
    {
        using var repo = TempGitRepo.WithTwoProjects();

        using var all = Json("--path", repo.Path, "--json");
        Assert.Equal(
            new[] { "Coupling", "ChangeCoupling", "HiddenCoupling", "TeamAlignment", "Hotspots", "Code" },
            all.RootElement.EnumerateObject().Select(result => result.Name));

        using var one = Json(repo.Path, "--json", "-a", "Hotspots", "-m", "B");
        var hotspot = Assert.Single(one.RootElement.GetProperty("Hotspots").EnumerateArray());
        Assert.Equal("B/Two.cs", hotspot.GetProperty("FileName").GetString());

        static JsonDocument Json(params string[] args)
        {
            var (exitCode, output, error) = Run(args);
            Assert.True(exitCode == 0, error);
            return JsonDocument.Parse(output);
        }
    }

    [Fact]
    public void Tables_show_which_modules_are_coupled()
    {
        using var repo = TempGitRepo.WithTwoProjects();
        repo.Write("B/B.csproj", """
            <Project Sdk="Microsoft.NET.Sdk">
              <ItemGroup><ProjectReference Include="..\A\A.csproj" /></ItemGroup>
            </Project>
            """);
        repo.Write("B/Two.cs", "class Two : One { }");

        var (_, output, _) = Run("--path", repo.Path);

        Assert.Contains("1×  B  ->  A", output);
        Assert.DoesNotContain("A  ->  B", output);
        Assert.Contains("1×  A  <->  B", output);
    }

    [Fact]
    public void Hidden_coupling_is_shown_from_the_given_number_of_commits_on()
    {
        using var repo = TempGitRepo.WithTwoProjects();
        repo.Write("A/One.cs", "class One { int next; }");
        repo.Commit("change only one");

        var (_, output, _) = Run(repo.Path, "-a", "hidden-coupling", "--min-together", "1");
        Assert.Contains(" 50%     1 of 2    commits  A/One.cs  <->  B/Two.cs", output);

        (_, output, _) = Run(repo.Path, "-a", "hidden-coupling");
        Assert.DoesNotContain("One.cs", output);
        Assert.Contains("(none)", output);
    }

    private static (int ExitCode, string Output, string Error) Run(params string[] args)
    {
        var start = new ProcessStartInfo("dotnet")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        start.ArgumentList.Add(Path.Combine(AppContext.BaseDirectory, "Detective.Cli.dll"));
        foreach (var arg in args) start.ArgumentList.Add(arg);
        using var process = Process.Start(start)!;
        var error = process.StandardError.ReadToEndAsync();
        var output = process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        return (process.ExitCode, output, error.Result);
    }
}
