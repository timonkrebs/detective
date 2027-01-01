using System.ComponentModel;
using System.Diagnostics;
using System.Text;

namespace Detective.Core.Git;

internal static class ProcessRunner
{
    private static readonly HashSet<Process> Running = new();
    private static bool _isStopped;

    /// <summary>What a git command prints. If it fails, its error message is thrown.</summary>
    public static string Git(string repoPath, string[] args, params (string Name, string Value)[] environment)
    {
        var (code, output, error) = Run(args, repoPath, environment);
        if (code == 0) return output;
        var command = args.Where((arg, i) => arg != "-c" && args.ElementAtOrDefault(i - 1) != "-c").First(); // "-c name=value" goes before it
        throw new InvalidOperationException($"git {command} failed: {error.Trim()}");
    }

    public static (int ExitCode, string StdOut, string StdErr) Run(
        IEnumerable<string> args, string repoPath, params (string Name, string Value)[] environment)
    {
        var psi = StartInfo(args, repoPath);
        foreach (var (name, value) in environment) psi.Environment[name] = value;

        using var p = Start(psi);
        try
        {
            p.StandardInput.Close();
            // The process does not close them itself, and a server that is hardly busy would collect hundreds of open pipes.
            using var output = p.StandardOutput;
            using var error = p.StandardError;
            // Both at once: a full buffer of the one not being read would block the process. LongRunning means a thread of
            // its own: when there are many requests, those of the pool may all be waiting for Git.
            var stderr = Task.Factory.StartNew(
                error.ReadToEnd, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
            var stdout = output.ReadToEnd();
            p.WaitForExit();
            return (p.ExitCode, stdout, stderr.Result);
        }
        finally
        {
            lock (Running) Running.Remove(p);
        }
    }

    private static Process Start(ProcessStartInfo info)
    {
        lock (Running)
        {
            if (_isStopped) throw new InvalidOperationException("Detective was stopped.");
            var process = Process.Start(info)!;
            Running.Add(process);
            return process;
        }
    }

    /// <summary>
    /// For the end of the program: after this, no command runs or starts any more. Git would go on without the program, and
    /// it may be waiting for a server that does not answer. On Windows, it does not notice Ctrl+C.
    /// </summary>
    public static void StopAll()
    {
        lock (Running)
        {
            _isStopped = true;
            foreach (var process in Running)
                try
                {
                    process.Kill(entireProcessTree: true);
                    process.WaitForExit(1000);
                }
                catch (Exception e) when (e is InvalidOperationException or Win32Exception or AggregateException) { /* it has just ended */ }
        }
    }

    public static ProcessStartInfo StartInfo(IEnumerable<string> args, string repoPath)
    {
        var psi = new ProcessStartInfo
        {
            FileName = FindGit(),
            WorkingDirectory = repoPath,
            RedirectStandardInput = true, // the one of the MCP server is where its client sends the requests
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true, // or Windows opens a console for every command of the WPF app
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (var a in args) psi.ArgumentList.Add(a);
        return psi;
    }

    /// <summary>
    /// With the name alone, .NET would look in the current folder before the PATH. Assistants start the MCP server in the
    /// repository they work on, and a file with this name in there must not run.
    /// </summary>
    private static string FindGit()
    {
        var name = OperatingSystem.IsWindows() ? "git.exe" : "git";
        return (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator)
            .Select(folder => folder.Trim('"')).Where(Path.IsPathFullyQualified)
            .Select(folder => Path.Combine(folder, name)).FirstOrDefault(IsExecutable)
            ?? throw new InvalidOperationException("Git was not found in the PATH.");
    }

    private static bool IsExecutable(string file)
    {
        const UnixFileMode execute = UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute;
        return File.Exists(file) && (OperatingSystem.IsWindows() || (File.GetUnixFileMode(file) & execute) != 0);
    }
}
