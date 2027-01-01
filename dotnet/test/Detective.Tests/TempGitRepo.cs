using System.Diagnostics;
using System.Globalization;
using System.Runtime.CompilerServices;

namespace Detective.Tests;

/// <summary>Creates a disposable, isolated git repository for integration tests.</summary>
public sealed class TempGitRepo : IDisposable
{
    public string Path { get; }

    /// <summary>
    /// Hooks, signatures or other settings of whoever runs the tests must not make them fail. If a hook runs them, the
    /// variables of Git even lead to the repository of this code, and the tests would write into that one.
    /// </summary>
    [ModuleInitializer]
    internal static void IgnoreSettingsOfTheUser()
    {
        foreach (var name in Environment.GetEnvironmentVariables().Keys.Cast<string>().Where(name => name.StartsWith("GIT_")))
            Environment.SetEnvironmentVariable(name, null);
        Environment.SetEnvironmentVariable("GIT_CONFIG_GLOBAL", "/dev/null"); // works on Windows, too, but only since Git 2.32
        Environment.SetEnvironmentVariable("GIT_CONFIG_NOSYSTEM", "1");
    }

    public TempGitRepo()
    {
        Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "det-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path);
        Git("init", "-q");
        Git("config", "user.email", "test@example.com");
        Git("config", "user.name", "Test User");
        Git("config", "core.excludesFile", ""); // or Git still reads ~/.config/git/ignore, where .detective can be
    }

    /// <summary>The projects A and B with one class each, in a single commit.</summary>
    public static TempGitRepo WithTwoProjects()
    {
        var repo = new TempGitRepo();
        repo.Write("A/A.csproj", "<Project Sdk=\"Microsoft.NET.Sdk\" />");
        repo.Write("A/One.cs", "class One { }");
        repo.Write("B/B.csproj", "<Project Sdk=\"Microsoft.NET.Sdk\" />");
        repo.Write("B/Two.cs", "class Two { }");
        repo.Commit("init");
        return repo;
    }

    public void Write(string relativePath, string content)
    {
        var full = System.IO.Path.Combine(Path, relativePath.Replace('/', System.IO.Path.DirectorySeparatorChar));
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(full)!);
        File.WriteAllText(full, content);
    }

    /// <summary>Writes some files and commits them with everything else that is new.</summary>
    public void Change(string message, params (string File, string Content)[] files)
    {
        foreach (var (file, content) in files) Write(file, content);
        Commit(message);
    }

    public void Commit(string message)
    {
        Git("add", "-A");
        Git("commit", "-q", "-m", message);
    }

    /// <param name="authored">When a rebased commit was written; the same as <paramref name="date"/> by default.</param>
    public void Commit(string message, DateTimeOffset date, DateTimeOffset? authored = null)
    {
        Git("add", "-A");
        Git(["commit", "-q", "-m", message, "--date", Iso(authored ?? date)], ("GIT_COMMITTER_DATE", Iso(date)));

        static string Iso(DateTimeOffset date) => date.ToString("yyyy-MM-ddTHH:mm:sszzz", CultureInfo.InvariantCulture);
    }

    /// <summary>Merges the history of another repository, which has a first commit of its own.</summary>
    public void Merge(TempGitRepo other, string message = "merge")
    {
        Git("fetch", "-q", other.Path, "HEAD");
        Git("merge", "-q", "--no-ff", "--allow-unrelated-histories", "-m", message, "FETCH_HEAD");
    }

    /// <summary>A clone that lacks the older commits.</summary>
    public TempGitRepo ShallowClone(int depth)
    {
        var clone = new TempGitRepo();
        clone.Git("fetch", "-q", "--depth", $"{depth}", new Uri(Path).AbsoluteUri, "HEAD:shallow");
        clone.Git("checkout", "-q", "shallow");
        return clone;
    }

    /// <summary>A clone that fetches the contents of the files only when it needs them.</summary>
    public TempGitRepo PartialClone()
    {
        Git("config", "uploadpack.allowFilter", "true");
        Git("config", "uploadpack.allowAnySHA1InWant", "true");
        var clone = new TempGitRepo();
        clone.Git("remote", "add", "origin", new Uri(Path).AbsoluteUri);
        clone.Git("fetch", "-q", "--filter=blob:none", "origin", "HEAD:partial");
        clone.Git("checkout", "-q", "partial");
        return clone;
    }

    /// <summary>Moves a file like an editor that does not tell Git.</summary>
    public void Move(string file, string to)
    {
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(System.IO.Path.Combine(Path, to))!);
        File.Move(System.IO.Path.Combine(Path, file), System.IO.Path.Combine(Path, to));
    }

    /// <summary>Runs a git command and returns what it prints.</summary>
    public string Git(params string[] args) => Git(args, []);

    private string Git(string[] args, params (string Name, string Value)[] environment)
    {
        var psi = new ProcessStartInfo("git")
        {
            WorkingDirectory = Path,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (var a in args) psi.ArgumentList.Add(a);
        foreach (var (name, value) in environment) psi.Environment[name] = value;
        using var p = Process.Start(psi)!;
        // Drain both streams asynchronously before waiting, so a large output cannot
        // fill a redirected buffer and deadlock WaitForExit().
        var stdout = p.StandardOutput.ReadToEndAsync();
        var stderr = p.StandardError.ReadToEndAsync();
        p.WaitForExit();
        if (p.ExitCode != 0)
            throw new InvalidOperationException(
                $"git {string.Join(' ', args)} failed: {stderr.Result}{stdout.Result}");
        return stdout.Result;
    }

    public void Dispose()
    {
        try
        {
            if (OperatingSystem.IsWindows()) // does not delete what nobody may write, such as the objects of Git
                foreach (var file in Directory.GetFiles(Path, "*", SearchOption.AllDirectories)) File.SetAttributes(file, FileAttributes.Normal);
            Directory.Delete(Path, recursive: true);
        }
        catch { /* best effort */ }
    }
}
