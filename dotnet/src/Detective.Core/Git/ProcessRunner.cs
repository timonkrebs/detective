using System.Diagnostics;
using System.Text;

namespace Detective.Core.Git;

internal static class ProcessRunner
{
    /// <summary>What a git command prints. If it fails, its error message is thrown.</summary>
    public static string Git(string repoPath, string[] args, params (string Name, string Value)[] environment)
    {
        var (code, output, error) = Run("git", args, repoPath, environment);
        var command = args[0] == "-c" ? args[2] : args[0]; // "-c name=value" goes before it
        if (code != 0) throw new InvalidOperationException($"git {command} failed: {error.Trim()}");
        return output;
    }

    public static (int ExitCode, string StdOut, string StdErr) Run(
        string fileName, IEnumerable<string> args, string workingDir, params (string Name, string Value)[] environment)
    {
        var psi = StartInfo(fileName, args, workingDir);
        foreach (var (name, value) in environment) psi.Environment[name] = value;

        using var p = Process.Start(psi)!;
        // Both at once: a full buffer of the one not being read would block the process.
        var stdout = p.StandardOutput.ReadToEndAsync();
        var stderr = p.StandardError.ReadToEndAsync();
        p.WaitForExit();
        return (p.ExitCode, stdout.Result, stderr.Result);
    }

    public static ProcessStartInfo StartInfo(string fileName, IEnumerable<string> args, string workingDir)
    {
        var psi = new ProcessStartInfo
        {
            FileName = fileName,
            WorkingDirectory = workingDir,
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
}
