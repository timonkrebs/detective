using System.Diagnostics;
using System.Text;

namespace Detective.Core.Git;

/// <summary>
/// Reads files as they were at some time in the past. A single Git process returns all of them: to start
/// one for each file would take longer than everything else.
/// </summary>
internal static class BlobReader
{
    /// <param name="blobs">What Git calls the contents, see <see cref="FileChange.Blobs"/>.</param>
    public static IEnumerable<(string Blob, byte[] Content)> Read(string repoPath, IReadOnlyCollection<string> blobs)
    {
        if (blobs.Count == 0) yield break;
        var psi = ProcessRunner.StartInfo(["cat-file", "--batch", "--buffer"], repoPath);
        using var git = Process.Start(psi)!;
        try
        {
            var error = git.StandardError.ReadToEndAsync();
            // At the same time, or both would wait for each other with a full buffer. This needs a thread of
            // its own: those of the pool may all be waiting for what Git answers.
            new Thread(() => Request(git, blobs)) { IsBackground = true }.Start();
            using var output = new BufferedStream(git.StandardOutput.BaseStream, 1 << 16);
            foreach (var blob in blobs)
            {
                // "<id> blob <size>", the content and a line break
                var header = ReadLine(output);
                if (header.Length == 0) throw new InvalidOperationException($"git cat-file failed: {error.Result.Trim()}");
                if (header.Split(' ') is not [_, "blob", var size]) throw new InvalidOperationException($"git cat-file failed: {header}");
                var content = new byte[int.Parse(size)];
                if (output.ReadAtLeast(content, content.Length, throwOnEndOfStream: false) < content.Length)
                    throw new InvalidOperationException($"git cat-file failed: {error.Result.Trim()}");
                output.ReadByte();
                yield return (blob, content);
            }
        }
        finally
        {
            if (!git.HasExited) git.Kill(); // whoever canceled the analysis does not wait for the rest
            git.StandardError.Dispose(); // the process does not do that, see ProcessRunner
        }
    }

    private static void Request(Process git, IEnumerable<string> blobs)
    {
        try
        {
            using var input = git.StandardInput.BaseStream; // the writer uses the code page of the console
            input.Write(Encoding.ASCII.GetBytes(string.Join('\n', blobs) + "\n"));
        }
        catch (Exception e) when (e is IOException or ObjectDisposedException or InvalidOperationException)
        {
            // Git has ended, and the reader finds out why.
        }
    }

    private static string ReadLine(Stream stream)
    {
        var line = new StringBuilder();
        for (int c; (c = stream.ReadByte()) is not ('\n' or -1);) line.Append((char)c);
        return line.ToString();
    }
}
