using System.Globalization;
using Detective.Core.Infrastructure;
using Detective.Core.Model;

namespace Detective.Core.Git;

public sealed class ParseOptions
{
    public Limits Limits { get; set; } = Limits.None;
    public Filter? Filter { get; set; }
    /// <summary>Old and new names of files that were renamed after the last commit in the log.</summary>
    public Dictionary<string, string> NewNames { get; set; } = new();
}

/// <summary>A changed file, with its former name if it was renamed.</summary>
internal sealed record FileChange(int Added, int Removed, string Path, string? OldPath)
{
    /// <summary>
    /// What Git calls the content of the file before and after the change. Only in a log with <c>--raw</c>, and
    /// null where there is no file: before it was added, after it was deleted, and for symbolic links.
    /// </summary>
    public (string? Before, string? After) Blobs { get; init; }

    /// <summary>What happened to the file, for example <c>A</c> when it was added. Only in a log with <c>--raw</c>.</summary>
    public char Status { get; init; }
}

/// <summary>
/// Reads the log of <see cref="GitLogProvider"/> commit by commit, newest first. Applies
/// limits and filters, and reports every file under the name it has today.
/// </summary>
public static class GitLogParser
{
    public static void Parse(string log, Action<LogEntry> callback, ParseOptions? options = null)
    {
        options ??= new ParseOptions();
        var fileFilter = new GlobMatcher(
            options.Filter?.Files is { Count: > 0 } f ? f : new List<string> { "**/*.cs" });
        var logExcludes = options.Filter?.Logs ?? new List<string>();
        var since = options.Limits.Since;

        var commits = ReadCommits(log);
        if (options.Limits.LimitCommits is int limit and > 0) commits = commits.Take(limit);

        var currentNames = new Dictionary<string, string>(options.NewNames);
        foreach (var (headerLine, files) in commits)
        {
            var body = files.ConvertAll(file => new LogBodyEntry
            {
                LinesAdded = file.Added,
                LinesRemoved = file.Removed,
                Path = currentNames.GetValueOrDefault(file.Path, file.Path),
                PathThen = file.Path,
                IsNew = file.Status == 'A',
                IsDeleted = file.Status == 'D',
            });

            // All further commits are older and know a renamed file by its old name,
            // even if this commit itself is excluded.
            for (var i = 0; i < files.Count; i++)
                if (files[i].OldPath is { } oldPath) currentNames[oldPath] = body[i].Path;

            // Only the header counts: neither a file name nor the hash must exclude a commit.
            if (ContainsExcluded(headerLine[..EndOfMessage(headerLine)], logExcludes)) continue;
            var header = ParseHeader(headerLine);
            if (header.Date < since) continue;

            body.RemoveAll(entry => !fileFilter.IsMatch(entry.Path));
            callback(new LogEntry { Header = header, Body = body });
        }
    }

    /// <summary>Reads what <c>git diff -z --numstat</c> prints: files in the same format as in the log.</summary>
    internal static List<FileChange> ParseDiff(string diff)
    {
        var files = new List<FileChange>();
        using var fields = Fields(diff).GetEnumerator();
        while (fields.MoveNext()) files.Add(ReadFile(fields.Current, fields));
        return files;
    }

    /// <summary>
    /// A commit is its quoted header and its hash, followed by a line break and the changed files if there
    /// are any (a merge has none). NUL ends every file and separates the commits. With <c>--raw</c>,
    /// all files come twice: at first with their contents, then with the numbers of lines.
    /// </summary>
    internal static IEnumerable<(string Header, List<FileChange> Files)> ReadCommits(string log)
    {
        string? header = null;
        var files = new List<FileChange>();
        var details = new Dictionary<string, (char, (string?, string?))>();
        using var fields = Fields(log).GetEnumerator();
        while (fields.MoveNext())
        {
            var field = fields.Current;
            if (field.StartsWith('"')) // files start with a number of lines
            {
                if (header != null) yield return (header, files);
                var lines = field.Split('\n', 2);
                header = lines[0];
                files = new List<FileChange>();
                details.Clear();
                field = lines.Length > 1 ? lines[1] : string.Empty;
            }
            if (field.StartsWith(':'))
            {
                var (file, status, blobs) = ReadDetails(field, fields);
                details[file] = (status, blobs);
            }
            else if (field.Length > 0)
            {
                var file = ReadFile(field, fields);
                var (status, blobs) = details.GetValueOrDefault(file.Path);
                files.Add(file with { Status = status, Blobs = blobs });
            }
        }
        if (header != null) yield return (header, files);
    }

