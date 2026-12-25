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
internal sealed record FileChange(int Added, int Removed, string Path, string? OldPath);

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
        var dateLimit = options.Limits.LimitMonths is int months and > 0
            ? DateTimeOffset.Now.AddMonths(-Math.Min(months, 12_000)) // there are no dates before the year 1
            : DateTimeOffset.UnixEpoch;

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
            });

            // All further commits are older and know a renamed file by its old name,
            // even if this commit itself is excluded.
            for (var i = 0; i < files.Count; i++)
                if (files[i].OldPath is { } oldPath) currentNames[oldPath] = body[i].Path;

            // Only the header counts: a file name must not exclude a commit.
            if (ContainsExcluded(headerLine, logExcludes)) continue;
            var header = ParseHeader(headerLine);
            if (header.Date < dateLimit) continue;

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
    /// A commit is its quoted header, followed by a line break and the changed files if there
    /// are any (a merge has none). NUL ends every file and separates the commits.
    /// </summary>
    private static IEnumerable<(string Header, List<FileChange> Files)> ReadCommits(string log)
    {
        string? header = null;
        var files = new List<FileChange>();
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
                field = lines.Length > 1 ? lines[1] : string.Empty;
            }
            if (field.Length > 0) files.Add(ReadFile(field, fields));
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

    private static LogHeader ParseHeader(string line)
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
        var message = line[(end + 1)..^1]; // the quote at the end belongs to the format of the log
        return new LogHeader { UserName = userName, Email = email, Date = date, Message = message };
    }

    private static DateTimeOffset ToDate(string iso)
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