    private static FileChange ReadFile(string field, IEnumerator<string> next)
    {
        var parts = field.Split('\t', 3);
        int.TryParse(parts[0], out var added); // "-" for binary files
        int.TryParse(parts[1], out var removed);
        if (parts[2].Length > 0) return new FileChange(added, removed, parts[2], null);

        // A renamed file: the old and the new name follow.
        next.MoveNext();
        var oldPath = next.Current;
        next.MoveNext();
        return new FileChange(added, removed, next.Current, oldPath);
    }

    /// <summary>
    /// <c>:100644 100644 1f2e… 9a8b… M</c> and the name of the file; after <c>R</c>, its old name comes first.
    /// </summary>
    private static (string File, char Status, (string? Before, string? After) Blobs) ReadDetails(string field, IEnumerator<string> next)
    {
        var parts = field[1..].Split(' ');
        next.MoveNext();
        var status = parts[4][0];
        if (status is 'R' or 'C') next.MoveNext();
        return (next.Current, status, (Blob(parts[0], parts[2]), Blob(parts[1], parts[3])));

        static string? Blob(string mode, string id) => mode.StartsWith("100") ? id : null; // the others are links and submodules
    }

    private static IEnumerable<string> Fields(string log)
    {
        for (int start = 0, end; start < log.Length; start = end + 1)
        {
            end = log.IndexOf('\0', start);
            if (end < 0) end = log.Length;
            yield return log[start..end];
        }
    }

    private static bool ContainsExcluded(string line, List<string> excludes) =>
        excludes.Any(e => !string.IsNullOrEmpty(e) && line.Contains(e));

    internal static LogHeader ParseHeader(string line)
    {
        // The message follows after the address. A name can hold a tab as well, but no '>': Git removes it.
        var end = line.IndexOf('\t', line.IndexOf(">,", StringComparison.Ordinal));
        var parts = line[..end].Split(',').ToList();
        var iso = parts[^1];
        parts.RemoveAt(parts.Count - 1);
        var date = ToDate(iso);
        var fullUserName = string.Join(",", parts);
        var userParts = fullUserName.Split('<');
        var userName = CleanUserName(userParts[0]);
        var email = userParts.Length > 1 ? CleanEmail(userParts[1]) : string.Empty;
        var endOfMessage = EndOfMessage(line);
        return new LogHeader
        {
            UserName = userName, Email = email, Date = date,
            Message = line[(end + 1)..endOfMessage], Hash = line[(endOfMessage + 1)..],
        };
    }

    /// <summary>The position of the closing quote: there can be others in the message, but not in the hash behind it.</summary>
    private static int EndOfMessage(string line) => line.LastIndexOf('"');

    internal static DateTimeOffset ToDate(string iso)
    {
        iso = iso.Trim();
        if (iso.EndsWith('"')) iso = iso[..^1];
        return DateTimeOffset.TryParse(iso, CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal, out var d)
            ? d
            : DateTimeOffset.UnixEpoch;
    }

    private static string CleanEmail(string part) =>
        part.EndsWith('>') ? part[..^1] : part;

    private static string CleanUserName(string userName)
    {
        userName = userName.Trim();
        if (userName.StartsWith('"')) userName = userName[1..];
        return userName;
    }
}
